using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Painter;

/// <summary>UI size: buttons, panels and text grow; the canvas pixels are not affected.</summary>
public partial class MainWindow
{
    public static readonly double[] UiScales = { 0.9, 1.0, 1.15, 1.25, 1.5, 1.75 };

    void ApplyUiScale(double s)
    {
        s = Math.Clamp(s, 0.75, 2.0);
        var root = (Grid)Content;
        root.RowDefinitions[0].Height = new GridLength(58 * s);
        root.RowDefinitions[2].Height = new GridLength(30 * s);
        root.ColumnDefinitions[1].Width = new GridLength(292 * s);
        var t = new ScaleTransform(s, s); t.Freeze();
        foreach (FrameworkElement e in new FrameworkElement[] { TopBarBorder, StatusBorder, SideBorder, DrawStrip, SelBar, SelActBar, LayersCard, Bar3D, BusyBox, ToastBox, FilePage, ModalHost })
            e.LayoutTransform = t;
#if MAC
        View.FitInsetRight = 304 * s; // the layer list is a little wider: larger buttons
#else
        View.FitInsetRight = 284 * s;
#endif
        View.FitInsetTop = 84 * s; // when centered, don't touch the top-left selection bar
        MinWidth = Math.Min(1100 * s, SystemParameters.WorkArea.Width);
        MinHeight = Math.Min(620 * s, SystemParameters.WorkArea.Height);
        View.Overlay?.InvalidateVisual();
        FitSelBar();
    }

    internal void TestUiScale(double s) { ApplyUiScale(s); View.Fit(); }

    void SetUiScale(double s)
    {
        Settings.UiScale = s; Settings.Save();
        ApplyUiScale(s);
        View.Fit();
    }
}
