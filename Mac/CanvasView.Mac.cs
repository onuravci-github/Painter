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
            if (Doc == null || V3.Visible) return;
            e.Handled = true;
            ZoomBy(e.GetPosition(this), e.Delta.X != 0 ? e.Delta.X : e.Delta.Y);
        };
    }

    internal void ZoomBy(Point at, double amount) => ZoomAt(Dev(at), Z * (float)Math.Clamp(1 + amount, 0.5, 2));
}
