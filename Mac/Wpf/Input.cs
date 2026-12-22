using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using AMouse = Avalonia.Input.MouseButton;

namespace System.Windows.Input
{
    [Flags] public enum ModifierKeys { None = 0, Alt = 1, Control = 2, Shift = 4, Windows = 8 }
    public enum MouseButton { Left, Middle, Right, XButton1, XButton2 }
    public enum MouseButtonState { Released, Pressed }

    public static class Cursors
    {
        static Cursor C(StandardCursorType t) { try { return new Cursor(t); } catch { return Cursor.Default; } }
        public static readonly Cursor Arrow = C(StandardCursorType.Arrow), Hand = C(StandardCursorType.Hand), Cross = C(StandardCursorType.Cross), IBeam = C(StandardCursorType.Ibeam),
            None = C(StandardCursorType.None), Wait = C(StandardCursorType.Wait), AppStarting = C(StandardCursorType.AppStarting), SizeAll = C(StandardCursorType.SizeAll),
            SizeWE = C(StandardCursorType.SizeWestEast), SizeNS = C(StandardCursorType.SizeNorthSouth),
            SizeNWSE = C(StandardCursorType.TopLeftCorner), SizeNESW = C(StandardCursorType.TopRightCorner), No = C(StandardCursorType.No);
    }

    public class MouseEventArgs : EventArgs
    {
        public readonly PointerEventArgs Pointer;
        readonly PointerPointProperties p;
        public MouseEventArgs(PointerEventArgs e) { Pointer = e; p = e.Properties; }
        public Point GetPosition(Visual v) => Pointer.GetPosition(v);
        public object OriginalSource => Pointer.Source;
        public bool Handled { get => Pointer.Handled; set => Pointer.Handled = value; }
        static MouseButtonState S(bool on) => on ? MouseButtonState.Pressed : MouseButtonState.Released;
        public MouseButtonState LeftButton => S(p.IsLeftButtonPressed && !Mouse.LeftIsRight);
        public MouseButtonState RightButton => S(p.IsRightButtonPressed || p.IsLeftButtonPressed && Mouse.LeftIsRight);
        public MouseButtonState MiddleButton => S(p.IsMiddleButtonPressed);
    }

    public sealed class MouseButtonEventArgs(PointerEventArgs e, MouseButton b, int clicks) : MouseEventArgs(e)
    {
        public MouseButton ChangedButton => b;
        public int ClickCount => clicks;
        public static MouseButtonEventArgs Down(PointerPressedEventArgs e)
        {
            var k = e.Properties.PointerUpdateKind;
            var b = k == PointerUpdateKind.RightButtonPressed ? MouseButton.Right : k == PointerUpdateKind.MiddleButtonPressed ? MouseButton.Middle
                  : k == PointerUpdateKind.XButton1Pressed ? MouseButton.XButton1 : k == PointerUpdateKind.XButton2Pressed ? MouseButton.XButton2 : Mouse.LeftIsRight ? MouseButton.Right : MouseButton.Left;
            return new(e, b, e.ClickCount);
        }
        public static MouseButtonEventArgs Up(PointerReleasedEventArgs e) => new(e, e.InitialPressMouseButton switch
        {
            AMouse.Right => MouseButton.Right, AMouse.Middle => MouseButton.Middle, AMouse.XButton1 => MouseButton.XButton1, AMouse.XButton2 => MouseButton.XButton2,
            _ => Mouse.LeftIsRight ? MouseButton.Right : MouseButton.Left
        }, 1);
    }

    /// <summary>Delta: like WPF, 120 per wheel step, up is positive.</summary>
    public sealed class MouseWheelEventArgs(PointerWheelEventArgs e) : MouseEventArgs(e)
    {
        public int Delta => (int)Math.Round((e.Delta.Y != 0 ? e.Delta.Y : e.Delta.X) * 120);
        public Avalonia.Vector Raw => e.Delta;
        /// <summary>From a trackpad or Magic Mouse: smooth, in both directions. It moves the canvas; a wheel zooms it.</summary>
        public bool Smooth => Mouse.IsSmooth(e);
    }

    public sealed class KeyboardFocusChangedEventArgs(FocusChangedEventArgs e) : EventArgs { public object NewFocus => e.NewFocusedElement; }

    public delegate void MouseEventHandler(object sender, MouseEventArgs e);
    public delegate void MouseButtonEventHandler(object sender, MouseButtonEventArgs e);

    public static class Keyboard
    {
        public static ModifierKeys Modifiers { get; internal set; }
        /// <summary>In the window that got the last key.</summary>
        public static object FocusedElement => (Root ?? Painter.App.AnyWindow)?.FocusManager?.GetFocusedElement();
        internal static Avalonia.Controls.TopLevel Root;

        internal static ModifierKeys Map(KeyModifiers m)
        {
            bool mac = OperatingSystem.IsMacOS();
            var r = ModifierKeys.None;
            if (m.HasFlag(mac ? KeyModifiers.Meta : KeyModifiers.Control)) r |= ModifierKeys.Control;
            if (m.HasFlag(KeyModifiers.Alt)) r |= ModifierKeys.Alt;
            if (m.HasFlag(KeyModifiers.Shift)) r |= ModifierKeys.Shift;
            if (m.HasFlag(mac ? KeyModifiers.Control : KeyModifiers.Meta)) r |= ModifierKeys.Windows;
            return r;
        }
    }

    public static class Mouse
    {
        /// <summary>The wait cursor while a file is opened or saved.</summary>
        public static Cursor OverrideCursor { get => null; set { if (Painter.App.AnyWindow is { } w) w.Cursor = value; } }

        /// <summary>On a Mac, Control + click is a right click.</summary>
        internal static bool LeftIsRight;
        static IPointer pointer; static Avalonia.Controls.TopLevel root; static Point at;
        static Control captured;

        public static Point GetPosition(Visual v) => root == null ? default : Avalonia.VisualExtensions.TranslatePoint(root, at, v) ?? default;

        internal static bool Capture(Control c) { if (pointer == null) return false; captured = null; pointer.Capture(c); captured = c; return true; }
        internal static void Release(Control c) { if (captured == c && pointer != null) pointer.Capture(null); }
        internal static bool IsCaptured(Control c) => captured == c && c != null;
        /// <summary>Capture ended: true once, if this element had asked for it.</summary>
        internal static bool Lost(Control c) { if (captured != c || c == null) return false; captured = null; return true; }

        internal static bool IsSmooth(PointerWheelEventArgs e)
        {
            if (e.Delta.X != 0 && !e.KeyModifiers.HasFlag(KeyModifiers.Shift)) return true;
            return Painter.MacNative.SmoothScroll() ?? (e.PlatformDeltaInfo.Unit == Avalonia.Input.Raw.PointerWheelPlatformDeltaUnit.Pixels || e.Delta.Y != Math.Round(e.Delta.Y));
        }

        /// <summary>Follows the mouse and the modifier keys in every window. Class handlers: they run before the windows' own handlers.</summary>
        static Mouse()
        {
            static void On(Avalonia.Controls.TopLevel t, PointerEventArgs e)
            {
                pointer = e.Pointer; root = t; at = e.GetPosition(t); Keyboard.Modifiers = Keyboard.Map(e.KeyModifiers);
                if (e is PointerPressedEventArgs p && p.Properties.PointerUpdateKind == PointerUpdateKind.LeftButtonPressed) LeftIsRight = OperatingSystem.IsMacOS() && e.KeyModifiers.HasFlag(KeyModifiers.Control);
                // Avalonia opens context menus only for the real right button
                if (e is PointerReleasedEventArgs r && LeftIsRight && r.InitialPressMouseButton == AMouse.Left) {
                    var menu = new ContextRequestedEventArgs(e);
                    (e.Source as Interactive)?.RaiseEvent(menu);
                    if (menu.Handled) e.Handled = true; // the menu opened: the button underneath must not click too
                }
            }
            const RoutingStrategies T = RoutingStrategies.Tunnel;
            InputElement.PointerPressedEvent.AddClassHandler<Avalonia.Controls.TopLevel>(On, T, true);
            InputElement.PointerMovedEvent.AddClassHandler<Avalonia.Controls.TopLevel>(On, T, true);
            InputElement.PointerReleasedEvent.AddClassHandler<Avalonia.Controls.TopLevel>(On, T, true);
            InputElement.PointerWheelChangedEvent.AddClassHandler<Avalonia.Controls.TopLevel>(On, T, true);
            InputElement.KeyDownEvent.AddClassHandler<Avalonia.Controls.TopLevel>((t, e) => { Keyboard.Root = t; Keyboard.Modifiers = Keyboard.Map(e.KeyModifiers); }, T, true);
            InputElement.KeyUpEvent.AddClassHandler<Avalonia.Controls.TopLevel>((_, e) => Keyboard.Modifiers = Keyboard.Map(e.KeyModifiers), T, true);
        }
        internal static void Track() { }
    }

    // `element.MouseMove += handler` in the shared files: the property returns a hook, "+" attaches the handler
    public readonly struct MoveHook(Control c, RoutedEvent<PointerEventArgs> ev)
    {
        readonly Control c = c; readonly RoutedEvent<PointerEventArgs> ev = ev;
        public static MoveHook operator +(MoveHook h, MouseEventHandler f) { h.c.AddHandler(h.ev, (s, e) => f(s, new MouseEventArgs(e))); return h; }
    }
    public readonly struct ButtonHook(Control c, MouseButton b, bool down, bool preview)
    {
        readonly Control c = c; readonly MouseButton b = b; readonly bool down = down, preview = preview;
        public static ButtonHook operator +(ButtonHook h, MouseButtonEventHandler f)
        {
            var (c, b) = (h.c, h.b); var r = h.preview ? RoutingStrategies.Tunnel : RoutingStrategies.Bubble;
            if (h.down) c.AddHandler(InputElement.PointerPressedEvent, (s, e) => { var a = MouseButtonEventArgs.Down(e); if (a.ChangedButton == b) f(s, a); }, r);
            else c.AddHandler(InputElement.PointerReleasedEvent, (s, e) =>
            {
                var a = MouseButtonEventArgs.Up(e);
                // Avalonia sends the release to the pressed element even when the mouse has left it; WPF only if it captured the mouse
                if (a.ChangedButton == b && (Mouse.IsCaptured(c) || new Rect(c.Bounds.Size).Contains(e.GetPosition(c)))) f(s, a);
            }, r);
            return h;
        }
    }
    public readonly struct CaptureLostHook(Control c)
    {
        readonly Control c = c;
        public static CaptureLostHook operator +(CaptureLostHook h, EventHandler f) { var c = h.c; c.PointerCaptureLost += (s, e) => { if (Mouse.Lost(c)) f(s, EventArgs.Empty); }; return h; }
    }
    public readonly struct FocusLostHook(Control c)
    {
        readonly Control c = c;
        public static FocusLostHook operator +(FocusLostHook h, EventHandler<KeyboardFocusChangedEventArgs> f) { h.c.LostFocus += (s, e) => f(s, new(e)); return h; }
    }
    public readonly struct ContextHook(Control c)
    {
        readonly Control c = c;
        public static ContextHook operator +(ContextHook h, EventHandler<ContextMenuEventArgs> f) { h.c.AddHandler(Control.ContextRequestedEvent, (s, e) => f(s, new(e)), RoutingStrategies.Tunnel); return h; }
    }
    public sealed class ContextMenuEventArgs(ContextRequestedEventArgs e) : EventArgs { public bool Handled { get => e.Handled; set => e.Handled = value; } }
    public readonly struct DragHook(Control c, RoutedEvent<Avalonia.Input.DragEventArgs> ev, bool preview)
    {
        readonly Control c = c; readonly RoutedEvent<Avalonia.Input.DragEventArgs> ev = ev; readonly bool preview = preview;
        public static DragHook operator +(DragHook h, EventHandler<DragEventArgs> f) { h.c.AddHandler(h.ev, (s, e) => f(s, new DragEventArgs(e)), h.preview ? RoutingStrategies.Tunnel : RoutingStrategies.Bubble); return h; }
    }

    public static class InputExtensions
    {
        extension(Control c)
        {
            public MoveHook MouseMove { get => new(c, InputElement.PointerMovedEvent); set { } }
            public MoveHook MouseEnter { get => new(c, InputElement.PointerEnteredEvent); set { } }
            public MoveHook MouseLeave { get => new(c, InputElement.PointerExitedEvent); set { } }
            public ButtonHook MouseLeftButtonDown { get => new(c, MouseButton.Left, true, false); set { } }
            public ButtonHook MouseLeftButtonUp { get => new(c, MouseButton.Left, false, false); set { } }
            public ButtonHook MouseRightButtonUp { get => new(c, MouseButton.Right, false, false); set { } }
            public ButtonHook PreviewMouseLeftButtonDown { get => new(c, MouseButton.Left, true, true); set { } }
            public ButtonHook PreviewMouseRightButtonDown { get => new(c, MouseButton.Right, true, true); set { } }
            public CaptureLostHook LostMouseCapture { get => new(c); set { } }
            public FocusLostHook LostKeyboardFocus { get => new(c); set { } }
            public ContextHook ContextMenuOpening { get => new(c); set { } }
            public DragHook PreviewDragOver { get => new(c, DragDrop.DragOverEvent, true); set { } }
            public DragHook PreviewDragLeave { get => new(c, DragDrop.DragLeaveEvent, true); set { } }
            public DragHook PreviewDrop { get => new(c, DragDrop.DropEvent, true); set { } }
            public bool IsMouseCaptured => Mouse.IsCaptured(c);
            public bool CaptureMouse() => Mouse.Capture(c);
            public void ReleaseMouseCapture() => Mouse.Release(c);
        }
        extension(KeyEventArgs e) { public Avalonia.Input.Key SystemKey => e.Key; }
    }
}

namespace System.Windows
{
    public static class DataFormats { public const string FileDrop = "FileDrop"; }

    /// <summary>Files dropped from Finder.</summary>
    public sealed class DragEventArgs(Avalonia.Input.DragEventArgs e) : EventArgs
    {
        public DragEventArgs Data => this;
        public bool GetDataPresent(string format) => e.DataTransfer.Contains(DataFormat.File);
        public object GetData(string format) => e.DataTransfer.TryGetFiles()?.Select(f => Avalonia.Platform.Storage.StorageProviderExtensions.TryGetLocalPath(f)).Where(p => p != null).ToArray() ?? Array.Empty<string>();
        public Point GetPosition(Visual v) => e.GetPosition(v);
        public DragDropEffects Effects { get => e.DragEffects; set => e.DragEffects = value; }
        public bool Handled { get => e.Handled; set => e.Handled = value; }
    }
}
