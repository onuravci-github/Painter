#if LOCAL_TESTS
using System.Text.Json;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Input;
using NativeMenu = Avalonia.Controls.NativeMenu;
using NativeMenuItem = Avalonia.Controls.NativeMenuItem;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Creaps.Updates;
using SkiaSharp;
using MB = Avalonia.Input.MouseButton;

namespace Painter;

/// <summary>
/// Self-tests of the Mac version (built only with -p:SelfTest=true, never into a release); they run on Windows (preview) and on a real Mac.
/// CREAPS_DATA_DIR must point to an empty folder.
///   --enginetest=folder     files, formats, texts, updates, batch resize inside a sandbox folder
///   --samples=folder        writes the sample documents · --compare=folder  opens and compares samples written by the other system
///   --brushes=folder        pictures of every brush · --brushcheck=. rules every brush keeps · --brushspeed=. times on a 48 megapixel picture
///   --scene=folder          pictures of the 3D scene · --scenespeed=. its speed · --scenetest=folder (2, 3)  works the 3D view with mouse and keyboard · --frametest=folder  the frames in the flat view · --ruletest=folder  what every 3D object promises
///   --uitest=folder         works the window with mouse and keyboard, takes a picture of every screen
///   --aitest=folder         the AI models in CREAPS_DATA_DIR/local/models on a test picture (no download)
///   --menutest=folder       the real menu bar and real key presses on a Mac with a desktop (MacTests.Menu.cs)
///   --getmodels=folder      downloads those models (only used by the workflow, when asked for)
/// </summary>
static partial class MacTests
{
    static int fail, pass;
    static void Check(string name, bool ok, object info = null) { if (ok) pass++; else fail++; Console.WriteLine((ok ? "PASS  " : "FAIL  ") + name + (info == null ? "" : "  [" + info + "]")); }

    public static bool TryRun(string[] args, out int code)
    {
        code = 0; string V(string k) => args.FirstOrDefault(a => a.StartsWith(k))?[k.Length..].Trim('"');
        (string dir, Action<string> run) = V("--enginetest=") is string e ? (e, (Action<string>)Engine) : V("--scenetest=") is string st3 ? (st3, SceneUi) : V("--scenetest2=") is string st4 ? (st4, SceneUi2) : V("--scenetest3=") is string st5 ? (st5, SceneUi3) : V("--frametest=") is string st6 ? (st6, FrameUi) : V("--ruletest=") is string st7 ? (st7, RulesUi) : V("--scene=") is string sc3 ? (sc3, SceneSheet.Write) : V("--scenespeed=") is string sv ? (sv, _ => Console.WriteLine(SceneSheet.Speed())) : V("--brushes=") is string bs ? (bs, BrushSheet.Write) : V("--brushcheck=") is string bc ? (bc, _ => BrushSheet.Check(Check)) : V("--brushspeed=") is string bv ? (bv, _ => Console.WriteLine(BrushSheet.Speed())) : V("--samples=") is string s ? (s, SampleDocs.Write) : V("--compare=") is string c ? (c, d => SampleDocs.Check(d, Check))
            : V("--uitest=") is string u ? (u, Ui) : V("--aitest=") is string a ? (a, Ai) : V("--getmodels=") is string g ? (g, GetModels) : V("--menutest=") is string m ? (m, MenuTest) : V("--menupart=") is string mp ? (mp, MenuPart) : (null, null);
        if (run == null && args.Any(a => a.StartsWith("--") && a != "--tray")) { Console.WriteLine("unknown test: " + string.Join(" ", args)); code = 2; return true; } // never opens a window by mistake
        if (run == null) return false;
        if (!AppPaths.IsTestData) { Console.WriteLine("CREAPS_DATA_DIR is not set"); code = 2; return true; }
        try { run(dir); } catch (Exception x) { Check("no exception", false, x); }
        Console.WriteLine($"{pass} passed, {fail} failed"); code = fail == 0 ? 0 : 1; return true;
    }

    // ---------- without a window ----------

    static void Engine(string box)
    {
        box = Path.GetFullPath(box); Directory.CreateDirectory(box);
        // texts
        foreach (var l in Loc.Languages)
        {
            var t = Loc.Table(l); var o = Loc.Table(l == "en" ? "tr" : "en");
            Check($"texts {l}: every key in both languages", t.Keys.All(o.ContainsKey), string.Join(", ", t.Keys.Where(k => !o.ContainsKey(k)).Take(5)));
            var win = t.Where(k => System.Text.RegularExpressions.Regex.IsMatch(k.Value, @"\bCtrl\b|\bExplorer\b|\bWindows\b|Gezgin")).Select(k => k.Key).Where(k => !k.StartsWith("creaps.hub")).ToList();
            Check($"texts {l}: no Windows words", win.Count == 0, string.Join(", ", win));
            Loc.Init(l); bool fine = true; foreach (var k in t.Keys) try { string.Format(Loc.Culture, Loc.T(k), new object[10]); } catch { fine = false; } Check($"texts {l}: all can be filled in", fine);
        }
        Check("shortcuts are written the Mac way", Loc.Keys("Save (Ctrl+Shift+S) · Ctrl+E · Alt+click · Shift") == "Save (⇧⌘S) · ⌘E · ⌥ + click · ⇧", Loc.Keys("Save (Ctrl+Shift+S) · Ctrl+E · Alt+click · Shift"));
        Check("data stays in the test folder", AppPaths.Data == Environment.GetEnvironmentVariable("CREAPS_DATA_DIR").Trim() && ModelStore.Dir.StartsWith(AppPaths.Data));

        // picture formats: written and read back
        using (var pic = Pix.New(90, 60, SKColors.CornflowerBlue))
        {
            using (var c = new SKCanvas(pic)) using (var p = new SKPaint { Color = SKColors.Gold }) c.DrawRect(10, 10, 30, 20, p);
            foreach (var x in new[] { "png", "jpg", "webp", "bmp" })
            {
                var f = Path.Combine(box, "çizim." + x); Pix.Save(pic, f, 95); using var b = Pix.Load(f); var (max, _, avg) = SampleDocs.Compare(pic, b);
                Check($"format {x}: saved and read back", b != null && (x is "png" or "bmp" ? max == 0 : avg < 6), $"max {max}, average {avg:0.0}"); Check($"format {x}: size from the header", BatchResize.PeekSize(f) == (90, 60));
            }
            if (OperatingSystem.IsMacOS())
            {
                foreach (var x in new[] { "tiff", "heic" })
                {
                    var f = Path.Combine(box, "çizim." + x); using (var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("/usr/bin/sips", new[] { "-s", "format", x, Path.Combine(box, "çizim.png"), "--out", f }) { RedirectStandardOutput = true, RedirectStandardError = true })) p.WaitForExit();
                    if (!File.Exists(f)) { Console.WriteLine("----  " + x + ": this Mac can't write it, not tested"); continue; }
                    using var b = Pix.Load(f); var (max, _, avg) = SampleDocs.Compare(pic, b); Check($"format {x}: read by macOS", b != null && avg < 6, $"max {max}, average {avg:0.0}"); Check($"format {x}: size from the header", BatchResize.PeekSize(f) == (90, 60), BatchResize.PeekSize(f));
                }
            }
        }
        File.WriteAllText(Path.Combine(box, "bozuk.png"), "not a picture"); Check("a broken file is refused, not a crash", Pix.Load(Path.Combine(box, "bozuk.png")) == null);

        // samples written and read on this system
        SampleDocs.Write(Path.Combine(box, "samples")); SampleDocs.Check(Path.Combine(box, "samples"), Check);

        // batch resize: never replaces a file unless asked
        var src = Path.Combine(box, "foto.jpg"); using (var b = Pix.New(400, 200, SKColors.Teal)) Pix.Save(b, src);
        var r1 = BatchResize.Process(src, new ResizeSpec { Percent = 0.5f }); var r2 = BatchResize.Process(src, new ResizeSpec { Percent = 0.5f });
        Check("resize: new files next to the original", r1 != src && r2 != r1 && BatchResize.PeekSize(r1) == (200, 100) && BatchResize.PeekSize(src) == (400, 200), Path.GetFileName(r1) + ", " + Path.GetFileName(r2));
        Check("resize: fit to square with border", BatchResize.PeekSize(BatchResize.Process(src, new ResizeSpec { W = 300, H = 300, Mode = FitMode.Pad, Pad = SKColors.Black, Format = "png" })) == (300, 300));

        // save dialog answers
        var types = new List<Avalonia.Platform.Storage.FilePickerFileType> { new("P") { Patterns = new[] { "*.painter" } }, new("PNG") { Patterns = new[] { "*.png" } }, new("JPEG") { Patterns = new[] { "*.jpg" } } };
        Check("save: extension is completed", FilePick.WithExtension("/x/resim", types, types[1], "painter") == "/x/resim.png" && FilePick.WithExtension("/x/resim.jpg", types, types[0], "painter") == "/x/resim.jpg" && FilePick.WithExtension("/x/v1.2 taslak", types, types[0], "painter") == "/x/v1.2 taslak.painter" && FilePick.WithExtension("/x/a.jpeg", types, types[2], "jpg") == "/x/a.jpeg");
        Check("save: a free name is found", MainWindow.UniquePath(box, "foto", ".jpg").EndsWith("foto (2).jpg"));

        // updates: GitHub's answer
        string arch = System.Runtime.InteropServices.RuntimeInformation.OSArchitecture == System.Runtime.InteropServices.Architecture.Arm64 ? "arm64" : "x64", up = "https://github.com/onuravci-github/Painter/releases/download/v9.0.0/";
        UpdateInfo Rel(string tag, params (string n, string u)[] a) { using var doc = JsonDocument.Parse(JsonSerializer.Serialize(new { tag_name = tag, body = "English\r\n\r\n## Türkçe\r\nTürkçe", assets = a.Select(x => new { name = x.n, browser_download_url = x.u }) })); return MacUpdate.Read(doc.RootElement, "0.0.4"); }
        string z = $"Painter-9.0.0-Mac-{arch}.zip"; var good = Rel("v9.0.0", (z, up + z), (z + ".sha256", up + z + ".sha256"));
        Check("update: newer version with a Mac file is offered", good.Status == UpdateStatus.Available && good.Notes("tr") == "Türkçe" && good.Notes("en") == "English");
        Check("update: a release without a Mac file is not offered", Rel("v9.0.0", ("Painter-9.0.0-Setup.exe", up + "Painter-9.0.0-Setup.exe")).Status == UpdateStatus.UpToDate);
        Check("update: a file from elsewhere is not offered", Rel("v9.0.0", (z, "https://example.com/" + z), (z + ".sha256", up + z + ".sha256")).Status == UpdateStatus.UpToDate);
        Check("update: a build outside an app package never updates", OperatingSystem.IsMacOS() && MacNative.Bundle != null || MacUpdate.Installed() == null);

        var st = Settings.Load(); st.UiScale = 1.25; st.Save(); Check("settings are kept", Settings.Load().UiScale == 1.25); st.UiScale = 1; st.Save();
        Check("feedback mail names macOS, not Windows", Uri.UnescapeDataString(CreapsLinks.FeedbackMailto("Painter", "1", true)).Contains("macOS"));
    }

    // ---------- the window ----------

    /// <summary>Runs the app's real message loop (timers included) for a while, or until the condition holds.</summary>
    static void Pump(double seconds, Func<bool> until = null)
    {
        var frame = new DispatcherFrame(); var end = DateTime.Now.AddSeconds(seconds);
        var t = new Avalonia.Threading.DispatcherTimer(TimeSpan.FromMilliseconds(12), DispatcherPriority.Normal, (_, _) => { AvaloniaHeadlessPlatform.ForceRenderTimerTick(); if (DateTime.Now > end || until?.Invoke() == true) frame.Continue = false; });
        t.Start(); Dispatcher.UIThread.PushFrame(frame); t.Stop();
    }

    static string shots;
    static void Shot(string name, Avalonia.Controls.TopLevel of)
    {
        Pump(0.35); using var b = of.CaptureRenderedFrame(); Check("picture " + name, b != null);
#pragma warning disable CS0618
        b?.Save(Path.Combine(shots, name + ".png"));
#pragma warning restore CS0618
    }

    static MainWindow Start(string dir)
    {
        shots = dir; Directory.CreateDirectory(dir);
        AppBuilder.Configure<App>().WithPainterFont().UseSkia().UseHarfBuzz().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        Dispatcher.UIThread.UnhandledException += (_, e) => { e.Handled = true; Check("no error in the window", false, e.Exception); };
        MainWindow.ProjectsDirOverride = Path.Combine(dir, "projects");
        var w = App.CreateMain(); w.Settings.LastExportDir = dir; w.Settings.ObjectsOnNewLayer = true; w.Settings.UiScale = 1; w.Width = 1440; w.Height = 900; w.Show(); w.TestUiScale(1); Pump(0.5); return w;
    }

    static readonly RawInputModifiers Cmd = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;

    static void Ui(string dir)
    {
        var w = Start(dir); var v = w.View;
        Point P(double x, double y) => v.TranslatePoint(v.DocToDip(new SKPoint((float)x, (float)y)), w).Value;   // document point → window
        void Drag(double x0, double y0, double x1, double y1, MB b = MB.Left, RawInputModifiers m = 0)
        {
            var held = m | (b == MB.Left ? RawInputModifiers.LeftMouseButton : b == MB.Right ? RawInputModifiers.RightMouseButton : RawInputModifiers.MiddleMouseButton);
            w.MouseMove(P(x0, y0), m); w.MouseDown(P(x0, y0), b, m); for (int i = 1; i <= 12; i++) { w.MouseMove(P(x0 + (x1 - x0) * i / 12, y0 + (y1 - y0) * i / 12), held); Pump(0.01); } w.MouseUp(P(x1, y1), b, m); Pump(0.05);
        }
        void K(Key k, RawInputModifiers m = 0) { w.KeyPress(k, m, PhysicalKey.None, null); w.KeyRelease(k, m, PhysicalKey.None, null); Pump(0.05); }
        SKColor At(float x, float y) => Render.Sample(w.Doc, new SKPoint(x, y));
        void Click(Visual t) { var p = t.TranslatePoint(new Point(t.Bounds.Width / 2, t.Bounds.Height / 2), w).Value; w.MouseMove(p); w.MouseDown(p, MB.Left); w.MouseUp(p, MB.Left); Pump(0.15); }

        // --- painting with both buttons, undo by keyboard, zoom, pan
        w.SetDoc(Doc.Blank(1000, 700, SKColors.White)); v.Fit(); Pump(0.3); w.SelectBrush(BrushKind.Brush); w.Settings.Sizes["Brush"] = 40; w.SetColor(SKColors.Red); w.SetColor2(SKColors.Blue);
        Check("canvas fills its place", v.PixelWidth > 900 && v.Z > 0.5f, $"{v.PixelWidth}x{v.PixelHeight} zoom {v.Z}");
        Drag(200, 200, 600, 200); Check("brush: left button paints with the first color", At(400, 200).Red > 200 && At(400, 200).Blue < 80, At(400, 200));
        Drag(200, 400, 600, 400, MB.Right); Check("brush: right button paints with the second color", At(400, 400).Blue > 200 && At(400, 400).Red < 80, At(400, 400));
        K(Key.Z, Cmd); Check("⌘Z undoes", At(400, 400).Alpha == 0, $"{At(400, 400)} {Keyboard.Modifiers} {w.Doc.Undo.UndoName}/{w.Doc.Undo.RedoName}"); K(Key.Z, Cmd | RawInputModifiers.Shift); Check("⇧⌘Z does it again", At(400, 400).Blue > 200, $"{At(400, 400)} {Keyboard.Modifiers} {w.Doc.Undo.UndoName}/{w.Doc.Undo.RedoName}");
        float z = v.Z; w.MouseMove(P(500, 350)); w.MouseWheel(P(500, 350), new Vector(0, 1)); Pump(0.05); Check("mouse wheel zooms in", v.Z > z, v.Z); K(Key.D0, Cmd); Pump(0.1); Check("⌘0 fits", Math.Abs(v.Z - z) < 1e-3);
        float ox = v.Ox, oy = v.Oy; w.MouseWheel(P(500, 350), new Vector(0.7, 0.35)); Pump(0.05); Check("two fingers on the trackpad move the canvas", v.Z == z && v.Ox > ox && v.Oy > oy, $"{v.Ox - ox}, {v.Oy - oy}"); v.Fit();
        var a0 = v.DipToDoc(new Point(400, 300)); v.ZoomBy(new Point(400, 300), 0.25); var a1 = v.DipToDoc(new Point(400, 300)); Check("pinch zooms around the fingers", v.Z > z * 1.2f && SKPoint.Distance(a0, a1) < 2, v.Z); v.Fit(); Pump(0.1);
        w.KeyPress(Key.Space, 0, PhysicalKey.Space, " "); ox = v.Ox; Drag(500, 350, 600, 350); w.KeyRelease(Key.Space, 0, PhysicalKey.Space, " "); Check("space + drag moves the canvas", v.Ox > ox + 20); v.Fit(); Pump(0.1);
        Shot("01-draw", w);
        if (OperatingSystem.IsMacOS()) { Drag(200, 550, 600, 550, MB.Left, RawInputModifiers.Control); Check("⌃ + drag paints with the second color", At(400, 550).Blue > 200 && At(400, 550).Red < 80, At(400, 550)); }

        // --- shapes, 3D, text, selection
        K(Key.U); w.TVec.Kind = "star"; Drag(650, 80, 880, 300); Check("shape drawn as an editable layer", w.Doc.Layers.Any(l => l.Vec?.Kind == "star"), w.Doc.Layers.Count); Shot("02-shape", w);
        K(Key.O); w.TObj.Kind = "torus"; Drag(100, 450, 330, 680); Pump(0.3); Check("3D object placed", w.Doc.Layers.Any(l => l.Obj3D?.Kind == "torus")); Shot("03-object", w);
        K(Key.T); w.MouseMove(P(420, 520)); w.MouseDown(P(420, 520), MB.Left); w.MouseUp(P(420, 520), MB.Left); Pump(0.3); Check("text box opens", w.TextEditing); w.KeyTextInput("Merhaba"); Pump(0.2); Check("a frame shows where the text is", w.FloatLayer.GetVisualDescendants().OfType<Rectangle>().Any()); Shot("04-text", w); w.CommitText(); Pump(0.1);
        Check("text becomes a layer", w.Doc.Layers.Any(l => l.Text?.Text == "Merhaba"), string.Join(", ", w.Doc.Layers.Select(l => l.Name)));
        K(Key.M); w.TSelect.Shape = SelShape.Rectangle; Drag(180, 150, 500, 460); DocOps.SetActive(w.Doc, w.Doc.Layers[0]); Check("selection drawn", w.Doc.Sel != null && Math.Abs(w.Doc.Sel.Bounds.Width - 320) < 12, w.Doc.Sel?.Bounds); Shot("05-selection", w);
        int layers = w.Doc.Layers.Count; K(Key.J, Cmd); Check("⌘J moves the selection to a layer", w.Doc.Layers.Count == layers + 1); K(Key.V); Pump(0.2); Shot("06-move", w); K(Key.D, Cmd);
        K(Key.C, Cmd); Pump(0.3); var pasted = MacClipboard.Paste(); Pump(2, () => pasted.IsCompleted); Check("copy and paste through the clipboard", pasted.IsCompletedSuccessfully && pasted.Result.Count == 1, pasted.IsCompleted ? pasted.Result.Count : "no answer");

        // --- layer list
        w.Toggle3D(); Pump(0.9); Shot("07-layers-3d", w); w.Toggle3D(); Pump(0.4);
        w.TestLayerClick(1, ""); w.TestLayerClick(2, "ctrl"); Pump(0.2); w.TestLayerHover(1); Shot("08-layers", w);
        w.TestLayerClick(0, ""); var top = w.Doc.Layers[^1]; w.TestLayerDragBegin(0); Pump(0.1); w.TestLayerDragTo(100); Pump(0.2); w.TestLayerDrop(false); Pump(0.5); Check("a layer can be dragged to another place", w.Doc.Layers[^1] != top && w.Doc.Layers.Contains(top));

        // right click on a layer: its menu; the entry works
        var row = w.LayerList.Children.OfType<Border>().Last(); var rp = row.TranslatePoint(new Point(90, 20), w).Value; w.MouseMove(rp); w.MouseDown(rp, MB.Right); w.MouseUp(rp, MB.Right); Pump(0.4); Shot("08b-layer-menu", w);
        var dup = w.GetVisualDescendants().OfType<MenuItem>().FirstOrDefault(i => i.Header as string == Loc.T("layers.duplicate")); layers = w.Doc.Layers.Count; Check("right click opens the layer menu", dup != null); if (OperatingSystem.IsMacOS()) { K(Key.Escape); w.MouseDown(rp, MB.Left, RawInputModifiers.Control); w.MouseUp(rp, MB.Left, RawInputModifiers.Control); Pump(0.4); dup = w.GetVisualDescendants().OfType<MenuItem>().FirstOrDefault(i => i.Header as string == Loc.T("layers.duplicate")); Check("⌃-click opens the layer menu", dup != null); }
        if (dup != null) { Click(dup); Pump(0.3); Check("layer menu: duplicate works", w.Doc.Layers.Count == layers + 1); w.MenuUndo(false); }

        // --- color picker
        w.SelectBrush(BrushKind.Brush); Pump(0.2); var ring = w.ColorArea.GetVisualDescendants().OfType<Border>().First(b => (b.ToolTip as string) == Loc.T("panel.color1_tip")); Click(ring); Pump(0.4); bool Picker() => w.GetVisualDescendants().OfType<TextBox>().Any(t => t.IsVisible && t.Text == "#FF0000"); Check("color picker opens", Picker()); Shot("09-color", w);
        w.KeyPress(Key.Escape, 0, PhysicalKey.Escape, null); w.MouseDown(new Point(700, 890), MB.Left); w.MouseUp(new Point(700, 890), MB.Left); Pump(0.3); Check("color picker closes with a click elsewhere", !Picker());

        // --- canvas: crop frame, size, rotate
        K(Key.C); w.TCanvas.Propose(1); Pump(0.3); Shot("10-crop", w); w.TCanvas.ApplyPending(); Pump(0.2); Check("crop to a square", w.Doc.W == w.Doc.H, $"{w.Doc.W}x{w.Doc.H}"); DocOps.Resample(w.Doc, 350, 350); Check("resize the picture", w.Doc.W == 350); w.MenuUndo(false); w.MenuUndo(false); v.Fit();

        // --- collage
        var ph = Path.Combine(dir, "foto.jpg"); using (var b = Pix.New(1200, 800, SKColors.Coral)) { using var c = new SKCanvas(b); using var p = new SKPaint { IsAntialias = true, Color = SKColors.White }; c.DrawCircle(600, 400, 250, p); Pix.Save(b, ph); }
        w.SetDoc(CollageOps.NewDoc(2000, 2000, 5)); w.SelectTool(w.TCollage); CollageOps.Change(w.Doc, "photo", () => { foreach (var c in w.Doc.Collage.Cells.Take(3)) c.Src = Pix.Load(ph); }); w.TCollage.Sel = 0; w.BuildOptions(); v.Fit(); Pump(0.3); Shot("11-collage", w);
        Check("collage: photos fill their cells", w.Doc.Layers.Count(l => l.Bmp != null) >= 3);

        // --- file page and saving: nothing is replaced silently
        w.FilePageMotion = false; w.ShowFilePage(); Pump(0.4); Shot("12-file", w); w.HideFilePage(); Pump(0.2);
        w.SaveDialogHook = (d, n, x) => Path.Combine(dir, "Kolaj." + x); var saved = w.Save(); Pump(3, () => saved.IsCompleted); var proj = Path.Combine(dir, "Kolaj.painter"); Check("save writes a project", saved.Result && File.Exists(proj)); Shot("13-saved", w);
        var q1 = w.QuickSave(".png"); var q2 = w.QuickSave(".png"); Pump(0.2); Check("quick save never replaces a file", q1 != q2 && File.Exists(q1) && File.Exists(q2), Path.GetFileName(q1) + ", " + Path.GetFileName(q2));
        var open = w.OpenFromFinder(new List<string> { proj }); Pump(3, () => open.IsCompleted); Check("a project from Finder opens", w.Doc.Collage != null && w.Doc.FilePath == proj && w.ProjectName == "Kolaj"); w.SaveDialogHook = null;
        open = w.OpenFromFinder(new List<string> { ph, ph }); Pump(3, () => open.IsCompleted); Check("several pictures from Finder: one opens, the rest become layers", w.Doc.Layers.Count == 2 && w.Doc.FilePath == ph, w.Doc.Layers.Count);

        // --- questions, new picture, unsaved work
        w.ShowNewDialog(); Pump(0.3); Shot("14-new", w); K(Key.Escape); var ask = w.Close2(); Pump(0.5); Shot("15-unsaved", w); K(Key.Escape); Pump(0.3); Check("closing with unsaved work asks first, Esc keeps the window", w.IsVisible);

        // --- nothing waits forever, nothing goes to the wrong file, typed text is saved
        var q0 = w.Ask("1", "", "a", "b"); var q9 = w.Ask("2", "", "a", "b"); Pump(0.1); Check("a new question answers the old one with 'cancel'", q0.IsCompleted && q0.Result == 1 && !q9.IsCompleted); bool ran = false; w.Menu(() => ran = true); Check("menu bar waits while a question is open", !ran); K(Key.Escape); Check("Esc cancels", q9.IsCompleted && q9.Result == 1); w.Menu(() => ran = true); Check("menu bar works again", ran);
        w.SetDoc(Doc.Blank(400, 300, SKColors.White)); w.SelectTool(w.TText); w.BeginTextEdit(null, new SKPoint(40, 40)); Pump(0.2); w.TestType("yarım"); w.QuickSave(".png"); Check("text being typed is saved too", w.Doc.Layers.Any(l => l.Text?.Text == "yarım") && !w.TextEditing);

        // --- settings menu, themes, interface size
        w.OpenSettings(); Pump(0.5); Shot("16-settings", w); w.TestMenuClose(); Pump(0.2);
        w.SetDoc(SampleDocs.All.First(s => s.name == "objects").make()); w.SelectTool(w.TObj); v.Fit();
        foreach (var t in Theme.All.Skip(1)) { w.TestLayerTheme(t.Id); w.BuildOptions(); v.InvalidateAll(); Pump(0.3); Shot("17-theme-" + t.Id, w); } w.TestLayerTheme("classic"); w.BuildOptions();
        double side = w.SideBorder.Bounds.Width; w.TestUiScale(1.25); Pump(0.4); Shot("18-size-125", w); Check("interface size: panel grows, canvas pixels don't", Math.Abs(w.ColumnWidth() - 292 * 1.25) < 1); w.TestUiScale(1); Pump(0.2);

        // --- pictures at once
        using (var b = Pix.New(800, 600, SKColors.SeaGreen)) Pix.Save(b, Path.Combine(dir, "ikinci.png")); var rw = w.ShowResizer(new[] { ph, Path.Combine(dir, "ikinci.png") }); Pump(0.8); Shot("19-resize", rw); rw.Close(); Pump(0.2);

        // --- desktop notices and AI download question
        w.ForceDesktopNotice = true; PaintNotice.ForceShow = true; var n1 = w.NotifySaved(q1, false); Pump(0.9); n1.Hold(); Shot("20-notice", n1); n1.Close();
        var n2 = w.ShowUpdateNotice(new UpdateInfo { Version = "9.0.0", NotesEnglish = "- New brush\n- Faster start", NotesTurkish = "- Yeni fırça\n- Daha hızlı açılış" }, true); Pump(0.9); n2.Hold(); Shot("21-update", n2); n2.Close(); w.ForceDesktopNotice = false;
        _ = w.EnsureModels(ModelStore.Sam, Loc.T("ai.magic_tool")); Pump(0.4); Shot("22-models", w); K(Key.Escape); Pump(0.2); Check("models are not downloaded without a yes", !ModelStore.HasAll(ModelStore.Sam) && (!Directory.Exists(ModelStore.Dir) || !Directory.EnumerateFiles(ModelStore.Dir, "*.part").Any()) || AI.HasSam);

        // --- a Retina screen: twice the pixels, the mouse still hits the right place
        w.SetDoc(Doc.Blank(1000, 700, SKColors.White)); w.SelectBrush(BrushKind.Brush); w.SetColor(SKColors.Red); w.SetRenderScaling(2); v.InvalidateAll(); Pump(0.5); v.Fit(); Pump(0.2); Drag(250, 300, 700, 300);
        Check("Retina: canvas has twice the pixels", v.Dpi == 2 && v.PixelWidth > 1800, $"{v.Dpi} {v.PixelWidth}"); Check("Retina: brush paints under the mouse", At(500, 300).Red > 200 && At(500, 360).Alpha == 0); Shot("23-retina", w);
        using (var f = Pix.Load(Path.Combine(dir, "23-retina.png"))) { SKColor Px(double x, double y) { var p = P(x, y); return f.GetPixel((int)(p.X * f.Width / w.Bounds.Width), (int)(p.Y * f.Height / w.Bounds.Height)); } Check("Retina: the screen shows the stroke where it was painted", Px(500, 300).Red > 200 && Px(500, 300).Blue < 60 && Px(500, 340) == SKColors.White && Px(3, 3) == SKColors.White && Px(997, 697) == SKColors.White, $"{f.Width}x{f.Height} {Px(500, 300)} {Px(500, 340)} {Px(3, 3)}"); }
         w.SetRenderScaling(1); Pump(0.2);

        // --- files dropped from Finder
        var gf = w.StorageProvider.TryGetFileFromPathAsync(new Uri(ph)); Pump(2, () => gf.IsCompleted);
        if (gf.IsCompletedSuccessfully && gf.Result != null)
        {
            var data = new DataTransfer(); data.Add(DataTransferItem.CreateFile(gf.Result)); int before = w.Doc.Layers.Count; var dp = P(400, 300);
            w.DragDrop(dp, Avalonia.Input.Raw.RawDragEventType.DragEnter, data, DragDropEffects.Copy); w.DragDrop(dp, Avalonia.Input.Raw.RawDragEventType.DragOver, data, DragDropEffects.Copy); w.DragDrop(dp, Avalonia.Input.Raw.RawDragEventType.Drop, data, DragDropEffects.Copy); Pump(0.5);
            Check("a picture dropped on the canvas becomes a layer", w.Doc.Layers.Count == before + 1, w.Doc.Layers.Count);
        }
        else Console.WriteLine("----  file drop: no file access in this test window, not tested");

        // --- the look on a Mac (_Brand\MAC-UI.md)
        MacMenu.Window(w); Pump(0.1);
        w.SetDoc(SampleDocs.All.First(s => s.name == "layers").make()); w.SelectBrush(BrushKind.Brush); Pump(0.3);
        void Looks(string where, Visual root)
        {
            var seen = root.GetVisualDescendants().OfType<Control>().Where(c => c.IsEffectivelyVisible && c.Bounds.Width > 0).ToList();
            var small = seen.OfType<Avalonia.Controls.TextBlock>().Where(t => !string.IsNullOrEmpty(t.Text) && t.FontSize < 12).Select(t => $"{t.Text} {t.FontSize}").Distinct().ToList(); Check(where + ": no text below 12", small.Count == 0, string.Join(", ", small.Take(8)));
            var tiny = seen.Where(c => c is Button or CheckBox or Slider || (c is Border b && b.CornerRadius.TopLeft >= 12 && b.Width is > 5 and < 30 && b.ToolTip != null)).Where(c => c.FindAncestorOfType<Avalonia.Controls.Primitives.Track>() == null && (c.Bounds.Width < 27.5 || c.Bounds.Height < 27.5)).Select(c => $"{c.GetType().Name} {c.ToolTip} {c.Bounds.Width:0}x{c.Bounds.Height:0}").Distinct().ToList(); Check(where + ": everything to click is at least 28 x 28", tiny.Count == 0, string.Join(", ", tiny.Take(8)));
            var cut = seen.OfType<Avalonia.Controls.TextBlock>().Where(t => t.TextTrimming == TextTrimming.None && t.TextWrapping == TextWrapping.NoWrap && !string.IsNullOrEmpty(t.Text) && t.DesiredSize.Width - t.Margin.Left - t.Margin.Right > t.Bounds.Width + 1).Select(t => t.Text).Distinct().ToList(); Check(where + ": no text is cut off", cut.Count == 0, string.Join(", ", cut.Take(8)));
        }
        Looks("draw", w); K(Key.C); Looks("canvas", w); w.SetDoc(CollageOps.NewDoc(2000, 2000, 5)); w.SelectTool(w.TCollage); CollageOps.Change(w.Doc, "photo", () => w.Doc.Collage.Cells[0].Src = Pix.Load(ph)); w.TCollage.Sel = 0; w.BuildOptions(); Pump(0.2); Looks("collage", w); w.SelectTool(w.TText); Pump(0.2); Looks("text", w);
        w.ShowFilePage(); Pump(0.3); Looks("file page", w); K(Key.Left, Cmd); Pump(0.2); Check("⌘← leaves the file page", !w.FilePageOpen); w.ShowNewDialog(); Pump(0.2); Looks("new picture", w); K(Key.Escape);
        foreach (var t in Theme.All) { var c = MacColors.Readable(t); double Min(string f, params string[] on) => on.Min(b => MacColors.Contrast(c[f], c[b])); Check($"theme {t.Id}: texts can be read", Min("Sub", "Panel", "Card", "Btn", "Tint", "Hover", "Sub2") >= 4.5 && Min("Ink", "Panel", "Card", "Btn", "Tint") >= 4.5 && Min("AccentInk", "Tint") >= 4.5 && Min("OnAccent", "AccentBtn") >= 4.5 && Min("OnAccent", "Accent", "Accent2") >= 3, $"{Min("Sub", "Panel", "Card", "Btn", "Tint"):0.0} {Min("OnAccent", "AccentBtn"):0.0} {Min("OnAccent", "Accent", "Accent2"):0.0}"); }
        Check("the interface font is Inter with real weights, pictures keep their own", new Typeface(FontFamily.Default).GlyphTypeface?.FamilyName == "Inter" && TextRender.Face(new TextInfo("x", TextRender.Fonts[0], 20, SKColors.Black, false, false, 0)).FamilyName != "Inter", new Typeface(FontFamily.Default).GlyphTypeface?.FamilyName);

        foreach (var t in Theme.All) { w.TestLayerTheme(t.Id); Check($"theme {t.Id}: the zoom text follows", MacColors.Contrast((w.ZoomRow.Children.OfType<TextBlock>().First().Foreground as SolidColorBrush).Color.ToString().Replace("#ff", "#"), t.C["Sub2"]) > 4.5); } w.TestLayerTheme("night"); w.BuildOptions();

        // the small screen of a 13-inch MacBook, and the smallest window
        w.SetDoc(SampleDocs.All.First(s => s.name == "objects").make()); w.SelectBrush(BrushKind.Brush); foreach (var (ww, wh) in new[] { (1440, 762), (1280, 800), (1100, 620) }) { w.Width = ww; w.Height = wh; Pump(0.3); v.Fit(); Shot($"24-window-{ww}", w); var bar = w.SelBar; var list = w.LayersCard; Check($"window {ww}: tool bar and layer list don't overlap", bar.TranslatePoint(new Point(bar.Bounds.Width, 0), w).Value.X <= list.TranslatePoint(default, w).Value.X); }
        w.Width = 1440; w.Height = 900; Pump(0.2);

        // questions: Cancel left, action right, "Don't Save" alone; Return and Esc
        List<string> Row() => w.ModalHost.GetVisualDescendants().OfType<Button>().OrderBy(b => b.TranslatePoint(default, w).Value.X).Select(b => string.Concat(b.GetVisualDescendants().OfType<Avalonia.Controls.TextBlock>().Select(t => t.Text))).ToList();
        var d0 = w.Doc; DocOps.AddLayer(w.Doc); w.Close(); Pump(0.3); Check("unsaved: Don't Save | Cancel | Save", string.Join("|", Row()) == string.Join("|", Loc.T("main.dont_save"), Loc.T("common.cancel"), Loc.T("main.save")), string.Join("|", Row()));
        w.SaveDialogHook = (a, b, c) => null; K(Key.Enter); Pump(0.3); Check("Return means Save; giving up the save dialog keeps the window and the work", w.IsVisible && w.Doc == d0 && w.Doc.Dirty && !w.TestClosing);
        w.SaveDialogHook = (a, b, c) => Path.Combine(dir, "no such folder", "x.painter"); w.Close(); Pump(0.2); K(Key.Enter); Pump(0.4); Check("a save that fails keeps the window and the work", w.IsVisible && w.Doc.Dirty && !w.TestClosing); w.SaveDialogHook = null; K(Key.Escape);
        var rq = w.TestRisky(); Pump(0.2); Shot("25-replace", w); K(Key.Enter); Check("Return doesn't replace a file for good", !rq.IsCompleted); K(Key.Escape); Check("Esc cancels it", rq.IsCompleted && rq.Result == 2);

        // the menu bar: one language, keys, each key once
        var menus = NativeMenu.GetMenu(w); var appMenu = NativeMenu.GetMenu(Application.Current); if (!appMenu.Items.OfType<NativeMenuItem>().Any(i => i.Header is "Services" || i.Header == Loc.T("mac.menu.services"))) foreach (var h in new[] { "Services", "Hide Painter", "Hide Others", "Show All", "Quit" }) appMenu.Add(new NativeMenuItem(h));
        MacMenu.Translate(Application.Current); var texts = MacMenu.All(appMenu).Concat(MacMenu.All(menus)).Select(i => i.Header).ToList(); Console.WriteLine("----  menus: " + string.Join(" | ", texts));
        Check("menu bar: complete and in one language", texts.Count >= 40 && new[] { "about", "settings", "updates", "services", "hide", "hide_others", "show_all", "quit", "file", "edit", "view", "window", "close", "paste", "select_all", "minimize" }.All(k => texts.Contains(Loc.T("mac.menu." + k))) && !texts.Any(t => string.IsNullOrEmpty(t) || t.Contains("mac.") || t.Contains("file.")), texts.Count);
        var same = MacMenu.All(appMenu).Concat(MacMenu.All(menus)).Where(i => i.Gesture != null).GroupBy(i => i.Gesture.ToString()).Where(g => g.Count() > 1).ToList(); Check("menu bar: no key twice", same.Count == 0, string.Join(", ", same.Select(g => g.Key)));
        double press = 1; MacMenu.EventTime = () => press; // here the test plays macOS: one number for each press
        void MenuKey(Key k, RawInputModifiers m, bool menuFirst) { press++; var g = MacMenu.All(menus).First(i => i.Gesture?.Key == k && i.Gesture.KeyModifiers == (KeyModifiers)(int)m); void M() => ((Avalonia.Controls.INativeMenuItemExporterEventsImplBridge)g).RaiseClicked(); if (menuFirst) { M(); w.KeyPress(k, m, PhysicalKey.None, null); } else { w.KeyPress(k, m, PhysicalKey.None, null); M(); } Pump(0.25); }
        w.SetDoc(Doc.Blank(300, 200, SKColors.White)); foreach (var first in new[] { true, false }) { DocOps.AddLayer(w.Doc); DocOps.AddLayer(w.Doc); int had = w.Doc.Layers.Count; Pump(0.2); MenuKey(Key.Z, Cmd, first); Check($"⌘Z that reaches menu and window ({(first ? "menu" : "window")} first) undoes once", w.Doc.Layers.Count == had - 1, $"{had} -> {w.Doc.Layers.Count}"); }
        { DocOps.AddLayer(w.Doc); DocOps.AddLayer(w.Doc); int had = w.Doc.Layers.Count; Pump(0.2); Action slow = () => Thread.Sleep(400); w.Doc.StructureChanged += slow; MenuKey(Key.Z, Cmd, true); w.Doc.StructureChanged -= slow; Check("⌘Z undoes once, also when the picture is slow", w.Doc.Layers.Count == had - 1, $"{had} -> {w.Doc.Layers.Count}"); press++; w.KeyPress(Key.Z, Cmd, PhysicalKey.None, null); Pump(0.2); Check("the next ⌘Z counts again", w.Doc.Layers.Count == had - 2, w.Doc.Layers.Count); }
        w.ShowNewDialog(); Pump(0.2); var field = w.ModalHost.GetVisualDescendants().OfType<TextBox>().First(); field.Focus(); field.Text = "7"; Pump(0.1); field.SelectAll(); field.Copy(); Pump(0.2); field.CaretIndex = 1; field.ClearSelection(); Pump(0.2); MenuKey(Key.V, Cmd, true); Pump(0.2); Check("⌘V in a field pastes once (menu first)", field.Text == "77", field.Text); MenuKey(Key.V, Cmd, false); Pump(0.2); Check("⌘V in a field pastes once (field first)", field.Text == "777", field.Text); K(Key.Escape);

        MacMenu.EventTime = MacNative.EventTime;

        // --- unsaved work is written for the next start
        w.SetDoc(Doc.Blank(300, 200, SKColors.White)); DocOps.AddLayer(w.Doc); w.TestQuitForUpdate(); Pump(0.5); var rec = Path.Combine(Settings.RecoveryDir, "recovery.painter"); Check("closing for an update keeps unsaved work", !w.IsVisible && File.Exists(rec) && FileIO.LoadProject(rec).Layers.Count == 2);
    }

    // ---------- AI ----------

    static void GetModels(string dir)
    {
        ModelStore.DownloadAsync(ModelStore.Sam.Concat(ModelStore.Background).ToArray(), null, CancellationToken.None).GetAwaiter().GetResult();
        Check("models downloaded and checked", AI.HasSam && AI.HasBg);
    }

    static void Ai(string dir)
    {
        Console.WriteLine($"models present: magic select {AI.HasSam}, background {AI.HasBg}"); if (!AI.HasSam || !AI.HasBg) { Check("models present", false); return; }
        var w = Start(dir); using (var b = Pix.New(900, 600, SKColors.LightSkyBlue)) { using var c = new SKCanvas(b); using var p = new SKPaint { IsAntialias = true, Color = SKColors.Firebrick }; c.DrawOval(450, 300, 170, 200, p); Pix.Save(b, Path.Combine(dir, "nesne.png")); }
        var pic = Environment.GetEnvironmentVariable("PAINTER_AI_PICTURE") is string x && File.Exists(x) ? x : Path.Combine(dir, "nesne.png"); var o = w.OpenPath(pic); Pump(5, () => o.IsCompleted); w.View.Fit();
        w.SelectTool(w.TMagic); var sw = System.Diagnostics.Stopwatch.StartNew(); var at = (Environment.GetEnvironmentVariable("PAINTER_AI_POINT") ?? "").Split(','); var pt = at.Length == 2 ? new SKPoint(int.Parse(at[0]), int.Parse(at[1])) : new SKPoint(w.Doc.W * 0.5f, w.Doc.H * 0.45f); var t = w.TMagic.ClickAsync(pt, false, false); Pump(120, () => t.IsCompleted);
        Check("magic select finds the object under the click", w.Doc.Sel != null && w.Doc.Sel.Contains(pt.X, pt.Y), $"{sw.ElapsedMilliseconds} ms on {AI.DeviceId}, {w.Doc.Sel?.Bounds}, {AI.LastError}"); Shot("ai-1-select", w);
        DocOps.Deselect(w.Doc); w.SelectTool(w.TMove); sw.Restart(); w.RemoveBackground(); Pump(180, () => sw.ElapsedMilliseconds > 500 && !w.BusyShown);
        var bmp = w.Doc.Active.Bmp; Check("background removed, object kept", bmp.GetPixel(3, 3).Alpha < 40 && bmp.GetPixel((int)pt.X, (int)pt.Y).Alpha > 200, $"{sw.ElapsedMilliseconds} ms on {AI.DeviceId}, corner {bmp.GetPixel(3, 3).Alpha}"); Shot("ai-2-background", w);
        Check("only one model family in memory", AI.LoadedNames == "background", AI.LoadedNames); AI.IdleUnload = TimeSpan.FromSeconds(1); w.SelectTool(w.TMagic); t = w.TMagic.ClickAsync(pt, false, false); Pump(120, () => t.IsCompleted); Check("switching back releases the other one", AI.LoadedNames == "magic", AI.LoadedNames);
        Pump(4, () => !AI.Loaded); Check("models leave memory when idle", !AI.Loaded);
    }
}
#endif
