using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using SkiaSharp;

namespace Painter;

/// <summary>The 3D scene's own controls: the bar at the bottom of the canvas and the panel on the right.</summary>
public partial class MainWindow
{
    Button standBtn;
    /// <summary>The tool from before the scene was opened: closing it goes back to that one.</summary>
    Tool before3D;

    /// <summary>Tools that work inside the 3D scene; choosing another one goes back to the flat view.</summary>
    bool Works3D(Tool t) => t is Obj3DTool or BrushTool or FillTool or PickTool;

    void BuildBar3D()
    {
        Bar3DRow.ToolTip = Loc.T("main.view3d_help");
        void Sep() => Bar3DRow.Children.Add(new Border { Width = 1, Height = 20, Background = U.Line, Margin = new Thickness(6, 0, 6, 0) });
        Button Txt(string text, string tip, Action a) { var b = new Button { Style = U.S("FlatBtn"), Content = new TextBlock { Text = text, FontSize = 12.5 }, ToolTip = tip, Padding = new Thickness(10, 5, 10, 5), VerticalAlignment = VerticalAlignment.Center }; b.Click += (s, e) => a(); Bar3DRow.Children.Add(b); return b; }
        Txt(Loc.T("view.front"), null, () => View.V3.LookFrom(0, 3));
        Txt(Loc.T("view.side"), null, () => View.V3.LookFrom(-88, 6));
        Txt(Loc.T("view.top"), null, () => View.V3.LookFrom(0, 88));
        Bar3DRow.Children.Add(U.IconBtn("reset", Loc.T("view.home"), () => View.V3.LookFrom(View3D.HomeYaw, View3D.HomePitch), 16));
        Sep();
        standBtn = Txt(Loc.T("view.stand"), Loc.T("view.stand_tip"), () => View.V3.Stand());
        Sep();
        Bar3DRow.Children.Add(new ContentControl { Content = Icons.Get("gap", 17), Foreground = U.Sub, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 8, 0), ToolTip = Loc.T("view.gap") });
        var sl = new Slider { Width = 90, Minimum = 0, Maximum = 2.5, Value = Settings.LayerGap3D, VerticalAlignment = VerticalAlignment.Center, ToolTip = Loc.T("view.gap") };
        sl.ValueChanged += (s, e) => { View.V3.Gap = (float)sl.Value; Settings.LayerGap3D = (float)sl.Value; View.V3.Structure(); };
        Bar3DRow.Children.Add(sl);
        Sep();
        Bar3DRow.Children.Add(U.IconBtn("export", Loc.T("view.save"), () => _ = SaveView3D(), 17));
        Bar3DRow.Children.Add(U.IconBtn("close", Loc.T("main.close3d_tip"), Toggle3D, 17));
    }

    void SyncBar3D() { if (standBtn != null) standBtn.IsEnabled = View.V3.HasChosen; }

    public void Toggle3D()
    {
        if (View.V3.On) { Leave3D(); if (View.Tool == TObj && before3D != null && before3D != TObj) SelectTool(before3D); else BuildOptions(); }
        else
        {
            CommitText(); if (FloatOps.Commit(Doc)) View.InvalidateAll();
            TCanvas.CancelPending(); // the frame is invisible in 3D: don't let it crop unseen
            View.V3.Enter(); btn3D.IsChecked = true; Bar3D.Visibility = Visibility.Visible;
            before3D = View.Tool; if (View.Tool != TObj) SelectTool(TObj); else BuildOptions(); // the hand for objects first; the brushes are one click away
            SyncBar3D();
        }
        BuildSelActions();
    }

    void Leave3D() { View.V3.Exit(); btn3D.IsChecked = false; Bar3D.Visibility = Visibility.Collapsed; }

    /// <summary>The panel on the right while the scene is open: shapes to put in, surface and light.</summary>
    void ScenePanel()
    {
        PTitle(Loc.T("view.title"));
        Head(Loc.T("panel.objects_3d"), 0);
        var grid = Tiles(); var grp = new List<ToggleButton>();
        foreach (var k in Obj3DRender.Kinds)
            Tile(grid, Art.Solid(k), "cube", Obj3DRender.Name(k), View.V3.Armed == k, () => { TObj.Kind = k; if (View.Tool != TObj) SelectTool(TObj); View.V3.Arm(k); BuildOptions(); }, grp);
        P(new TextBlock { Text = Loc.T("view.shapes_hint"), TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = U.Sub, Margin = new Thickness(0, 4, 0, 0) });
        Divider();
        var L = View.V3.ChosenLayer; if (L != null) TObj.Gloss = L.Obj3D.Gloss;
        Head(Loc.T("panel.surface"), 8);
        P(U.Chips(new[] { Loc.T("panel.matte"), Loc.T("panel.glossy") }, TObj.Gloss ? 1 : 0, i =>
        {
            TObj.Gloss = i == 1; var A = View.V3.ChosenLayer;
            if (A?.Obj3D != null) Obj3DTool.Restyle(Doc, A, A.Obj3D.Color, TObj.Gloss);
            if (View.V3.Armed is string a) View.V3.Arm(a);
        }));
        Head(Loc.T("panel.light"));
        P(LightPad());
        P(new TextBlock { Text = Loc.T("view.hint"), TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = U.Sub, Margin = new Thickness(0, 14, 0, 0) });
        textColorHook = () =>
        {
            if (View.V3.Armed is string a) { View.V3.Arm(a); return; }
            var A = View.Tool == TObj ? View.V3.ChosenLayer : null; if (A?.Obj3D != null && A.Obj3D.Color != Color) Obj3DTool.Restyle(Doc, A, Color, A.Obj3D.Gloss);
        };
        SyncBar3D();
    }

    /// <summary>The scene as it is seen now, as a picture file.</summary>
    public async Task SaveView3D()
    {
        var path = await PickSavePath(ExportDir, SafeName(Loc.F("view.save_name", ProjectName)), ExportFilter, 1, "png"); if (path == null) return;
        try { using var b = View.V3.Picture(); Pix.Save(b, path); RememberExport(path); NotifySaved(path, false, PaintNotice.ThumbOf(b), b.Width, b.Height); }
        catch (Exception ex) { Toast(Loc.F("file.save_failed", ex.Message), seconds: 5); }
    }
}
