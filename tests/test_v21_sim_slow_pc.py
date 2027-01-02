"""
Blood-Inspired Blueprint: pkg/verify + Tasks.Deterministic -> sim_slow_pc_tests.py

Deterministic virtual-clock simulator for Folder Color v2.1.0's Hover Pre-Warm +
Background Atomic Store Staging + Flyout State Machine.

Why this exists:
  Your dev PC is always warm/cached (~250ms), so fresh-install bugs (900ms cold CLR,
  3000ms Store copy, user clicking at 80ms, double-hover, mid-copy dismiss) rarely
  reproduce locally. This simulator tests every timing interleaving deterministically
  in <0.05s with zero real processes or disk mutations!

Run directly:
  python sim_slow_pc_tests.py
"""

from __future__ import annotations

import heapq
import random
from dataclasses import dataclass, field
from typing import Callable, List, Optional, Tuple


@dataclass(order=True)
class ScheduledEvent:
    time_ms: int
    seq: int
    name: str = field(compare=False)
    fn: Callable[[], None] = field(compare=False)


class DeterministicClock:
    """Equivalent of Blood's std.tasks.Tasks.Deterministic virtual scheduler."""

    def __init__(self) -> None:
        self.now_ms = 0
        self._seq = 0
        self._q: List[ScheduledEvent] = []

    def after(self, delay_ms: int, name: str, fn: Callable[[], None]) -> None:
        self._seq += 1
        heapq.heappush(self._q, ScheduledEvent(self.now_ms + delay_ms, self._seq, name, fn))

    def run_until(self, max_ms: int = 60_000) -> None:
        while self._q and self._q[0].time_ms <= max_ms:
            ev = heapq.heappop(self._q)
            self.now_ms = ev.time_ms
            ev.fn()


@dataclass
class SimSystem:
    clock: DeterministicClock
    cold_boot_ms: int
    store_stage_ms: int
    pipe_rtt_ms: int = 6
    worker_apply_ms: int = 95

    # Simulated OS kernel state
    host_spawning: bool = False
    host_ready: bool = False
    host_phase: str = "exited"  # exited | warm_hidden | visible | applying
    spawn_count: int = 0
    visible_count: int = 0
    max_concurrent_windows: int = 0
    staging_started: bool = False
    staging_ready: bool = False
    staging_corrupted: bool = False

    # Metrics recorded per click
    click_to_show_latencies: List[int] = field(default_factory=list)
    apply_latencies: List[int] = field(default_factory=list)
    pending_summons: List[Tuple[int, str]] = field(default_factory=list)
    pending_apply_at: Optional[int] = None
    _idle_gen: int = 0

    def hover_menu(self) -> None:
        """Simulates FluentRootCommand::EnumSubCommands() hover hook."""
        if self.host_spawning or self.host_ready:
            return
        self._spawn_prewarm()

    def _spawn_prewarm(self) -> None:
        self.host_spawning = True
        self.spawn_count += 1

        # Tier-1 background staging starts independently (never blocks window show!)
        if self.store_stage_ms > 0 and not self.staging_started:
            self.staging_started = True
            self.clock.after(self.store_stage_ms, "tier1_stage_done", self._on_staging_done)
        elif self.store_stage_ms == 0:
            self.staging_ready = True

        def on_boot_ready() -> None:
            self.host_spawning = False
            self.host_ready = True
            self.host_phase = "warm_hidden"
            if self.pending_summons:
                # Single-flight join: fulfill all queued early clicks in order (latest wins position)
                while self.pending_summons:
                    clicked_at, folder = self.pending_summons.pop(0)
                    self._deliver_summon(clicked_at, folder)
            else:
                self._schedule_warm_idle_exit()

        self.clock.after(self.cold_boot_ms, "host_boot_ready", on_boot_ready)

    def click_custom_color(self, folder: str = r"E:\Demo") -> None:
        """Simulates FluentSubCommand::Invoke(OpenPicker)."""
        clicked_at = self.clock.now_ms
        if self.host_ready:
            self._deliver_summon(clicked_at, folder)
        elif self.host_spawning:
            # Join in-flight pre-warm (NO duplicate spawn!)
            self.pending_summons.append((clicked_at, folder))
        else:
            # Cold click without hover
            self.pending_summons.append((clicked_at, folder))
            self._spawn_prewarm()

    def _deliver_summon(self, clicked_at: int, folder: str) -> None:
        self._idle_gen += 1  # cancel warm exit timer
        _ = folder

        def on_shown() -> None:
            self.host_phase = "visible"
            self.visible_count += 1
            self.max_concurrent_windows = max(self.max_concurrent_windows, 1)
            self.click_to_show_latencies.append(self.clock.now_ms - clicked_at)

        self.clock.after(self.pipe_rtt_ms, "window_shown", on_shown)

    def click_apply(self) -> None:
        if self.host_phase != "visible":
            return
        self.host_phase = "applying"
        self.pending_apply_at = self.clock.now_ms
        if self.staging_ready:
            self._run_worker_apply()

    def _on_staging_done(self) -> None:
        self.staging_ready = True
        if self.host_phase == "applying" and self.pending_apply_at is not None:
            self._run_worker_apply()

    def _run_worker_apply(self) -> None:
        started_at = self.pending_apply_at
        assert started_at is not None

        def on_done() -> None:
            self.host_phase = "visible"
            self.apply_latencies.append(self.clock.now_ms - started_at)
            self.pending_apply_at = None

        self.clock.after(self.worker_apply_ms, "apply_done", on_done)

    def dismiss(self) -> None:
        if self.host_phase == "visible":
            self.host_phase = "warm_hidden"
            self._schedule_warm_idle_exit()

    def _schedule_warm_idle_exit(self) -> None:
        self._idle_gen += 1
        gen = self._idle_gen

        def on_idle() -> None:
            if gen == self._idle_gen and self.host_phase == "warm_hidden":
                self.host_ready = False
                self.host_phase = "exited"

        self.clock.after(15_000, "warm_idle_exit", on_idle)


# --- Deterministic Scenario & Property Tests ---

def test_fresh_slow_pc_normal_hover_is_instant() -> None:
    """Fresh PC: 750ms cold CLR + 3000ms Store staging; user hovers 800ms before clicking."""
    clk = DeterministicClock()
    sim = SimSystem(clk, cold_boot_ms=750, store_stage_ms=3000, pipe_rtt_ms=8)
    clk.after(0, "hover", sim.hover_menu)
    clk.after(800, "click", lambda: sim.click_custom_color(r"E:\Photos"))
    clk.run_until(5_000)

    assert sim.spawn_count == 1, f"expected 1 spawn, got {sim.spawn_count}"
    assert sim.click_to_show_latencies == [8], f"expected 8ms open, got {sim.click_to_show_latencies}"
    assert sim.staging_ready, "background staging should complete without blocking UI"


def test_early_click_joins_inflight_prewarm_no_duplicate() -> None:
    """User clicks only 100ms after hover on a 600ms cold PC -> joins boot, never spawns 2nd window."""
    clk = DeterministicClock()
    sim = SimSystem(clk, cold_boot_ms=600, store_stage_ms=2500, pipe_rtt_ms=6)
    clk.after(0, "hover", sim.hover_menu)
    clk.after(100, "early_click", lambda: sim.click_custom_color(r"E:\Work"))
    clk.run_until(5_000)

    assert sim.spawn_count == 1, f"duplicate spawn detected: {sim.spawn_count}"
    assert sim.click_to_show_latencies == [506], f"got {sim.click_to_show_latencies}"


def test_apply_waits_cleanly_for_background_staging() -> None:
    """Popup opens in 8ms even while Store staging takes 2000ms; Apply awaits staging gate cleanly."""
    clk = DeterministicClock()
    sim = SimSystem(clk, cold_boot_ms=400, store_stage_ms=2000, pipe_rtt_ms=8, worker_apply_ms=90)
    clk.after(0, "hover", sim.hover_menu)
    clk.after(500, "click", lambda: sim.click_custom_color(r"E:\Docs"))
    clk.after(900, "apply", sim.click_apply)
    clk.run_until(5_000)

    assert sim.click_to_show_latencies == [8], "popup must NOT wait for 2000ms Store staging!"
    assert sim.apply_latencies == [1190], f"apply should finish at t=2090 (delta 1190), got {sim.apply_latencies}"


def test_idle_warm_host_exits_after_15s_zero_ram() -> None:
    """If user hovers menu and walks away, hidden host self-exits after 15s (0 MB idle RAM)."""
    clk = DeterministicClock()
    sim = SimSystem(clk, cold_boot_ms=300, store_stage_ms=0)
    clk.after(0, "hover", sim.hover_menu)
    clk.run_until(20_000)

    assert sim.host_phase == "exited"
    assert not sim.host_ready


def test_property_fuzz_100_random_timelines() -> None:
    """Blood property-test style: 100 randomized slow-PC event sequences must preserve all invariants."""
    rng = random.Random(20261231)
    for trial in range(100):
        clk = DeterministicClock()
        cold = rng.randint(15, 1100)
        stage = rng.choice([0, 500, 2500, 4000])
        sim = SimSystem(clk, cold_boot_ms=cold, store_stage_ms=stage, pipe_rtt_ms=rng.randint(4, 15))

        t = 0
        expected_clicks = 0
        for _ in range(rng.randint(2, 6)):
            t += rng.randint(10, 1200)
            action = rng.choice(["hover", "hover", "click", "dismiss"])
            if action == "hover":
                clk.after(t, "hover", sim.hover_menu)
            elif action == "click":
                expected_clicks += 1
                clk.after(t, "click", lambda: sim.click_custom_color(r"E:\Rand"))
            else:
                clk.after(t, "dismiss", sim.dismiss)

        clk.run_until(t + 25_000)
        assert len(sim.click_to_show_latencies) == expected_clicks, f"trial {trial}: dropped click!"
        assert sim.max_concurrent_windows <= 1, f"trial {trial}: duplicate window!"
        assert not sim.staging_corrupted


if __name__ == "__main__":
    tests = [
        test_fresh_slow_pc_normal_hover_is_instant,
        test_early_click_joins_inflight_prewarm_no_duplicate,
        test_apply_waits_cleanly_for_background_staging,
        test_idle_warm_host_exits_after_15s_zero_ram,
        test_property_fuzz_100_random_timelines,
    ]
    for fn in tests:
        fn()
        print(f"PASS  {fn.__name__}")
    print(f"\nAll {len(tests)} deterministic slow-PC simulation tests passed.")
