using Avalonia;

namespace System.Windows.Media.Animation
{
    public enum EasingMode { EaseIn, EaseOut }
    public abstract class Ease
    {
        public EasingMode EasingMode = EasingMode.EaseOut;
        protected abstract double Power { get; }
        public double At(double t) => EasingMode == EasingMode.EaseIn ? Math.Pow(t, Power) : 1 - Math.Pow(1 - t, Power);
    }
    public sealed class QuadraticEase : Ease { protected override double Power => 2; }
    public sealed class CubicEase : Ease { protected override double Power => 3; }
    public sealed class QuarticEase : Ease { protected override double Power => 4; }
    public enum RepeatBehavior { Once, Forever }

    /// <summary>A number that moves from one value to another; stays there until BeginAnimation(property, null).</summary>
    public sealed class DoubleAnimation
    {
        public double? From; public double To; public TimeSpan Length;
        public TimeSpan BeginTime; public Ease EasingFunction; public bool AutoReverse; public RepeatBehavior RepeatBehavior;
        public event EventHandler Completed;
        public DoubleAnimation(double to, TimeSpan length) { To = to; Length = length; }
        public DoubleAnimation(double from, double to, TimeSpan length) : this(to, length) => From = from;
        internal void Done() => Completed?.Invoke(this, EventArgs.Empty);
    }

    public static class Animator
    {
        sealed class Run { public AvaloniaObject O; public AvaloniaProperty P; public DoubleAnimation A; public double From; public TimeSpan Start; }
        static readonly List<Run> runs = new(); // only while they move
        /// <summary>The values from before the first animation; forgotten together with the element.</summary>
        static readonly Runtime.CompilerServices.ConditionalWeakTable<AvaloniaObject, Dictionary<AvaloniaProperty, double>> before = new();
        static readonly Diagnostics.Stopwatch clock = Diagnostics.Stopwatch.StartNew();
        static bool on;

        public static void BeginAnimation(this AvaloniaObject o, AvaloniaProperty p, DoubleAnimation a)
        {
            double now = Convert.ToDouble(o.GetValue(p)); if (double.IsNaN(now)) now = 0;
            runs.RemoveAll(r => r.O == o && r.P == p);
            var kept = before.GetValue(o, _ => new());
            if (a == null) { if (kept.Remove(p, out var v)) o.SetValue(p, v); return; }
            kept.TryAdd(p, now);
            var run = new Run { O = o, P = p, A = a, From = a.From ?? now, Start = clock.Elapsed + a.BeginTime };
            runs.Add(run);
            o.SetValue(p, run.From);
            if (!on) { on = true; CompositionTarget.Rendering += Tick; }
        }

        static void Tick(object s, EventArgs e)
        {
            foreach (var r in runs.ToArray())
            {
                if (!runs.Contains(r)) continue;
                double t = (clock.Elapsed - r.Start) / r.A.Length;
                if (t < 0) continue;
                if (r.A.RepeatBehavior == RepeatBehavior.Forever) { t %= r.A.AutoReverse ? 2 : 1; if (t > 1) t = 2 - t; }
                bool end = t >= 1 && r.A.RepeatBehavior != RepeatBehavior.Forever;
                t = Math.Min(1, t);
                r.O.SetValue(r.P, r.From + (r.A.To - r.From) * (r.A.EasingFunction?.At(t) ?? t));
                if (end) { runs.Remove(r); r.A.Done(); }
            }
            if (runs.Count == 0) { on = false; CompositionTarget.Rendering -= Tick; }
        }
    }
}
