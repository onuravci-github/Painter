using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Painter;

/// <summary>Light direction of 3D objects: a small sphere preview; dragging the sun on it changes the shading of all 3D objects.</summary>
public partial class MainWindow
{
    FrameworkElement LightPad()
    {
        const double S = 112, R = S / 2 - 8;
        var root = new Grid { Width = S, Height = S, HorizontalAlignment = HorizontalAlignment.Left, Cursor = Cursors.Hand, Background = Brushes.Transparent,
            ToolTip = Loc.T("light.tip") };
        var ring = new Ellipse { Width = 2 * R + 8, Height = 2 * R + 8, Stroke = U.Line, StrokeThickness = 1, StrokeDashArray = new DoubleCollection { 3, 3 } };
        var ball = new Ellipse { Width = 2 * R * 0.72, Height = 2 * R * 0.72 };
        var sun = new Grid { Width = 22, Height = 22, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false };
        sun.Children.Add(new Ellipse { Fill = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xFF, 0xC8, 0x3D)), Stroke = Brushes.White, StrokeThickness = 2.5,
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 6, ShadowDepth = 1, Opacity = 0.35 } });
        root.Children.Add(ring); root.Children.Add(ball); root.Children.Add(sun);

        void Show(float lx, float ly)
        {
            // preview sphere: the light side is lit, the other side is in shadow
            var g = new RadialGradientBrush { GradientOrigin = new Point(0.5 + lx * 0.38, 0.5 - ly * 0.38), Center = new Point(0.5 + lx * 0.18, 0.5 - ly * 0.18), RadiusX = 0.75, RadiusY = 0.75 };
            g.GradientStops.Add(new GradientStop(System.Windows.Media.Color.FromRgb(0xFF, 0xFF, 0xFF), 0));
            g.GradientStops.Add(new GradientStop(System.Windows.Media.Color.FromRgb(0x8F, 0xB4, 0xFF), 0.35));
            g.GradientStops.Add(new GradientStop(System.Windows.Media.Color.FromRgb(0x2B, 0x4A, 0x9A), 1));
            ball.Fill = g;
            sun.Margin = new Thickness(S / 2 + lx * R - 11, S / 2 - ly * R - 11, 0, 0);
        }
        Show(Settings.LightX, Settings.LightY);
        lightShow = Show;

        DocState before = null; bool dragging = false; long clickId = -1;
        (float, float) At(Point p)
        {
            float x = (float)((p.X - S / 2) / R), y = (float)(-(p.Y - S / 2) / R);
            float d = MathF.Sqrt(x * x + y * y);
            if (d > 0.985f) { x *= 0.985f / d; y *= 0.985f / d; }
            return (x, y);
        }
        void Apply(float x, float y, bool final)
        {
            Settings.LightX = x; Settings.LightY = y;
            Show(x, y);
            if (Doc == null) return;
            Obj3DTool.Relight(Doc, x, y, final ? before : null);
            if (!final) { View.InvalidateAll(); }
        }
        root.MouseLeftButtonDown += (s, e) =>
        {
            if (e.ClickCount == 2)
            {
                // double click: undo the step the first click recorded, return to the default in one step
                if (Doc != null && clickId > 0 && Doc.Undo.CurrentId == clickId && Doc.Undo.UndoName == Loc.T("otool.light_dir")) Doc.Undo.Undo();
                clickId = -1;
                before = Doc?.Capture(); Apply(Obj3DInfo.DefLX, Obj3DInfo.DefLY, true); before = null; Settings.Save(); e.Handled = true; return;
            }
            dragging = true; before = Doc?.Capture(); root.CaptureMouse();
            var (x, y) = At(e.GetPosition(root)); Apply(x, y, false); e.Handled = true;
        };
        root.MouseMove += (s, e) => { if (!dragging) return; var (x, y) = At(e.GetPosition(root)); Apply(x, y, false); };
        root.MouseLeftButtonUp += (s, e) =>
        {
            if (!dragging) return;
            dragging = false; root.ReleaseMouseCapture();
            var (x, y) = At(e.GetPosition(root));
            long id0 = Doc?.Undo.CurrentId ?? 0;
            Apply(x, y, true); before = null; Settings.Save();
            clickId = Doc != null && Doc.Undo.CurrentId != id0 ? Doc.Undo.CurrentId : -1;
        };
        // if capture is lost (Alt+Tab…), end the drag at the last position
        root.LostMouseCapture += (s, e) =>
        {
            if (!dragging) return;
            dragging = false;
            Apply(Settings.LightX, Settings.LightY, true); before = null; Settings.Save();
        };
        return root;
    }

    Action<float, float> lightShow;

    /// <summary>After undo/redo or a document change, sync the panel's sun and the light for new objects to the 3D objects in the document.</summary>
    void SyncLightFromDoc()
    {
        var L = Doc?.Layers.FirstOrDefault(l => l.Obj3D != null);
        if (L == null) return;
        var (x, y) = Obj3DTool.WorldLight(L);
        if (MathF.Abs(x - Settings.LightX) < 1e-4f && MathF.Abs(y - Settings.LightY) < 1e-4f) return;
        Settings.LightX = x; Settings.LightY = y;
        lightShow?.Invoke(x, y);
    }

    /// <summary>Test: set the light direction.</summary>
    internal void TestLight(float x, float y)
    {
        Settings.LightX = x; Settings.LightY = y;
        Obj3DTool.Relight(Doc, x, y, Doc.Capture());
    }
}
