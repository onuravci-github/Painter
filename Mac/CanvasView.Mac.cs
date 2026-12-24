using Avalonia.Input;
using SkiaSharp;

namespace Painter;

public sealed partial class CanvasView
{
    /// <summary>Two-finger pinch on the trackpad: zooms around the fingers.</summary>
    protected override void OnInitialized()
    {
        base.OnInitialized();
        PointerTouchPadGestureMagnify += (_, e) =>
        {
            if (Doc == null) return;
            e.Handled = true;
            if (V3.Visible) { V3.Zoom((float)Math.Clamp(1 + (e.Delta.X != 0 ? e.Delta.X : e.Delta.Y), 0.5, 2)); return; }
            ZoomBy(e.GetPosition(this), e.Delta.X != 0 ? e.Delta.X : e.Delta.Y);
        };
    }

    internal void ZoomBy(Point at, double amount) => ZoomAt(Dev(at), Z * (float)Math.Clamp(1 + amount, 0.5, 2));
}
