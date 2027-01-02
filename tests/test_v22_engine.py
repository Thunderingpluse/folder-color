"""
Folder Color v2.2.0 — Production Engine Verification & Model-Checker Suite.

Tests the REAL production modules under engine/ (never mocks away core logic):
  1. engine/state.py: transactional batch = 1 write, rollback on error, .bak
     recovery, fail-closed ConfigCorruptError + .corrupt-<ts> quarantine,
     backward compatibility with v2.0/v2.1 config.json.
  2. engine/cache_store.py & engine/generate_icons.py: schema-versioned SHA-256
     digest soundness, thread-safe BoundedLruCache + oversized rejection,
     ironclad budgeted disk cache pruning (never deletes protected/shipped files),
     zero-roundtrip LAYER_LRU + atomic save_multires_ico().
  3. engine/watcher_reducer.py: non-resurrection invariant, 1-tick copy debounce,
     exponential backoff (2s->120s), adaptive cadence (1.8s->4s->8s), mtime
     fast-skip (full scan every 5th tick), monotonic clock guard, + 200-trial
     randomized model-checker fuzz.
  4. engine/compositor.py & engine/win_shell.py: real 10-folder batch apply +
     reset verifying 1 config.json write, 1 coalesced SHCNE_UPDATEDIR per parent,
     valid multi-res .ico files, and ConfirmFileOp=0 desktop.ini.

Run directly:
  python tests/test_v22_engine.py
"""

from __future__ import annotations

import json
import os
import random
import sys
import tempfile
import threading
import time
from pathlib import Path
from typing import Dict, List

ROOT_DIR = Path(__file__).resolve().parent.parent
ENGINE_DIR = ROOT_DIR / "engine"
if str(ENGINE_DIR) not in sys.path:
    sys.path.insert(0, str(ENGINE_DIR))

import cache_store
import compositor
import generate_icons
import palette
import state
import watcher_reducer
import win_shell


# =============================================================================
# 1. Phase 1 — Fail-Closed Transactional Config Store (engine/state.py)
# =============================================================================

def test_config_batch_transaction_and_rollback() -> None:
    with tempfile.TemporaryDirectory(prefix="fc_t_cfg_") as td:
        cfg_path = Path(td) / "config.json"
        orig_cfg, orig_bak = state.CONFIG_PATH, state.CONFIG_BACKUP_PATH
        try:
            state.CONFIG_PATH = cfg_path
            state.CONFIG_BACKUP_PATH = Path(td) / "config.json.bak"
            state.reset_config_write_count()

            # 20 nested upsert_folder_entry calls inside ONE transaction = 1 write!
            with state.config_transaction():
                for i in range(20):
                    state.upsert_folder_entry(
                        f"E:\\BatchDir\\Folder_{i}",
                        "purple",
                        dynamic=True,
                        last_hash=f"h{i}",
                        last_ico=f"C:\\cache\\f{i}.ico",
                    )

            assert state.get_config_write_count() == 1, f"expected 1 write, got {state.get_config_write_count()}"
            assert state.CONFIG_BACKUP_PATH.exists(), ".bak mirror must be created"
            loaded = state.load_config()
            assert loaded["schema_version"] == state.CONFIG_SCHEMA_VERSION
            assert len(loaded["folders"]) == 20

            # Exception inside transaction MUST roll back without writing to disk
            try:
                with state.config_transaction():
                    state.upsert_folder_entry("E:\\BatchDir\\ShouldNotExist", "red")
                    raise RuntimeError("simulated crash")
            except RuntimeError:
                pass

            assert state.get_config_write_count() == 1, "rollback must not write to disk"
            after_rb = state.load_config()
            assert len(after_rb["folders"]) == 20
        finally:
            state.CONFIG_PATH, state.CONFIG_BACKUP_PATH = orig_cfg, orig_bak


def test_config_bak_recovery_and_fail_closed_quarantine() -> None:
    with tempfile.TemporaryDirectory(prefix="fc_t_corrupt_") as td:
        cfg_path = Path(td) / "config.json"
        bak_path = Path(td) / "config.json.bak"
        store = state.TransactionalConfigStore(config_path=cfg_path)

        with store.transaction() as cfg:
            cfg["folders"]["e:\\keep"] = {"path": "E:\\keep", "color": "teal"}

        # Corrupt primary -> must seamlessly recover from .bak and quarantine primary on tx
        cfg_path.write_text("{broken primary json", encoding="utf-8")
        recovered = store.load()
        assert "e:\\keep" in recovered["folders"], "failed to recover from .bak"

        # Transaction while primary is corrupt -> quarantines primary, recovers from .bak, commits cleanly
        with store.transaction() as cfg:
            assert "e:\\keep" in cfg["folders"]
            cfg["folders"]["e:\\keep2"] = {"path": "E:\\keep2", "color": "green"}
        quarantined = list(Path(td).glob("config.json.corrupt-*"))
        assert len(quarantined) >= 1, "corrupt primary must be quarantined"
        assert "e:\\keep" in store.load()["folders"] and "e:\\keep2" in store.load()["folders"]

        # Corrupt BOTH primary and .bak -> MUST fail closed (raise ConfigCorruptError, never wipe!)
        corrupt_payload = "{both broken primary"
        cfg_path.write_text(corrupt_payload, encoding="utf-8")
        bak_path.write_text("{both broken backup", encoding="utf-8")
        raised = False
        try:
            with store.transaction() as cfg:
                cfg["folders"]["e:\\wipe"] = {"path": "E:\\wipe", "color": "red"}
        except state.ConfigCorruptError:
            raised = True
        assert raised, "must fail closed with ConfigCorruptError instead of wiping!"
        assert cfg_path.read_text(encoding="utf-8") == corrupt_payload, "primary must remain untouched on fail-closed"


def test_config_backward_compat_v20_v21() -> None:
    with tempfile.TemporaryDirectory(prefix="fc_t_compat_") as td:
        cfg_path = Path(td) / "config.json"
        # Legacy v2.0/v2.1 config without schema_version
        legacy = {
            "folders": {
                "e:\\legacy": {
                    "path": "E:\\legacy",
                    "color": "indigo",
                    "dynamic": True,
                    "glass": True,
                    "glass_transparency": 38,
                    "glass_blur": 62,
                    "last_hash": "abc123456789",
                    "last_ico": "C:\\cache\\legacy.ico",
                }
            },
            "recent_colors": ["#4F46E5"],
            "recent_glass": {"#4F46E5": True},
        }
        cfg_path.write_text(json.dumps(legacy), encoding="utf-8")
        store = state.TransactionalConfigStore(config_path=cfg_path)
        loaded = store.load()
        assert loaded["schema_version"] == 2
        assert loaded["folders"]["e:\\legacy"]["color"] == "indigo"
        with store.transaction() as cfg:
            cfg["folders"]["e:\\legacy"]["glass_blur"] = 75
        raw_disk = json.loads(cfg_path.read_text(encoding="utf-8"))
        assert raw_disk["schema_version"] == 2
        assert store.backup_path.exists()


# =============================================================================
# 2. Phase 2 — Cache Key Soundness, Bounded LRU & Disk Pruner
# =============================================================================

def test_cache_key_soundness_and_version_bump() -> None:
    k_v2 = cache_store.compute_sound_icon_digest("purple", True, 62, True, "a|b.png", 100, 50, schema_version=2)
    k_v3 = cache_store.compute_sound_icon_digest("purple", True, 62, True, "a|b.png", 100, 50, schema_version=3)
    assert len(k_v2) == 16 and k_v2 != k_v3, "schema version bump must invalidate digest"

    # Separator collision immunity via length framing
    k_a = cache_store.compute_sound_icon_digest("a|b", False, 62, True, "c", 1, 2)
    k_b = cache_store.compute_sound_icon_digest("a", False, 62, True, "b|c", 1, 2)
    assert k_a != k_b, "length-framed keys must never collide on separators"

    # Variant tagging (glass vs solid, dynamic vs static, None vs empty string)
    k_solid = cache_store.compute_sound_icon_digest("purple", False, 62, True, None)
    k_glass = cache_store.compute_sound_icon_digest("purple", True, 62, True, None)
    k_static = cache_store.compute_sound_icon_digest("purple", False, 62, False, None)
    k_empty_name = cache_store.compute_sound_icon_digest("purple", False, 62, True, "", 0, 0)
    assert len({k_solid, k_glass, k_static, k_empty_name}) == 4


def test_bounded_lru_and_thread_safety() -> None:
    lru: cache_store.BoundedLruCache[str, str] = cache_store.BoundedLruCache(max_entries=2, max_weight=10)
    assert lru.put("a", "va", weight=5)
    assert lru.put("b", "vb", weight=5)
    assert not lru.put("huge", "vh", weight=20), "oversized entry must be rejected"
    assert lru.get("a") == "va", "oversized rejection must not evict live entries"
    assert lru.put("c", "vc", weight=5)
    assert lru.get("b") is None and lru.get("a") == "va" and lru.get("c") == "vc"
    assert lru.evictions == 1

    # Multi-threaded stress test (8 threads x 200 ops)
    mt_lru: cache_store.BoundedLruCache[int, int] = cache_store.BoundedLruCache(max_entries=16)
    errors: List[Exception] = []

    def _worker(tid: int) -> None:
        try:
            for i in range(200):
                k = (tid * 31 + i) % 40
                mt_lru.put(k, k * 2)
                _ = mt_lru.get(k)
                mt_lru.get_or_load(k + 100, lambda v=k: v * 3)
        except Exception as exc:
            errors.append(exc)

    threads = [threading.Thread(target=_worker, args=(t,)) for t in range(8)]
    for t in threads:
        t.start()
    for t in threads:
        t.join()
    assert not errors, f"LRU thread-safety errors: {errors}"
    assert len(mt_lru) <= 16


def test_disk_pruner_ironclad_protection() -> None:
    with tempfile.TemporaryDirectory(prefix="fc_t_prune_") as td:
        root = Path(td)
        (root / "cache").mkdir()
        (root / "icons" / "custom").mkdir(parents=True)
        (root / "icons" / "glass").mkdir(parents=True)
        (root / "assets").mkdir()

        # Protected active dynamic .ico + active custom glass open layers + recent color .ico
        active_ico = root / "cache" / "folder1_active.ico"
        active_ico.write_bytes(b"X" * 2048)
        active_back = root / "assets" / "custom_112233_frost62_back.png"
        active_front = root / "assets" / "custom_112233_frost62_front.png"
        active_back.write_bytes(b"B" * 2048)
        active_front.write_bytes(b"F" * 2048)
        recent_ico = root / "icons" / "custom" / "custom_4f46e5.ico"
        recent_ico.write_bytes(b"R" * 2048)

        # Shipped preset assets (must NEVER be touched!)
        preset_ico = root / "icons" / "Purple.ico"
        preset_ico.write_bytes(b"I" * 4096)
        preset_png = root / "assets" / "purple_back.png"
        preset_png.write_bytes(b"P" * 4096)
        geom_npz = root / "assets" / "_geom_cache_512.npz"
        geom_npz.write_bytes(b"G" * 4096)

        # 10 unprotected orphans (1024 bytes each, strictly ordered by mtime)
        orphans: List[Path] = []
        for i in range(10):
            p = root / "cache" / f"orphan_{i}.ico"
            p.write_bytes(b"O" * 1024)
            os.utime(p, (1000 + i, 1000 + i))
            orphans.append(p)

        cfg = {
            "folders": {
                "e:\\f1": {
                    "last_ico": str(active_ico),
                    "color": "custom_112233",
                    "glass": True,
                    "glass_blur": 62,
                }
            },
            "recent_colors": ["#4F46E5"],
            "recent_glass": {"#4F46E5": False},
        }

        # Dry-run must not delete anything
        dry = cache_store.prune_generated_caches(root, cfg, max_bytes=3072, max_unprotected_icos=3, dry_run=True)
        assert dry.deleted_files == 7
        assert all(p.exists() for p in orphans)

        # Real prune
        rep = cache_store.prune_generated_caches(root, cfg, max_bytes=3072, max_unprotected_icos=3, dry_run=False)
        assert active_ico.exists(), "PROTECTED active .ico was deleted!"
        assert active_back.exists() and active_front.exists(), "PROTECTED active glass layers were deleted!"
        assert recent_ico.exists(), "PROTECTED recent color .ico was deleted!"
        assert preset_ico.exists() and preset_png.exists() and geom_npz.exists(), "Shipped preset asset was deleted!"
        assert rep.deleted_files == 7
        assert rep.remaining_unprotected_bytes <= 3072
        for p in orphans[:7]:
            assert not p.exists()
        for p in orphans[7:]:
            assert p.exists()


def test_zero_roundtrip_layers_and_atomic_ico() -> None:
    from PIL import Image

    with tempfile.TemporaryDirectory(prefix="fc_t_layers_") as td:
        td_p = Path(td)
        orig_u_assets = generate_icons.USER_ASSETS_DIR
        orig_c_icons = generate_icons.CUSTOM_ICONS_DIR
        orig_g_icons = generate_icons.GLASS_ICONS_DIR
        try:
            generate_icons.USER_ASSETS_DIR = td_p / "assets"
            generate_icons.CUSTOM_ICONS_DIR = td_p / "icons" / "custom"
            generate_icons.GLASS_ICONS_DIR = td_p / "icons" / "glass"
            cache_store.LAYER_LRU.clear()

            col = palette.get_color("#14B8A6")
            hits_before = cache_store.LAYER_LRU.hits
            _, back1, front1 = generate_icons.ensure_color_assets_with_layers(
                col, glass=True, glass_blur=62, need_open_layers=True, need_closed_ico=False
            )
            assert back1 is not None and front1 is not None
            assert back1.size == (512, 512) and front1.size == (512, 512)

            # Second call MUST hit LAYER_LRU in memory without touching disk PNGs!
            _, back2, front2 = generate_icons.ensure_color_assets_with_layers(
                col, glass=True, glass_blur=62, need_open_layers=True, need_closed_ico=False
            )
            assert cache_store.LAYER_LRU.hits == hits_before + 1
            assert back2 is back1 and front2 is front1

            # Atomic ICO write produces valid multi-size ICO and leaves zero .tmp files
            sample_preview = Image.new("RGBA", (200, 150), (30, 144, 255, 255))
            comp = compositor.composite_open_folder_image(
                col, sample_preview, glass=True, glass_blur=62, back_img=back1, front_img=front1
            )
            ico_out = td_p / "atomic_test.ico"
            generate_icons.save_multires_ico(comp, ico_out)
            assert ico_out.exists() and ico_out.stat().st_size > 1000
            assert not list(td_p.glob("*.tmp")), "temp file leaked after save_multires_ico"
        finally:
            generate_icons.USER_ASSETS_DIR = orig_u_assets
            generate_icons.CUSTOM_ICONS_DIR = orig_c_icons
            generate_icons.GLASS_ICONS_DIR = orig_g_icons


# =============================================================================
# 3. Phase 4 — Pure Monotonic Watcher Reducer & 200-Trial Model Checker
# =============================================================================

def test_watcher_invariants_debounce_backoff_adaptive_and_fast_skip() -> None:
    NS = watcher_reducer.NS_PER_SEC
    st = watcher_reducer.WatcherState(started_ns=0, last_activity_ns=0, last_tick_ns=0)
    watcher_reducer.WatcherReducer.sync_tracked_folders(st, 0, {"k1": r"E:\Alpha", "k2": r"E:\Beta"})

    # Baseline scan
    acts = watcher_reducer.WatcherReducer.step(st, 1 * NS, [
        watcher_reducer.FolderProbe("k1", r"E:\Alpha", True, 10, True, 10, True, (("a.txt", 10, 5),)),
        watcher_reducer.FolderProbe("k2", r"E:\Beta", True, 10, True, 10, True, (("b.txt", 10, 5),)),
    ])
    assert [a.kind for a in acts] == ["refresh", "refresh"]
    watcher_reducer.WatcherReducer.record_refresh_result(st, 1 * NS, "k1", ok=True, updated=False)
    watcher_reducer.WatcherReducer.record_refresh_result(st, 1 * NS, "k2", ok=False, updated=False)

    # Fast-skip helper: unchanged dir/ini mtime skips 4 ticks and full-scans on 5th
    ft1 = st.folders["k1"]
    assert not watcher_reducer.should_full_scan_folder(ft1, 10, 10)
    ft1.skip_ticks = watcher_reducer.FULL_VERIFY_EVERY_N_TICKS - 1
    assert watcher_reducer.should_full_scan_folder(ft1, 10, 10)
    ft1.skip_ticks = 0
    assert watcher_reducer.should_full_scan_folder(ft1, 11, 10)  # dir mtime changed

    # Exponential backoff curve: 2s -> 4s -> 8s -> 16s -> 32s -> 64s -> 120s (capped)
    expected_s = [2, 4, 8, 16, 32, 64, 120, 120]
    for streak, exp_s in enumerate(expected_s, start=1):
        assert watcher_reducer.compute_backoff_ns(streak) == exp_s * NS

    # k1 desktop.ini disappears -> MUST NOT refresh (non-resurrection!)
    acts = watcher_reducer.WatcherReducer.step(st, 2 * NS, [
        watcher_reducer.FolderProbe("k1", r"E:\Alpha", True, 20, False, None, False, None),
        watcher_reducer.FolderProbe("k2", r"E:\Beta", True, 10, True, 10, True, (("b.txt", 10, 99),)),
    ])
    assert any(a.kind == "unmake_system_and_untrack" and a.key == "k1" for a in acts)
    assert not any(a.kind == "refresh" and a.key == "k1" for a in acts), "RESURRECTED desktop.ini!"
    assert not any(a.kind == "refresh" and a.key == "k2" for a in acts), "must debounce 1st tick!"

    # k2 stabilizes at t=2.5s, still inside 2s backoff window (until t=3.0s)
    acts = watcher_reducer.WatcherReducer.step(st, int(2.5 * NS), [
        watcher_reducer.FolderProbe("k2", r"E:\Beta", True, 10, True, 10, True, (("b.txt", 10, 99),)),
    ])
    assert acts == [], f"violated exponential backoff: {acts}"

    # At t=3.1s backoff elapsed -> refresh fires!
    acts = watcher_reducer.WatcherReducer.step(st, int(3.1 * NS), [
        watcher_reducer.FolderProbe("k2", r"E:\Beta", True, 10, True, 10, True, (("b.txt", 10, 99),)),
    ])
    assert len(acts) == 1 and acts[0].kind == "refresh" and acts[0].key == "k2"

    # Adaptive cadence + backwards monotonic guard + 15m idle stop
    st2 = watcher_reducer.WatcherState(started_ns=100 * NS, last_activity_ns=100 * NS, last_tick_ns=100 * NS)
    assert watcher_reducer.recommended_poll_interval_ns(st2, 120 * NS) == watcher_reducer.CADENCE_ACTIVE_NS
    assert watcher_reducer.recommended_poll_interval_ns(st2, 220 * NS) == watcher_reducer.CADENCE_WARM_NS
    assert watcher_reducer.recommended_poll_interval_ns(st2, 500 * NS) == watcher_reducer.CADENCE_QUIET_NS
    assert watcher_reducer.WatcherReducer.step(st2, 50 * NS, []) == [] and not st2.stopped
    acts_idle = watcher_reducer.WatcherReducer.step(st2, 100 * NS + watcher_reducer.MAX_IDLE_NS, [])
    assert st2.stopped and st2.stop_reason == "idle_timeout" and acts_idle[0].kind == "stop"


def test_watcher_retries_unchanged_file_after_backoff_and_stops_on_success() -> None:
    NS = watcher_reducer.NS_PER_SEC
    st = watcher_reducer.WatcherState(started_ns=0, last_activity_ns=0, last_tick_ns=0)
    watcher_reducer.WatcherReducer.sync_tracked_folders(st, 0, {"k1": r"E:\LockedFolder"})

    # Baseline scan succeeds
    acts = watcher_reducer.WatcherReducer.step(st, 1 * NS, [
        watcher_reducer.FolderProbe("k1", r"E:\LockedFolder", True, 10, True, 10, True, (("doc.pdf", 10, 100),)),
    ])
    assert len(acts) == 1 and acts[0].kind == "refresh"
    watcher_reducer.WatcherReducer.record_refresh_result(st, 1 * NS, "k1", ok=True, updated=False)

    # File updates -> 1st tick debounces, 2nd tick emits files_changed, then refresh FAILS (transient lock)
    new_sig = (("doc.pdf", 20, 250),)
    assert watcher_reducer.WatcherReducer.step(st, 2 * NS, [
        watcher_reducer.FolderProbe("k1", r"E:\LockedFolder", True, 10, True, 10, True, new_sig),
    ]) == []
    acts = watcher_reducer.WatcherReducer.step(st, 3 * NS, [
        watcher_reducer.FolderProbe("k1", r"E:\LockedFolder", True, 10, True, 10, True, new_sig),
    ])
    assert len(acts) == 1 and acts[0].kind == "refresh" and acts[0].detail == "files_changed"
    watcher_reducer.WatcherReducer.record_refresh_result(st, 3 * NS, "k1", ok=False, updated=False)

    ft = st.folders["k1"]
    assert ft.needs_retry is True and ft.error_streak == 1
    assert watcher_reducer.should_full_scan_folder(ft, 10, 10) is True, "needs_retry must disable fast-skip"

    # Inside 2s backoff (t=4.5s) with UNCHANGED file -> must wait
    assert watcher_reducer.WatcherReducer.step(st, int(4.5 * NS), [
        watcher_reducer.FolderProbe("k1", r"E:\LockedFolder", True, 10, True, 10, True, new_sig),
    ]) == []

    # Backoff elapsed (t=5.1s) with UNCHANGED file -> MUST retry!
    acts = watcher_reducer.WatcherReducer.step(st, int(5.1 * NS), [
        watcher_reducer.FolderProbe("k1", r"E:\LockedFolder", True, 10, True, 10, True, new_sig),
    ])
    assert len(acts) == 1 and acts[0].kind == "refresh" and acts[0].detail == "retry_after_backoff"

    # Second failure doubles backoff to 4s (next_retry = 9.1s)
    watcher_reducer.WatcherReducer.record_refresh_result(st, int(5.1 * NS), "k1", ok=False, updated=False)
    assert ft.needs_retry is True and ft.error_streak == 2
    assert watcher_reducer.WatcherReducer.step(st, int(8.5 * NS), [
        watcher_reducer.FolderProbe("k1", r"E:\LockedFolder", True, 10, True, 10, True, new_sig),
    ]) == []
    acts = watcher_reducer.WatcherReducer.step(st, int(9.2 * NS), [
        watcher_reducer.FolderProbe("k1", r"E:\LockedFolder", True, 10, True, 10, True, new_sig),
    ])
    assert len(acts) == 1 and acts[0].kind == "refresh" and acts[0].detail == "retry_after_backoff"

    # Succeeds -> stops retrying cleanly on future ticks!
    watcher_reducer.WatcherReducer.record_refresh_result(st, int(9.2 * NS), "k1", ok=True, updated=True)
    assert ft.needs_retry is False and ft.error_streak == 0
    assert watcher_reducer.WatcherReducer.step(st, 15 * NS, [
        watcher_reducer.FolderProbe("k1", r"E:\LockedFolder", True, 10, True, 10, True, new_sig),
    ]) == []


def test_watcher_200_trial_model_checker() -> None:
    rng = random.Random(20270101)
    for trial in range(200):
        st = watcher_reducer.WatcherState(started_ns=0, last_activity_ns=0, last_tick_ns=0)
        watcher_reducer.WatcherReducer.sync_tracked_folders(st, 0, {"f1": r"E:\F1", "f2": r"E:\F2"})
        now = 0
        ini_alive: Dict[str, bool] = {"f1": True, "f2": True}
        dir_alive: Dict[str, bool] = {"f1": True, "f2": True}
        sigs: Dict[str, tuple] = {"f1": (("x.png", 1, 10),), "f2": (("y.pdf", 1, 20),)}

        for _ in range(40):
            now += rng.randint(500, 15_000) * watcher_reducer.NS_PER_MS
            if st.stopped:
                break
            probes: List[watcher_reducer.FolderProbe] = []
            for k in list(st.folders.keys()):
                ev = rng.choice(["same", "same", "mutate", "del_ini", "del_dir"])
                if ev == "mutate":
                    sigs[k] = ((f"doc_{rng.randint(1, 5)}.png", now, rng.randint(10, 500)),)
                elif ev == "del_ini":
                    ini_alive[k] = False
                elif ev == "del_dir":
                    dir_alive[k] = False
                probes.append(
                    watcher_reducer.FolderProbe(
                        k, st.folders[k].path, dir_alive[k], now, ini_alive[k], now, ini_alive[k], sigs[k]
                    )
                )

            acts = watcher_reducer.WatcherReducer.step(st, now, probes)
            for a in acts:
                if a.kind == "refresh":
                    assert dir_alive[a.key] and ini_alive[a.key], (
                        f"trial {trial}: INVARIANT VIOLATION — refreshed missing/no-ini folder!"
                    )
                    watcher_reducer.WatcherReducer.record_refresh_result(
                        st, now, a.key, ok=rng.random() > 0.25, updated=True
                    )


# =============================================================================
# 4. Phase 3 — Real 10-Folder Batch Pipeline (1 Config Write + 1 Parent Notify)
# =============================================================================

def test_real_10_folder_batch_coalesced_and_single_tx() -> None:
    from PIL import Image

    with tempfile.TemporaryDirectory(prefix="fc_t_batch_") as td:
        td_p = Path(td)
        data_dir = td_p / "data"
        data_dir.mkdir()
        parent_dir = td_p / "parent"
        parent_dir.mkdir()

        folders: List[Path] = []
        for i in range(10):
            f = parent_dir / f"Folder_{i:02d}"
            f.mkdir()
            im = Image.new("RGB", (180, 120), ((i * 25) % 255, 110, 210))
            im.save(f / f"photo_{i}.png")
            folders.append(f)

        # Isolate state/cache paths so user's real config.json & cache/ are untouched
        orig_cfg = state.CONFIG_PATH
        orig_bak = state.CONFIG_BACKUP_PATH
        orig_cache_state = state.CACHE_DIR
        orig_cache_comp = compositor.CACHE_DIR
        orig_u_assets = generate_icons.USER_ASSETS_DIR
        orig_c_icons = generate_icons.CUSTOM_ICONS_DIR
        orig_g_icons = generate_icons.GLASS_ICONS_DIR
        orig_notify_parents = compositor.notify_parent_dirs
        orig_notify_explorer = win_shell.notify_explorer

        parent_notifies: List[List[str]] = []
        per_folder_parent_notifies: List[str] = []

        def spy_notify_parent_dirs(paths):
            parents = win_shell.coalesce_parent_dirs(paths)
            parent_notifies.append(parents)
            return len(parents)

        def spy_notify_explorer(folder_path, notify_parent=True):
            if notify_parent:
                per_folder_parent_notifies.append(str(folder_path))

        try:
            state.CONFIG_PATH = data_dir / "config.json"
            state.CONFIG_BACKUP_PATH = data_dir / "config.json.bak"
            state.CACHE_DIR = data_dir / "cache"
            compositor.CACHE_DIR = data_dir / "cache"
            generate_icons.USER_ASSETS_DIR = data_dir / "assets"
            generate_icons.CUSTOM_ICONS_DIR = data_dir / "icons" / "custom"
            generate_icons.GLASS_ICONS_DIR = data_dir / "icons" / "glass"
            compositor.notify_parent_dirs = spy_notify_parent_dirs
            win_shell.notify_explorer = spy_notify_explorer
            state.reset_config_write_count()

            outcomes = compositor.refresh_folders_batch(
                folders, color_key="indigo", dynamic=True, glass=True, glass_blur=62, force=True, max_workers=4
            )
            assert len(outcomes) == 10
            assert all(ok for _, ok, _ in outcomes), f"expected all 10 updated: {outcomes}"
            assert state.get_config_write_count() == 1, f"expected 1 config write for 10 folders, got {state.get_config_write_count()}"
            assert len(per_folder_parent_notifies) == 0, "per-folder parent notifies must be suppressed in batch!"
            assert len(parent_notifies) == 1 and len(parent_notifies[0]) == 1, (
                f"expected 1 coalesced parent notify, got {parent_notifies}"
            )
            assert state.CONFIG_BACKUP_PATH.exists()

            # Verify desktop.ini & cached .ico files exist for every folder
            cfg = state.load_config()
            assert len(cfg["folders"]) == 10
            for f in folders:
                ini = f / "desktop.ini"
                assert ini.exists(), f"missing desktop.ini in {f}"
                txt, _ = win_shell._read_desktop_ini(ini)
                assert "ConfirmFileOp=0" in txt, f"ConfirmFileOp=0 missing in {f}"
                entry = cfg["folders"][state.normalize_folder_key(f)]
                assert Path(entry["last_ico"]).exists(), f"missing ico {entry['last_ico']}"

            # Reset all 10 folders in ONE batch -> 1 config write + 1 coalesced parent notify
            parent_notifies.clear()
            state.reset_config_write_count()
            resets = compositor.reset_folders_batch(folders, already_reset=False)
            assert len(resets) == 10
            assert state.get_config_write_count() == 1, f"expected 1 config write on reset batch, got {state.get_config_write_count()}"
            assert len(parent_notifies) == 1 and len(parent_notifies[0]) == 1
            assert len(state.load_config()["folders"]) == 0
            for f in folders:
                assert not (f / "desktop.ini").exists(), f"desktop.ini not removed in {f}"
        finally:
            state.CONFIG_PATH = orig_cfg
            state.CONFIG_BACKUP_PATH = orig_bak
            state.CACHE_DIR = orig_cache_state
            compositor.CACHE_DIR = orig_cache_comp
            generate_icons.USER_ASSETS_DIR = orig_u_assets
            generate_icons.CUSTOM_ICONS_DIR = orig_c_icons
            generate_icons.GLASS_ICONS_DIR = orig_g_icons
            compositor.notify_parent_dirs = orig_notify_parents
            win_shell.notify_explorer = orig_notify_explorer


def test_batch_isolates_per_folder_render_and_shell_failures() -> None:
    from PIL import Image

    with tempfile.TemporaryDirectory(prefix="fc_t_batch_err_") as td:
        td_p = Path(td)
        data_dir = td_p / "data"
        data_dir.mkdir()
        parent_dir = td_p / "parent"
        parent_dir.mkdir()

        folders: List[Path] = []
        for i in range(5):
            f = parent_dir / f"Sub_{i}"
            f.mkdir()
            Image.new("RGB", (140, 100), (40 + i * 40, 150, 200)).save(f / f"p_{i}.png")
            folders.append(f)

        bad_render_fid = state.folder_id(folders[1])
        bad_shell_abs = os.path.normcase(os.path.abspath(str(folders[3])))

        orig_cfg = state.CONFIG_PATH
        orig_bak = state.CONFIG_BACKUP_PATH
        orig_cache_state = state.CACHE_DIR
        orig_cache_comp = compositor.CACHE_DIR
        orig_u_assets = generate_icons.USER_ASSETS_DIR
        orig_c_icons = generate_icons.CUSTOM_ICONS_DIR
        orig_g_icons = generate_icons.GLASS_ICONS_DIR
        orig_save_ico = compositor.save_multires_ico
        orig_apply_icon = compositor.apply_folder_icon
        orig_notify_parents = compositor.notify_parent_dirs
        orig_notify_explorer = win_shell.notify_explorer

        parent_notifies: List[List[str]] = []

        def flaky_save_ico(img, out_path):
            if Path(out_path).name.startswith(bad_render_fid + "_"):
                raise PermissionError("simulated AV lock on ico")
            return orig_save_ico(img, out_path)

        def flaky_apply_icon(folder_path, ico_path, icon_index=0, notify_parent=True):
            if os.path.normcase(os.path.abspath(str(folder_path))) == bad_shell_abs:
                raise OSError("simulated desktop.ini lock")
            return orig_apply_icon(folder_path, ico_path, icon_index=icon_index, notify_parent=notify_parent)

        def spy_notify_parent_dirs(paths):
            parents = win_shell.coalesce_parent_dirs(paths)
            parent_notifies.append(parents)
            return len(parents)

        try:
            state.CONFIG_PATH = data_dir / "config.json"
            state.CONFIG_BACKUP_PATH = data_dir / "config.json.bak"
            state.CACHE_DIR = data_dir / "cache"
            compositor.CACHE_DIR = data_dir / "cache"
            generate_icons.USER_ASSETS_DIR = data_dir / "assets"
            generate_icons.CUSTOM_ICONS_DIR = data_dir / "icons" / "custom"
            generate_icons.GLASS_ICONS_DIR = data_dir / "icons" / "glass"
            compositor.save_multires_ico = flaky_save_ico
            compositor.apply_folder_icon = flaky_apply_icon
            compositor.notify_parent_dirs = spy_notify_parent_dirs
            win_shell.notify_explorer = lambda *_a, **_kw: None
            state.reset_config_write_count()

            outcomes = compositor.refresh_folders_batch(
                folders, color_key="teal", dynamic=True, glass=True, glass_blur=50, force=True, max_workers=4
            )
            assert len(outcomes) == 5
            assert outcomes[0][1] is True
            assert outcomes[1][1] is False and "simulated AV lock" in outcomes[1][2]
            assert outcomes[2][1] is True
            assert outcomes[3][1] is False and "simulated desktop.ini lock" in outcomes[3][2]
            assert outcomes[4][1] is True

            assert state.get_config_write_count() == 1, f"expected 1 config write, got {state.get_config_write_count()}"
            assert len(parent_notifies) == 1 and len(parent_notifies[0]) == 1

            cfg = state.load_config()
            assert len(cfg["folders"]) == 3, f"only 3 healthy folders should commit, got {len(cfg['folders'])}"
            for ok_idx in (0, 2, 4):
                assert state.normalize_folder_key(folders[ok_idx]) in cfg["folders"]
                assert (folders[ok_idx] / "desktop.ini").exists()
            for bad_idx in (1, 3):
                assert state.normalize_folder_key(folders[bad_idx]) not in cfg["folders"]
        finally:
            state.CONFIG_PATH = orig_cfg
            state.CONFIG_BACKUP_PATH = orig_bak
            state.CACHE_DIR = orig_cache_state
            compositor.CACHE_DIR = orig_cache_comp
            generate_icons.USER_ASSETS_DIR = orig_u_assets
            generate_icons.CUSTOM_ICONS_DIR = orig_c_icons
            generate_icons.GLASS_ICONS_DIR = orig_g_icons
            compositor.save_multires_ico = orig_save_ico
            compositor.apply_folder_icon = orig_apply_icon
            compositor.notify_parent_dirs = orig_notify_parents
            win_shell.notify_explorer = orig_notify_explorer


if __name__ == "__main__":
    tests = [
        test_config_batch_transaction_and_rollback,
        test_config_bak_recovery_and_fail_closed_quarantine,
        test_config_backward_compat_v20_v21,
        test_cache_key_soundness_and_version_bump,
        test_bounded_lru_and_thread_safety,
        test_disk_pruner_ironclad_protection,
        test_zero_roundtrip_layers_and_atomic_ico,
        test_watcher_invariants_debounce_backoff_adaptive_and_fast_skip,
        test_watcher_retries_unchanged_file_after_backoff_and_stops_on_success,
        test_watcher_200_trial_model_checker,
        test_real_10_folder_batch_coalesced_and_single_tx,
        test_batch_isolates_per_folder_render_and_shell_failures,
    ]
    t0 = time.perf_counter()
    for fn in tests:
        ts = time.perf_counter()
        fn()
        print(f"PASS  {fn.__name__} ({(time.perf_counter() - ts) * 1000:.1f} ms)")
    print(f"\nAll {len(tests)} Folder Color v2.2.0 production engine tests PASSED in {(time.perf_counter() - t0):.2f}s.")
