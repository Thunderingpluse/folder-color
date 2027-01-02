// Folder Color v2.4.0.0 — Closed-Form Analytic Spring Engine (Blood pkg/motion port)
//   - Designer-friendly SpringSpec(durationSec, bounce) with exact closed-form Under/Critical/Over math
//   - Zero substeps, zero per-frame allocations, interruptible mid-flight via Retarget()
//   - Respects Windows accessibility (SystemParameters.ClientAreaAnimation)
//   - Auto-unsubscribes from CompositionTarget.Rendering when all springs settle -> 0% idle CPU

using System;
using System.Windows;
using System.Windows.Media;

namespace FolderColor.Flyout.V1
{
    public struct SpringSpec
    {
        public readonly double Duration;
        public readonly double Bounce;

        public SpringSpec(double durationSec, double bounce = 0.0)
        {
            Duration = (double.IsNaN(durationSec) || double.IsInfinity(durationSec) || durationSec < 0.01)
                ? 0.01 : Math.Min(durationSec, 1e6);
            Bounce = double.IsNaN(bounce) ? 0.0 : Math.Max(-0.999, Math.Min(0.999, bounce));
        }

        public double Omega { get { return (2.0 * Math.PI) / Duration; } }
        public double Zeta  { get { return (Bounce >= 0.0) ? (1.0 - Bounce) : (1.0 / (1.0 + Bounce)); } }

        // Named WinUI 3 / Blood motion tokens
        public static readonly SpringSpec SnappyPill  = new SpringSpec(0.22, 0.06); // Solid | Glass segmented pill
        public static readonly SpringSpec FrostSlider = new SpringSpec(0.18, 0.00); // 9-level Frost knob (zero overshoot)
        public static readonly SpringSpec ColorGlide  = new SpringSpec(0.26, 0.00); // Recent/preset/hex color glide
    }

    public struct SpringValue
    {
        public double X;
        public double V;
        public double To;

        public bool IsMoving { get { return X != To || V != 0.0; } }

        public static SpringValue Rest(double x)
        {
            double rx = (double.IsNaN(x) || double.IsInfinity(x)) ? 0.0 : x;
            return new SpringValue { X = rx, V = 0.0, To = rx };
        }

        public void Snap(double x)
        {
            double rx = (double.IsNaN(x) || double.IsInfinity(x)) ? 0.0 : x;
            X = rx; V = 0.0; To = rx;
        }

        /// <summary>
        /// Redirects spring toward `target` preserving exact current position & velocity.
        /// If `animationsEnabled` is false (Windows accessibility off), snaps immediately.
        /// </summary>
        public void Retarget(double target, bool animationsEnabled = true)
        {
            if (double.IsNaN(target) || double.IsInfinity(target)) return;
            if (!animationsEnabled)
            {
                X = target; V = 0.0; To = target;
                return;
            }
            To = target;
        }

        /// <summary>
        /// Exact closed-form damped harmonic step by `dt` seconds (zero substeps).
        /// Lands cleanly on `To` when |X - To| < eps and |V| < eps * omega.
        /// Returns true if still moving.
        /// </summary>
        public bool Advance(SpringSpec spec, double dt, double eps = 0.001)
        {
            if (!IsMoving) return false;
            if (dt <= 0.0 || double.IsNaN(dt) || double.IsInfinity(dt)) return IsMoving;
            // Clamp huge dt (e.g. window hidden/resumed) to avoid jarring jumps
            if (dt > 0.1) dt = 0.1;

            double w = spec.Omega;
            double z = spec.Zeta;
            double a = X - To;
            double v0 = V;

            double dx, vNew;
            if (Math.Abs(z - 1.0) < 1e-4)
            {
                // Critically damped: (a + b*t) * e^(-w*t)
                double b = v0 + w * a;
                double e = Math.Exp(-w * dt);
                dx = (a + b * dt) * e;
                vNew = (v0 - w * b * dt) * e;
            }
            else if (z < 1.0)
            {
                // Underdamped: e^(-z*w*t) * (a*cos(wd*t) + c*sin(wd*t))
                double decay = z * w;
                double wd = w * Math.Sqrt(Math.Max(1e-12, 1.0 - z * z));
                double c = (v0 + decay * a) / wd;
                double e = Math.Exp(-decay * dt);
                double cos = Math.Cos(wd * dt);
                double sin = Math.Sin(wd * dt);
                dx = e * (a * cos + c * sin);
                vNew = e * ((c * wd - decay * a) * cos - (a * wd + decay * c) * sin);
            }
            else
            {
                // Overdamped: c1*e^(r1*t) + c2*e^(r2*t)
                double root = Math.Sqrt(Math.Max(1e-12, z * z - 1.0));
                double r1 = -w * (z - root);
                double r2 = -w * (z + root);
                double denom = r1 - r2;
                double c1 = (v0 - r2 * a) / denom;
                double c2 = a - c1;
                double e1 = Math.Exp(r1 * dt);
                double e2 = Math.Exp(r2 * dt);
                dx = c1 * e1 + c2 * e2;
                vNew = c1 * r1 * e1 + c2 * r2 * e2;
            }

            X = To + dx;
            V = vNew;

            if (double.IsNaN(X) || double.IsNaN(V) ||
                (eps > 0.0 && Math.Abs(X - To) < eps && Math.Abs(V) < eps * w))
            {
                X = To;
                V = 0.0;
            }
            return IsMoving;
        }
    }

    /// <summary>
    /// On-demand 60 FPS WPF frame driver: subscribes to CompositionTarget.Rendering ONLY while
    /// springs are moving, and automatically detaches the moment `onStep(dt)` returns false.
    /// </summary>
    public sealed class SpringTicker : IDisposable
    {
        private readonly Func<double, bool> _onStep;
        private bool _attached;
        private long _lastTicks;

        public SpringTicker(Func<double, bool> onStep) { _onStep = onStep; }

        public static bool AnimationsAllowed
        {
            get
            {
                try { return SystemParameters.ClientAreaAnimation; }
                catch { return true; }
            }
        }

        public void Wake()
        {
            if (_attached) return;
            _attached = true;
            _lastTicks = System.Diagnostics.Stopwatch.GetTimestamp();
            CompositionTarget.Rendering += OnRenderFrame;
        }

        public void Stop()
        {
            if (!_attached) return;
            _attached = false;
            CompositionTarget.Rendering -= OnRenderFrame;
        }

        private void OnRenderFrame(object sender, EventArgs e)
        {
            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            double dt = (now - _lastTicks) / (double)System.Diagnostics.Stopwatch.Frequency;
            _lastTicks = now;
            if (dt <= 0.0) return;

            bool keepGoing = false;
            try { keepGoing = _onStep(dt); }
            catch { keepGoing = false; }

            if (!keepGoing) Stop();
        }

        public void Dispose() { Stop(); }
    }
}
