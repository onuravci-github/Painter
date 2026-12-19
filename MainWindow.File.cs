using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using SkiaSharp;

namespace Painter;

public partial class MainWindow
{
    // "*.resim" is the legacy (Ressam) project extension, still accepted so old projects can be opened
    static string OpenFilter => Loc.T("file.filter_images") + "|*.painter;*.resim;*.png;*.jpg;*.jpeg;*.jfif;*.bmp;*.gif;*.webp;*.tif;*.tiff;*.heic;*.ico|" + Loc.T("file.filter_project") + " (*.painter)|*.painter;*.resim|" + Loc.T("file.filter_all") + "|*.*";
    static string ImageFilter => Loc.T("file.filter_images") + "|*.png;*.jpg;*.jpeg;*.jfif;*.bmp;*.gif;*.webp;*.tif;*.tiff;*.heic;*.ico;*.painter;*.resim|" + Loc.T("file.filter_all") + "|*.*";

    // ===================== open =====================

    public async void OpenDialog()
    {
        var dlg = new OpenFileDialog { Filter = OpenFilter, Multiselect = false };
        if (dlg.ShowDialog(this) != true) return;
        await OpenPath(dlg.FileName);
    }

    public async Task<bool> OpenPath(string path)
    {
        if (!await ConfirmDiscard()) return false;
        try
        {
            Mouse.OverrideCursor = Cursors.Wait;
            var d = FileIO.Open(path);
            SetDoc(d);
            Settings.AddRecent(path);
            HideFilePage();
            return true;
        }
        catch (Exception ex) { Toast(Loc.F("file.open_failed", ex.Message), seconds: 4); return false; }
        finally { Mouse.OverrideCursor = null; }
    }

    /// <summary>Asks if there are unsaved changes. false = cancelled.</summary>
    async Task<bool> ConfirmDiscard()
    {
        if (Doc == null || !Doc.Dirty || TestMode) return true;
        int r = await Ask(Loc.T("file.discard_title"), Loc.T("file.discard_msg"), Loc.T("file.save"), Loc.T("file.dont_save"), Loc.T("common.cancel"));
        if (r == 2) return false;
        if (r == 0) return await Save();
        return true;
    }

    public async void NewDoc(int w, int h, SKColor? bg)
    {
        if (!await ConfirmDiscard()) return;
        Settings.NewW = w; Settings.NewH = h; Settings.Save();
        SetDoc(Doc.Blank(w, h, bg));
        HideFilePage();
    }

    // ===================== save =====================

    /// <summary>Before saving, drop the floating (moved) piece into place (otherwise it stays a separate layer in the file).</summary>
    void PlaceFloat() { if (FloatOps.Commit(Doc)) View.InvalidateAll(); }

    public async Task<bool> Save()
    {
        PlaceFloat();
        if (Doc.FilePath == null) return await SaveProject();
        if (FileIO.IsProject(Doc.FilePath)) return SaveProjectTo(Doc.FilePath);
        // image file (png/jpg…)
        if (Doc.Layers.Count > 1)
        {
            int r = await Ask(Loc.T("file.keep_layers_title"),
                Loc.F("file.keep_layers_msg", System.IO.Path.GetFileName(Doc.FilePath)),
                Loc.T("file.save_layered"), Loc.T("file.save_flattened"), Loc.T("common.cancel"));
            if (r == 2) return false;
            if (r == 0) return await SaveAs(FileIO.ProjectExt);
        }
        return ExportTo(Doc.FilePath, true);
    }

    public async Task<bool> SaveAs(string preferExt = null)
    {
        PlaceFloat();
        await Task.Yield();
        string baseName = ProjectName;
        var dlg = new SaveFileDialog
        {
            Filter = Loc.T("file.filter_project_layers") + " (*.painter)|*.painter|PNG (*.png)|*.png|JPEG (*.jpg)|*.jpg|WebP (*.webp)|*.webp",
            FileName = baseName, AddExtension = true
        };
        if (preferExt == null && Doc.FilePath != null && !FileIO.IsProject(Doc.FilePath))
        {
            var ext = System.IO.Path.GetExtension(Doc.FilePath).ToLowerInvariant();
            dlg.FilterIndex = ext == ".png" ? 2 : ext is ".jpg" or ".jpeg" ? 3 : ext == ".webp" ? 4 : 1;
            if (Doc.Layers.Count > 1) dlg.FilterIndex = 1;
        }
        if (Doc.FilePath != null) dlg.InitialDirectory = System.IO.Path.GetDirectoryName(Doc.FilePath);
        if (dlg.ShowDialog(this) != true) return false;
        var path = dlg.FileName;
        if (FileIO.IsProject(path)) return SaveProjectTo(path);
        return ExportTo(path, true);
    }

    internal bool SaveProjectTo(string path)
    {
        PlaceFloat();
        try
        {
            Mouse.OverrideCursor = Cursors.Wait;
            var snap = FileIO.Snap(Doc, false);
            FileIO.SaveProject(snap, path);
            snap.Dispose();
            Doc.FilePath = path;
            Doc.SavedId = Doc.Undo.CurrentId;
            Settings.AddRecent(path);
            UpdateTitle();
            NotifySaved(path, true);
            return true;
        }
        catch (Exception ex) { Toast(Loc.F("file.save_failed", ex.Message), seconds: 5); return false; }
        finally { Mouse.OverrideCursor = null; }
    }

    bool ExportTo(string path, bool becomesDocPath)
    {
        try
        {
            Mouse.OverrideCursor = Cursors.Wait;
            FileIO.Export(Doc, path);
            if (becomesDocPath)
            {
                Doc.FilePath = path;
                Doc.SavedId = Doc.Undo.CurrentId;
                Settings.AddRecent(path);
                UpdateTitle();
            }
            NotifySaved(path, false);
            return true;
        }
        catch (Exception ex) { Toast(Loc.F("file.save_failed", ex.Message), seconds: 5); return false; }
        finally { Mouse.OverrideCursor = null; }
    }

    public void ExportDialog()
    {
        string baseName = Doc.FilePath != null ? System.IO.Path.GetFileNameWithoutExtension(Doc.FilePath) : Loc.T("file.default_export_name");
        var dlg = new SaveFileDialog { Filter = Loc.T("file.png_keeps") + " (*.png)|*.png|JPEG (*.jpg)|*.jpg|WebP (*.webp)|*.webp|BMP (*.bmp)|*.bmp", FileName = baseName, AddExtension = true };
        if (Doc.FilePath != null) dlg.InitialDirectory = System.IO.Path.GetDirectoryName(Doc.FilePath);
        if (dlg.ShowDialog(this) != true) return;
        ExportTo(dlg.FileName, false);
    }

    void ExportLayer(Layer L)
    {
        var dlg = new SaveFileDialog { Filter = "PNG (*.png)|*.png", FileName = L.Name, AddExtension = true };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            var cb = L.ContentBounds();
            if (cb.IsEmpty) { Toast(Loc.T("file.layer_empty")); return; }
            using var b = Pix.Extract(L.Bmp, cb);
            Pix.Save(b, dlg.FileName);
            NotifySaved(dlg.FileName, false, PaintNotice.ThumbOf(b), b.Width, b.Height);
        }
        catch (Exception ex) { Toast(Loc.F("file.save_failed", ex.Message), seconds: 5); }
    }

    // ===================== add as layer / drag-and-drop / clipboard =====================

    void AddImageDialog()
    {
        var dlg = new OpenFileDialog { Filter = ImageFilter, Multiselect = true };
        if (dlg.ShowDialog(this) != true) return;
        AddFilesAsLayers(dlg.FileNames, null);
    }

    void AddFilesAsLayers(IEnumerable<string> files, SKPoint? at)
    {
        int n = 0;
        var list = files.ToList();
        Doc.Undo.BeginGroup(list.Count > 1 ? Loc.T("file.undo_add_images") : Loc.T("file.undo_add_image"));
        try
        {
            foreach (var f in list)
            {
                SKBitmap b = null;
                try { b = FileIO.IsProject(f) ? Render.Flatten(FileIO.LoadProject(f)) : Pix.Load(f); } catch { }
                if (b == null) continue;
                var c = at ?? new SKPoint(Doc.W / 2f, Doc.H / 2f);
                if (list.Count > 1) c = new SKPoint(c.X + n * Doc.W * 0.04f, c.Y + n * Doc.H * 0.04f);
                DocOps.AddImage(Doc, b, System.IO.Path.GetFileNameWithoutExtension(f), c);
                n++;
            }
        }
        finally { Doc.Undo.EndGroup(); }
        if (n == 0) Toast(Loc.T("file.cant_open"));
        else { SelectTool(TMove); Toast(n == 1 ? Loc.T("file.image_added") : Loc.F("file.images_added", n)); }
    }

    async void OnDrop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        var files = ((string[])e.Data.GetData(DataFormats.FileDrop)).Where(f => FileIO.IsImage(f) || FileIO.IsProject(f)).ToList();
        if (files.Count == 0) { Toast(Loc.T("file.unsupported")); return; }
        HideFilePage();
        if (DropToCollage(files, e.GetPosition(View))) return;
        // on an empty document the first file opens as the document, the rest become layers
        if (Doc.Pristine || (files.Count == 1 && FileIO.IsProject(files[0])))
        {
            if (!await OpenPath(files[0])) return;
            files.RemoveAt(0);
            if (files.Count == 0) return;
        }
        var p = e.GetPosition(View);
        var at = View.DipToDoc(p);
        if (at.X < 0 || at.Y < 0 || at.X > Doc.W || at.Y > Doc.H) at = new SKPoint(Doc.W / 2f, Doc.H / 2f);
        AddFilesAsLayers(files, at);
    }

    void CopySel()
    {
        var b = DocOps.CopySelection(Doc, out _);
        if (b == null) { Toast(Loc.T("file.nothing_to_copy")); return; }
        FileIO.CopyToClipboard(b);
        b.Dispose();
        Toast(Doc.Sel != null ? Loc.T("file.copied_selection") : Loc.T("file.copied_layer"));
    }

    void CutSel()
    {
        if (Doc.Sel == null) { Toast(Loc.T("file.cut_select_first")); return; }
        var b = DocOps.CopySelection(Doc, out _);
        if (b == null) { Toast(Loc.T("file.selection_empty")); return; }
        FileIO.CopyToClipboard(b);
        b.Dispose();
        DocOps.DeleteSelection(Doc, Loc.T("file.undo_cut"));
        DocOps.Deselect(Doc);
    }

    void Paste()
    {
        var items = FileIO.FromClipboard();
        if (items.Count == 0) { Toast(Loc.T("file.clipboard_empty")); return; }
        if (Doc.Pristine && items.Count == 1)
        {
            var (b0, _) = items[0];
            var d = new Doc(b0.Width, b0.Height);
            var L = new Layer { Name = Loc.T("doc.background"), Bmp = b0, IsBackground = true };
            d.Layers.Add(L); d.Active = L;
            SetDoc(d);
            return;
        }
        Doc.Undo.BeginGroup(Loc.T("file.undo_paste"));
        try
        {
            var c = View.DipToDoc(new Point(View.ActualWidth / 2, View.ActualHeight / 2));
            if (c.X < 0 || c.Y < 0 || c.X > Doc.W || c.Y > Doc.H) c = new SKPoint(Doc.W / 2f, Doc.H / 2f);
            foreach (var (b, name) in items) DocOps.AddImage(Doc, b, name, c);
        }
        finally { Doc.Undo.EndGroup(); }
        SelectTool(TMove);
    }

    // ===================== File page =====================

    public void ShowFilePage()
    {
        if (View.V3.Visible) Toggle3D();
        BuildFilePage();
        FilePage.Visibility = Visibility.Visible;
    }

    public void HideFilePage()
    {
        FilePage.Visibility = Visibility.Collapsed;
        FilePage.Children.Clear();
        View.Focus();
    }

    // ===================== project =====================

    /// <summary>Documents\Painter Projects (folder name is localized). If the old version's "Ressam Projeleri" folder exists, it keeps being used.</summary>
    public static string ProjectsDir
    {
        get
        {
            var docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            var old = System.IO.Path.Combine(docs, "Ressam Projeleri"); // legacy (Ressam) projects folder name — do not translate
            return Directory.Exists(old) ? old : System.IO.Path.Combine(docs, Loc.T("file.projects_folder"));
        }
    }
    static string ProjectsDirName => System.IO.Path.GetFileName(ProjectsDir);
    string pendingName;

    /// <summary>The project's name: the file name if saved, otherwise what the user typed, or "Untitled".</summary>
    public string ProjectName => Doc.FilePath != null ? System.IO.Path.GetFileNameWithoutExtension(Doc.FilePath) : (pendingName ?? Loc.T("file.untitled"));

    static string SafeName(string n)
    {
        foreach (var c in System.IO.Path.GetInvalidFileNameChars()) n = n.Replace(c, '-');
        n = n.Trim().TrimEnd('.');
        return n.Length == 0 ? Loc.T("file.untitled") : n;
    }

    /// <summary>Saves the project as .painter; if it was never saved, saves it under its name in the projects folder without asking.</summary>
    public async Task<bool> SaveProject()
    {
        if (Doc.FilePath != null && FileIO.IsProject(Doc.FilePath)) { bool ok = SaveProjectTo(Doc.FilePath); if (FilePage.Visibility == Visibility.Visible) BuildFilePage(); return ok; }
        await Task.Yield();
        Directory.CreateDirectory(ProjectsDir);
        var name = SafeName(Doc.FilePath != null ? System.IO.Path.GetFileNameWithoutExtension(Doc.FilePath) : (pendingName ?? Loc.T("file.untitled")));
        var path = System.IO.Path.Combine(ProjectsDir, name + FileIO.ProjectExt);
        for (int i = 2; File.Exists(path); i++) path = System.IO.Path.Combine(ProjectsDir, $"{name} ({i}){FileIO.ProjectExt}");
        bool r = SaveProjectTo(path);
        if (FilePage.Visibility == Visibility.Visible) BuildFilePage();
        return r;
    }

    /// <summary>Changes the project name; if it is a saved project file (.painter / .resim), the file is renamed too.</summary>
    void RenameProject(string newName)
    {
        newName = SafeName(newName);
        if (newName == ProjectName) return;
        if (Doc.FilePath != null && FileIO.IsProject(Doc.FilePath) && File.Exists(Doc.FilePath))
        {
            var np = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(Doc.FilePath), newName + System.IO.Path.GetExtension(Doc.FilePath));
            if (File.Exists(np)) { Toast(Loc.T("file.name_exists")); return; }
            try
            {
                File.Move(Doc.FilePath, np);
                int i = Settings.Recent.FindIndex(p => p.Equals(Doc.FilePath, StringComparison.OrdinalIgnoreCase));
                if (i >= 0) Settings.Recent[i] = np;
                Doc.FilePath = np; Settings.Save();
            }
            catch (Exception ex) { Toast(Loc.F("file.rename_failed", ex.Message), seconds: 4); return; }
        }
        else if (Doc.FilePath != null) { pendingName = newName; Doc.FilePath = null; }
        else pendingName = newName;
        UpdateTitle();
        Toast(Loc.F("file.project_name", newName));
    }

    /// <summary>One-click export: without asking, under the project name, next to the project (or into the projects folder if unsaved).</summary>
    public void QuickExport(string ext)
    {
        string dir = Doc.FilePath != null ? System.IO.Path.GetDirectoryName(Doc.FilePath) : ProjectsDir;
        Directory.CreateDirectory(dir);
        var path = System.IO.Path.Combine(dir, SafeName(ProjectName) + ext);
        // don't overwrite the opened photo itself
        if (Doc.FilePath != null && path.Equals(Doc.FilePath, StringComparison.OrdinalIgnoreCase))
            path = System.IO.Path.Combine(dir, Loc.F("file.edited_name", SafeName(ProjectName)) + ext);
        try
        {
            Mouse.OverrideCursor = Cursors.Wait;
            FileIO.Export(Doc, path);
            NotifySaved(path, false);
        }
        catch (Exception ex) { Toast(Loc.F("file.save_failed", ex.Message), seconds: 5); }
        finally { Mouse.OverrideCursor = null; }
    }

    Action<string> previewHover;

    FrameworkElement ProjectCard()
    {
        var card = new Border { Background = U.Card, BorderBrush = U.Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(14), Padding = new Thickness(16), Margin = new Thickness(0, 0, 0, 30) };
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        // large preview: in the canvas's aspect ratio, exactly the image that will be saved (checkered if transparent)
        const double PW = 440, PH = 300;
        double r = Doc.W / (double)Doc.H;
        double iw = r >= PW / PH ? PW : PH * r, ih = r >= PW / PH ? PW / r : PH;
        BitmapSource Pv(SKColor? bg)
        {
            float sc = (float)Math.Min(1.0, Math.Max(iw, ih) * 2 / Math.Max(Doc.W, Doc.H));
            using var b = Render.Flatten(Doc, bg, null, sc);
            return Pix.ToBitmapSource(b);
        }
        BitmapSource png = null, jpg = null;
        try { png = Pv(null); } catch { }
        var img = new Image { Stretch = Stretch.Fill, Source = png };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
        var frame = new Border { Width = iw, Height = ih, Background = Doc.Transparent ? Checker() : Brushes.White, Child = img, ClipToBounds = true,
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 14, ShadowDepth = 2, Opacity = 0.22 } };
        var info = new TextBlock { Foreground = U.Sub, FontSize = 12.5, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 10, 0, 0) };
        void Info(string kind) => info.Text = $"{Doc.W} × {Doc.H} px  ·  {kind}";
        Info(Doc.Transparent ? Loc.T("file.bg_transparent") : Loc.T("file.bg_paper"));
        var left = new StackPanel { VerticalAlignment = VerticalAlignment.Top };
        left.Children.Add(new Border { Width = PW, Height = PH, Child = frame });
        left.Children.Add(info);
        g.Children.Add(left);
        previewHover = (ext) =>
        {
            if (ext == ".jpg") { jpg ??= Pv(SKColors.White); img.Source = jpg; frame.Background = Brushes.White; Info(Loc.T("file.jpg_hint")); }
            else if (ext == ".png") { img.Source = png; frame.Background = Doc.Transparent ? Checker() : Brushes.White; Info(Doc.Transparent ? Loc.T("file.png_keeps") : "PNG"); }
            else { img.Source = png; frame.Background = Doc.Transparent ? Checker() : Brushes.White; Info(Doc.Transparent ? Loc.T("file.bg_transparent") : Loc.T("file.bg_paper")); }
        };
        var right = new StackPanel { Margin = new Thickness(28, 6, 0, 0) };
        Grid.SetColumn(right, 1);
        right.Children.Add(new TextBlock { Text = Loc.T("file.this_project"), Foreground = U.Sub, FontSize = 12.5, Margin = new Thickness(0, 0, 0, 6) });
        var nameBox = new TextBox { Text = ProjectName, FontSize = 20, MaxWidth = 460, HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 320, ToolTip = Loc.T("file.rename_tip") };
        nameBox.KeyDown += (s, e) => { if (e.Key == Key.Enter) { RenameProject(nameBox.Text); nameBox.Text = ProjectName; e.Handled = true; } };
        nameBox.LostKeyboardFocus += (s, e) => { if (nameBox.Text.Trim() != ProjectName) { RenameProject(nameBox.Text); nameBox.Text = ProjectName; } };
        right.Children.Add(nameBox);
        string where = Doc.FilePath != null ? Doc.FilePath : Loc.F("file.not_saved_yet", ProjectsDirName);
        right.Children.Add(new TextBlock { Text = where + (Doc.FilePath != null && Doc.Dirty ? "  ·  " + Loc.T("file.unsaved_changes") : ""), Foreground = U.Sub, FontSize = 12, Margin = new Thickness(0, 8, 0, 12), TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 560 });
        var row = new WrapPanel();
        var save = U.Btn(Loc.T("file.save_project"), "save", () => { _ = SaveProject(); }, true, Loc.T("file.save_project_tip"));
        save.Padding = new Thickness(14, 8, 16, 8);
        row.Children.Add(save);
        foreach (var (txt, ext, tip) in new[] { (Loc.T("file.save_png"), ".png", Loc.T("file.save_png_tip")), (Loc.T("file.save_jpg"), ".jpg", Loc.T("file.save_jpg_tip")) })
        {
            var b = U.Btn(txt, "export", () => QuickExport(ext), false, tip);
            b.Padding = new Thickness(14, 8, 16, 8); b.Margin = new Thickness(10, 0, 0, 0);
            b.MouseEnter += (s2, e2) => previewHover?.Invoke(ext);
            b.MouseLeave += (s2, e2) => previewHover?.Invoke(null);
            row.Children.Add(b);
        }
        right.Children.Add(row);
        g.Children.Add(right);
        card.Child = g;
        return card;
    }

    void BuildFilePage()
    {
        FilePage.Children.Clear();
        // same dark strip on top with the Menu button in the same place: pressing it again returns to the image
        var outer = new Grid();
        outer.RowDefinitions.Add(new RowDefinition { Height = new GridLength(58) });
        outer.RowDefinitions.Add(new RowDefinition());
        var topStrip = new Border { Background = Theme.Current.B("Top") };
        var menuBack = new System.Windows.Controls.Primitives.ToggleButton { Style = U.S("CatBtn"), Width = 74, IsChecked = true, Content = IconLabel("menu", Loc.T("file.menu")), ToolTip = Loc.T("file.back_tip"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(6, 0, 0, 0) };
        menuBack.Click += (s, e) => HideFilePage();
        topStrip.Child = menuBack;
        outer.Children.Add(topStrip);
        var root = new Grid();
        Grid.SetRow(root, 1);
        outer.Children.Add(root);
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(250) });
        root.ColumnDefinitions.Add(new ColumnDefinition());

        // left menu
        var left = new Border { Background = U.BtnBg, BorderBrush = U.Line, BorderThickness = new Thickness(0, 0, 1, 0) };
        var nav = new StackPanel { Margin = new Thickness(14, 16, 14, 16) };
        var back = new Button { Style = U.S("IconBtn"), Content = U.IconText("back", Loc.T("file.back"), 18), HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(8, 6, 12, 6) };
        back.Click += (s, e) => HideFilePage();
        nav.Children.Add(back);
        // app logo + name
        var brand = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 18, 0, 14) };
        var logo = new System.Windows.Controls.Image { Source = new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/docs/painter-icon.png")), Width = 44, Height = 44, VerticalAlignment = VerticalAlignment.Center };
        RenderOptions.SetBitmapScalingMode(logo, BitmapScalingMode.HighQuality);
        brand.Children.Add(logo);
        brand.Children.Add(new TextBlock { Text = "Painter", Foreground = U.Ink, FontSize = 26, FontWeight = FontWeights.SemiBold, Margin = new Thickness(10, 0, 0, 2), VerticalAlignment = VerticalAlignment.Center });
        nav.Children.Add(brand);
        Button Nav(string icon, string text, string key, Action a)
        {
            var g = new DockPanel { Width = 196 };
            var k = new TextBlock { Text = key, Foreground = U.Sub, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(k, Dock.Right);
            g.Children.Add(k);
            g.Children.Add(U.IconText(icon, text, 19));
            var b = new Button { Style = U.S("IconBtn"), Content = g, HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(10, 9, 10, 9), Margin = new Thickness(0, 0, 0, 2), FontSize = 14 };
            b.Click += (s, e) => a();
            nav.Children.Add(b);
            return b;
        }
        Nav("folder", Loc.T("file.open"), "Ctrl+O", OpenDialog);
        Nav("save", Loc.T("file.save_project"), "Ctrl+S", () => { _ = SaveProject(); });
        Nav("file", Loc.T("file.save_as"), "Ctrl+Shift+S", () => { HideFilePage(); _ = SaveAs(); });
        Nav("export", Loc.T("file.save_png"), "Ctrl+E", () => QuickExport(".png"));
        Nav("export", Loc.T("file.save_jpg"), "", () => QuickExport(".jpg"));
        Nav("export", Loc.T("file.other_format"), "Ctrl+Shift+E", () => { HideFilePage(); ExportDialog(); });
        Nav("folder", Loc.T("file.projects_folder_nav"), "", () => { Directory.CreateDirectory(ProjectsDir); System.Diagnostics.Process.Start("explorer.exe", ProjectsDir); });
        Nav("paste", Loc.T("file.new_from_clipboard"), "", () => { HideFilePage(); PasteAsNew(); });
        left.Child = nav;
        root.Children.Add(left);

        // right-hand content
        var content = new StackPanel { Margin = new Thickness(44, 38, 44, 40), MaxWidth = 1000, HorizontalAlignment = HorizontalAlignment.Left };
        content.Children.Add(ProjectCard());
        content.Children.Add(new TextBlock { Text = Loc.T("file.new_image"), Foreground = U.Ink, FontSize = 20, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 14) });
        var presets = new WrapPanel();
        var screen = (w: (int)SystemParameters.PrimaryScreenWidth, h: (int)SystemParameters.PrimaryScreenHeight);
        double dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
        screen = ((int)Math.Round(screen.w * dpi), (int)Math.Round(screen.h * dpi));
        var wBox = new TextBox { Text = Settings.NewW.ToString(), Width = 90 };
        var hBox = new TextBox { Text = Settings.NewH.ToString(), Width = 90 };
        int bgSel = Settings.NewBg == "transparent" ? 1 : Settings.NewBg == "black" ? 2 : 0;
        SKColor? Bg() => bgSel == 1 ? null : bgSel == 2 ? SKColors.Black : SKColors.White;
        foreach (var (name, w, h) in new[] { (Loc.T("file.preset_screen"), screen.w, screen.h), (Loc.T("file.preset_landscape"), 1920, 1080), (Loc.T("file.preset_square"), 1080, 1080), (Loc.T("file.preset_portrait"), 1080, 1350), (Loc.T("file.preset_story"), 1080, 1920), ("A4", 2480, 3508) })
        {
            var card = PresetCard(name, w, h);
            card.Click += (s, e) => NewDoc(w, h, Bg());
            presets.Children.Add(card);
        }
        content.Children.Add(presets);
        var custom = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        custom.Children.Add(Labeled(Loc.T("file.width"), wBox));
        custom.Children.Add(new TextBlock { Text = "×", Margin = new Thickness(8, 0, 8, 6), VerticalAlignment = VerticalAlignment.Bottom, Foreground = U.Sub });
        custom.Children.Add(Labeled(Loc.T("file.height"), hBox));
        var bgChips = U.Chips(new[] { Loc.T("file.bg_white"), Loc.T("file.bg_clear"), Loc.T("file.bg_black") }, bgSel, i => { bgSel = i; Settings.NewBg = i == 1 ? "transparent" : i == 2 ? "black" : "white"; });
        bgChips.Margin = new Thickness(18, 0, 0, 0); bgChips.VerticalAlignment = VerticalAlignment.Bottom;
        custom.Children.Add(Labeled(Loc.T("file.background"), bgChips));
        var create = U.Btn(Loc.T("file.create"), "plus", () =>
        {
            if (!int.TryParse(wBox.Text, out var w) || !int.TryParse(hBox.Text, out var h) || w < 1 || h < 1 || w > 30000 || h > 30000) { Toast(Loc.T("file.invalid_size")); return; }
            NewDoc(w, h, Bg());
        }, true);
        create.Margin = new Thickness(18, 0, 0, 0); create.VerticalAlignment = VerticalAlignment.Bottom;
        custom.Children.Add(create);
        content.Children.Add(custom);

        var recent = Settings.Recent.Where(File.Exists).Take(12).ToList();
        if (recent.Count > 0)
        {
            content.Children.Add(new TextBlock { Text = Loc.T("file.recent"), Foreground = U.Ink, FontSize = 20, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 36, 0, 14) });
            var wp = new WrapPanel();
            foreach (var p in recent) wp.Children.Add(RecentCard(p));
            content.Children.Add(wp);
        }
        var sv = new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Grid.SetColumn(sv, 1);
        root.Children.Add(sv);
        FilePage.Children.Add(outer);
    }

    Button PresetCard(string name, int w, int h)
    {
        double max = 46, r = w / (double)h;
        double bw = r >= 1 ? max : max * r, bh = r >= 1 ? max / r : max;
        var sp = new StackPanel { Width = 118 };
        sp.Children.Add(new Border { Height = 52, Child = new Border { Width = bw, Height = bh, CornerRadius = new CornerRadius(3), BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xA9, 0xB0, 0xBC)), BorderThickness = new Thickness(1.5), Background = Brushes.White, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center } });
        sp.Children.Add(new TextBlock { Text = name, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 0) });
        sp.Children.Add(new TextBlock { Text = $"{w} × {h}", FontSize = 11.5, Foreground = U.Sub, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 2, 0, 0) });
        var b = new Button { Style = U.S("FlatBtn"), Content = sp, Padding = new Thickness(6, 14, 6, 12), Margin = new Thickness(0, 0, 10, 10), Background = U.Card };
        return b;
    }

    Button RecentCard(string path)
    {
        var img = new Image { Stretch = Stretch.Uniform, Width = 156, Height = 108 };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
        var sp = new StackPanel { Width = 160 };
        sp.Children.Add(new Border { Height = 112, Background = Checker(), CornerRadius = new CornerRadius(6), Child = img, ClipToBounds = true });
        sp.Children.Add(new TextBlock { Text = System.IO.Path.GetFileName(path), Margin = new Thickness(2, 8, 2, 0), TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = FontWeights.SemiBold });
        sp.Children.Add(new TextBlock { Text = System.IO.Path.GetDirectoryName(path), Margin = new Thickness(2, 1, 2, 0), TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 11, Foreground = U.Sub });
        var b = new Button { Style = U.S("FlatBtn"), Content = sp, Padding = new Thickness(8), Margin = new Thickness(0, 0, 10, 10), Background = U.Card, ToolTip = path };
        b.Click += async (s, e) => await OpenPath(path);
        _ = Task.Run(() =>
        {
            try
            {
                using var bmp = FileIO.IsProject(path) ? FileIO.ReadPreview(path) : LoadSmall(path);
                if (bmp == null) return;
                var src = Pix.ToBitmapSource(bmp);
                Dispatcher.BeginInvoke(() => img.Source = src);
            }
            catch { }
        });
        return b;
    }

    static SKBitmap LoadSmall(string path)
    {
        var b = Pix.Load(path);
        if (b == null) return null;
        float s = Math.Min(1f, 320f / Math.Max(b.Width, b.Height));
        if (s >= 1) return b;
        var nb = Pix.New((int)(b.Width * s), (int)(b.Height * s));
        using (var c = new SKCanvas(nb))
        using (var p = new SKPaint { FilterQuality = SKFilterQuality.High })
            c.DrawBitmap(b, new SKRect(0, 0, nb.Width, nb.Height), p);
        b.Dispose();
        return nb;
    }

    async void PasteAsNew()
    {
        var items = FileIO.FromClipboard();
        if (items.Count == 0) { Toast(Loc.T("file.clipboard_empty")); return; }
        if (!await ConfirmDiscard()) return;
        var (b0, _) = items[0];
        var d = new Doc(b0.Width, b0.Height);
        var L = new Layer { Name = Loc.T("doc.background"), Bmp = b0, IsBackground = true };
        d.Layers.Add(L); d.Active = L;
        SetDoc(d);
    }

    // ===================== automatic recovery save =====================

    readonly DispatcherTimer autosave = new() { Interval = TimeSpan.FromSeconds(90) };
    long autosavedId = -1;
    bool autosaving;
    static string RecoveryPath => System.IO.Path.Combine(Settings.RecoveryDir, "recovery" + FileIO.ProjectExt);
    /// <summary>Recovery file left by an earlier version (same content, old extension).</summary>
    static string LegacyRecoveryPath => System.IO.Path.Combine(Settings.RecoveryDir, "recovery" + FileIO.LegacyProjectExt);
    /// <summary>The recovery file to offer: the current one, or one left by an earlier version; null if none.</summary>
    static string FoundRecovery => File.Exists(RecoveryPath) ? RecoveryPath : File.Exists(LegacyRecoveryPath) ? LegacyRecoveryPath : null;

    void StartAutosave()
    {
        autosave.Tick += (s, e) => Autosave();
        autosave.Start();
        Loaded += (s, e) =>
        {
            if (TestMode || FoundRecovery is not string found) return;
            Toast(Loc.T("file.recovery_found"), Loc.T("file.recovery_restore"), async () =>
            {
                if (!await ConfirmDiscard()) return;
                try
                {
                    var d = FileIO.LoadProject(found);
                    SetDoc(d);
                    Doc.SavedId = -1; UpdateTitle();
                }
                catch { Toast(Loc.T("file.recovery_failed")); }
            }, 12);
        };
    }

    void Autosave()
    {
        if (TestMode || autosaving || Doc == null) return;
        if (!Doc.Dirty) return;
        if (Doc.Undo.CurrentId == autosavedId) return;
        autosaving = true;
        autosavedId = Doc.Undo.CurrentId;
        var snap = FileIO.Snap(Doc, true);
        Task.Run(() =>
        {
            try { Directory.CreateDirectory(Settings.RecoveryDir); FileIO.SaveProject(snap, RecoveryPath); }
            catch { }
            finally { snap.Dispose(); Dispatcher.BeginInvoke(() => autosaving = false); }
        });
    }

    void ClearRecovery()
    {
        if (TestMode) return;
        foreach (var p in new[] { RecoveryPath, LegacyRecoveryPath })
            try { if (File.Exists(p)) File.Delete(p); } catch { }
    }
}
