using System.Windows.Input;
using Avalonia;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace System.Windows
{
    public enum ResizeMode { CanResize, CanMinimize, NoResize }

    /// <summary>A window with the WPF members the shared code uses.</summary>
    public class Window : Avalonia.Controls.Window
    {
        protected override Type StyleKeyOverride => typeof(Avalonia.Controls.Window);
        public Window() => Mouse.Track();

        public event EventHandler<KeyEventArgs> PreviewKeyDown { add => AddHandler(KeyDownEvent, value, RoutingStrategies.Tunnel); remove => RemoveHandler(KeyDownEvent, value); }
        public event EventHandler<KeyEventArgs> PreviewKeyUp { add => AddHandler(KeyUpEvent, value, RoutingStrategies.Tunnel); remove => RemoveHandler(KeyUpEvent, value); }
        public DragHook Drop { get => new(this, DragDrop.DropEvent, false); set { } }
        public DragHook DragOver { get => new(this, DragDrop.DragOverEvent, false); set { } }
        public DragHook DragLeave { get => new(this, DragDrop.DragLeaveEvent, false); set { } }
        public bool AllowDrop { get => DragDrop.GetAllowDrop(this); set => DragDrop.SetAllowDrop(this, value); }
        public MoveHook MouseEnter { get => new(this, PointerEnteredEvent); set { } }
        public MoveHook MouseLeave { get => new(this, PointerExitedEvent); set { } }
        protected void BeginAnimation(AvaloniaProperty p, Media.Animation.DoubleAnimation a) => Media.Animation.Animator.BeginAnimation(this, p, a);
        public ResizeMode ResizeMode { set => CanResize = value == ResizeMode.CanResize; }
        public object FindResource(string key) => Application.Current.TryGetResource(key, null, out var v) ? v : null;
        public double ActualWidth => Bounds.Width;
        public double ActualHeight => Bounds.Height;
        protected virtual void OnClosing(ComponentModel.CancelEventArgs e) { }
        protected override void OnClosing(Avalonia.Controls.WindowClosingEventArgs e) { OnClosing((ComponentModel.CancelEventArgs)e); base.OnClosing(e); }
    }
}

namespace System.Windows.Controls
{
    /// <summary>TextChanged comes at once, as in WPF (Avalonia sends it a moment later, after "sync" flags are gone).</summary>
    public class TextBox : Avalonia.Controls.TextBox
    {
        protected override Type StyleKeyOverride => typeof(Avalonia.Controls.TextBox);
        public new event EventHandler TextChanged;
        public new string Text { get => base.Text ?? ""; set => base.Text = value; }
        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs e) { base.OnPropertyChanged(e); if (e.Property == TextProperty) TextChanged?.Invoke(this, EventArgs.Empty); }
    }

    /// <summary>
    /// The shared files give text sizes made for Windows (10.5 to 12.5). On a Mac 13 is the normal size and 12 the smallest one
    /// (_Brand\MAC-UI.md); sizes from 13 up stay as they are.
    /// </summary>
    public class TextBlock : Avalonia.Controls.TextBlock
    {
        protected override Type StyleKeyOverride => typeof(Avalonia.Controls.TextBlock);
        public new double FontSize { get => base.FontSize; set => base.FontSize = Mac(value); }
        public static double Mac(double size) => size <= 12 ? 12 : size < 13 ? 13 : size;
    }

    /// <summary>Line height for a font size: room for the dots of Ö, Ü and İ (texts that set their own keep it).</summary>
    public sealed class LineRoom : Avalonia.Data.Converters.IValueConverter
    {
        public static readonly LineRoom I = new();
        public object Convert(object v, Type t, object p, Globalization.CultureInfo c) => v is double size ? Math.Round(size * 1.38) : double.NaN;
        public object ConvertBack(object v, Type t, object p, Globalization.CultureInfo c) => throw new NotSupportedException();
    }

    public class ContextMenu : Avalonia.Controls.ContextMenu
    {
        protected override Type StyleKeyOverride => typeof(Avalonia.Controls.ContextMenu);
        public new bool IsOpen { get => base.IsOpen; set { if (value) Open(PlacementTarget); else Close(); } }
    }

    public class MenuItem : Avalonia.Controls.MenuItem
    {
        protected override Type StyleKeyOverride => typeof(Avalonia.Controls.MenuItem);
        public static readonly StyledProperty<string> InputGestureTextProperty = AvaloniaProperty.Register<MenuItem, string>(nameof(InputGestureText));
        /// <summary>The shortcut shown on the right ("Ctrl+J" becomes ⌘J).</summary>
        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs e)
        {
            base.OnPropertyChanged(e);
            // a disabled entry that is only a text is a heading: it stays readable
            if (e.Property == HeaderProperty || e.Property == IsEnabledProperty) { bool head = Header is Avalonia.Controls.TextBlock && !IsEnabled; if (head != Classes.Contains("Head")) { if (head) Classes.Add("Head"); else Classes.Remove("Head"); } }
        }
        public string InputGestureText { get => GetValue(InputGestureTextProperty); set => SetValue(InputGestureTextProperty, value == "Delete" ? "⌫" : Painter.Loc.Keys(value)); }
    }

    public sealed class Image : Avalonia.Controls.Image;
}

namespace System.Windows.Controls.Primitives
{
    public sealed class ToggleButton : Avalonia.Controls.Primitives.ToggleButton { protected override Type StyleKeyOverride => typeof(Avalonia.Controls.Primitives.ToggleButton); }
    public enum PopupAnimation { None, Fade }
    public sealed class Popup : Avalonia.Controls.Primitives.Popup
    {
        /// <summary>Avalonia needs the popup to belong to an element: it joins its target's tree while it is open.</summary>
        public new bool IsOpen
        {
            get => base.IsOpen;
            set
            {
                if (value == base.IsOpen) return;
                if (!value) { Close(); return; }
                ((Avalonia.Controls.ISetLogicalParent)this).SetParent(null);
                ((Avalonia.Controls.ISetLogicalParent)this).SetParent(PlacementTarget);
                Open();
            }
        }
        public bool StaysOpen { set => IsLightDismissEnabled = !value; }
        public bool AllowsTransparency { set { } }
        public PopupAnimation PopupAnimation { set { } }
    }
}

namespace System.Windows.Shapes
{
    public sealed class Path : Avalonia.Controls.Shapes.Path;
}

namespace System.Windows.Input
{
    /// <summary>For code inside Tool, where "Key" is also a method.</summary>
    public static class Key
    {
        public const Avalonia.Input.Key Escape = Avalonia.Input.Key.Escape, Enter = Avalonia.Input.Key.Enter, Return = Avalonia.Input.Key.Return, Left = Avalonia.Input.Key.Left, Right = Avalonia.Input.Key.Right,
            Up = Avalonia.Input.Key.Up, Down = Avalonia.Input.Key.Down, Delete = Avalonia.Input.Key.Delete, Back = Avalonia.Input.Key.Back, LeftShift = Avalonia.Input.Key.LeftShift, RightShift = Avalonia.Input.Key.RightShift;
    }
}

namespace Painter
{
    /// <summary>Interface size: an element that scales itself together with the space it takes (WPF: LayoutTransform). Shift moves it for small animations.</summary>
    public interface IScaled { ScaleTransform LayoutScale { get; set; } TranslateTransform Shift { get; } }

    sealed class Scaler
    {
        readonly Avalonia.Layout.Layoutable el;
        public readonly TranslateTransform Shift = new();
        ScaleTransform scale = new(1, 1);
        public Scaler(Avalonia.Layout.Layoutable e) { el = e; e.RenderTransformOrigin = RelativePoint.TopLeft; Apply(); }
        public ScaleTransform Scale { get => scale; set { scale = value ?? new(1, 1); Apply(); el.InvalidateMeasure(); } }
        void Apply() => el.RenderTransform = new TransformGroup { Children = { scale, Shift } };
        double S => scale.ScaleX;
        Size local; // wanted size before scaling (margin included)
        // margins are not scaled, everything inside them is
        Size In(Size s, Thickness m) => new(Math.Max(0, (s.Width - m.Left - m.Right) / S) + m.Left + m.Right, Math.Max(0, (s.Height - m.Top - m.Bottom) / S) + m.Top + m.Bottom);
        public Size Measure(Size available, Func<Size, Size> core)
        {
            var m = el.Margin; local = core(In(available, m));
            return new(Math.Max(0, (local.Width - m.Left - m.Right) * S) + m.Left + m.Right, Math.Max(0, (local.Height - m.Top - m.Bottom) * S) + m.Top + m.Bottom);
        }
        /// <summary>What Layoutable.ArrangeCore does, with the unscaled wanted size.</summary>
        public Rect Arrange(Rect slot, Func<Size, Size> arrange)
        {
            var m = el.Margin; var room = In(slot.Size, m);
            double aw = Math.Max(0, room.Width - m.Left - m.Right), ah = Math.Max(0, room.Height - m.Top - m.Bottom), w = aw, h = ah;
            if (el.HorizontalAlignment != HorizontalAlignment.Stretch) w = Math.Min(w, local.Width - m.Left - m.Right);
            if (el.VerticalAlignment != VerticalAlignment.Stretch) h = Math.Min(h, local.Height - m.Top - m.Bottom);
            static double Fit(double v, double fixedTo, double min, double max) => Math.Max(min, Math.Min(double.IsNaN(fixedTo) ? v : fixedTo, max));
            w = Fit(w, el.Width, el.MinWidth, el.MaxWidth); h = Fit(h, el.Height, el.MinHeight, el.MaxHeight);
            var got = arrange(new Size(w, h)); w = Math.Min(got.Width, w); h = Math.Min(got.Height, h);
            double x = el.HorizontalAlignment switch { HorizontalAlignment.Center or HorizontalAlignment.Stretch => (aw - w) / 2, HorizontalAlignment.Right => aw - w, _ => 0 };
            double y = el.VerticalAlignment switch { VerticalAlignment.Center or VerticalAlignment.Stretch => (ah - h) / 2, VerticalAlignment.Bottom => ah - h, _ => 0 };
            return new(Math.Round(slot.X + m.Left + x * S), Math.Round(slot.Y + m.Top + y * S), w, h);
        }
        public bool One => S == 1;
    }

    public sealed class ScaleBorder : Avalonia.Controls.Border, IScaled
    {
        readonly Scaler s;
        public ScaleBorder() => s = new Scaler(this);
        protected override Type StyleKeyOverride => typeof(Avalonia.Controls.Border);
        public ScaleTransform LayoutScale { get => s.Scale; set => s.Scale = value; }
        public TranslateTransform Shift => s.Shift;
        protected override Size MeasureCore(Size a) => s.One ? base.MeasureCore(a) : s.Measure(a, base.MeasureCore);
        protected override void ArrangeCore(Rect r) { if (s.One) base.ArrangeCore(r); else Bounds = s.Arrange(r, ArrangeOverride); }
    }

    public sealed class ScaleGrid : Avalonia.Controls.Grid, IScaled
    {
        readonly Scaler s;
        public ScaleGrid() => s = new Scaler(this);
        public ScaleTransform LayoutScale { get => s.Scale; set => s.Scale = value; }
        public TranslateTransform Shift => s.Shift;
        protected override Size MeasureCore(Size a) => s.One ? base.MeasureCore(a) : s.Measure(a, base.MeasureCore);
        protected override void ArrangeCore(Rect r) { if (s.One) base.ArrangeCore(r); else Bounds = s.Arrange(r, ArrangeOverride); }
    }

    /// <summary>Base of the canvas and its overlay: elements that draw themselves and handle the mouse the way WPF elements do.</summary>
    public abstract class DrawnElement : Control
    {
        protected object FocusVisualStyle { set => FocusAdorner = null; }
        protected double ActualWidth => Bounds.Width;
        protected double ActualHeight => Bounds.Height;
        protected Size RenderSize => Bounds.Size;
        protected void CaptureMouse() => Mouse.Capture(this);
        protected void ReleaseMouseCapture() => Mouse.Release(this);

        public sealed override void Render(Avalonia.Media.DrawingContext d) => OnRender(new System.Windows.Media.DrawingContext(d));
        protected virtual void OnRender(System.Windows.Media.DrawingContext dc) { }
        protected virtual void OnMouseDown(MouseButtonEventArgs e) { }
        protected virtual void OnMouseMove(MouseEventArgs e) { }
        protected virtual void OnMouseUp(MouseButtonEventArgs e) { }
        protected virtual void OnMouseLeave(MouseEventArgs e) { }
        protected virtual void OnMouseWheel(MouseWheelEventArgs e) { }
        protected virtual void OnLostMouseCapture(MouseEventArgs e) { }
        protected virtual void OnResized() { }

        PointerEventArgs lastMove;
        protected override void OnPointerPressed(PointerPressedEventArgs e) { lastMove = e; OnMouseDown(MouseButtonEventArgs.Down(e)); }
        protected override void OnPointerMoved(PointerEventArgs e) { lastMove = e; OnMouseMove(new MouseEventArgs(e)); }
        protected override void OnPointerReleased(PointerReleasedEventArgs e) { lastMove = e; OnMouseUp(MouseButtonEventArgs.Up(e)); }
        protected override void OnPointerExited(PointerEventArgs e) => OnMouseLeave(new MouseEventArgs(e));
        protected override void OnPointerWheelChanged(PointerWheelEventArgs e) => OnMouseWheel(new MouseWheelEventArgs(e));
        protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e) { if (Mouse.Lost(this) && lastMove != null) OnLostMouseCapture(new MouseEventArgs(lastMove)); }
        protected override void OnSizeChanged(Avalonia.Controls.SizeChangedEventArgs e) { base.OnSizeChanged(e); OnResized(); }
    }
}
