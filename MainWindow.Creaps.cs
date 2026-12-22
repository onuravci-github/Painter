using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Creaps.Updates;

namespace Painter;

/// <summary>
/// "Creaps" section of the settings menu: open / install Creaps Hub, send feedback (mail draft), and the
/// "Buy me a coffee" button (hidden while CreapsLinks.CoffeeEnabled is false).
/// </summary>
public partial class MainWindow
{
#if !MAC // the Mac version opens Creaps Hub but does not install it
    bool hubBusy;
    int hubPct = -1;
    MenuItem hubItem;   // the Hub row of the menu that is open now (updated live while installing)
#endif

#if LOCAL_TESTS && !MAC
    /// <summary>Tests: show the coffee button even while it is switched off.</summary>
    internal static bool CoffeePreview => Environment.GetEnvironmentVariable("CREAPS_COFFEE_PREVIEW") == "1";
    internal ContextMenu TestMenu;

    /// <summary>Tests: opens the settings menu and saves a picture of it.</summary>
    internal async Task TestSettingsMenu(string file)
    {
        ShowThemeMenu(TopRight);
        await Task.Delay(600);
        var el = TestMenu;
        if (el == null) return;
        el.UpdateLayout();
        double dpi = VisualTreeHelper.GetDpi(el).PixelsPerDip;
        var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Ceiling(el.ActualWidth * dpi), (int)Math.Ceiling(el.ActualHeight * dpi), 96 * dpi, 96 * dpi, PixelFormats.Pbgra32);
        rtb.Render(el);
        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
        enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
        using (var fs = File.Create(file)) enc.Save(fs);
        el.IsOpen = false;
    }
#else
    internal static bool CoffeePreview => false;
#endif

    void AddCreapsItems(ContextMenu m)
    {
#if LOCAL_TESTS
        TestMenu = m;
#endif
        m.Items.Add(new MenuItem { Header = new TextBlock { Text = "Creaps", Foreground = U.Sub, FontSize = 12 }, IsEnabled = false });

#if !MAC
        hubItem = new MenuItem { StaysOpenOnClick = true };
        UpdateHubItem();
        hubItem.Click += (s, e) =>
        {
            if (hubBusy) return;
            if (CreapsLinks.HubInstalled)
            {
                m.IsOpen = false;
                if (!CreapsLinks.OpenHub()) Toast(Loc.T("creaps.hub_open_failed"), seconds: 5);
            }
            else InstallHub();
        };
        m.Items.Add(hubItem);
        m.Closed += (s, e) => hubItem = null;
#else
        // offered only when Creaps Hub is on this Mac
        if (CreapsLinks.HubInstalled)
        {
            var hub = new MenuItem { Header = U.IconText("hub", Loc.T("creaps.hub_open"), 16), ToolTip = Loc.T("creaps.hub_tip") };
            hub.Click += (s, e) => { if (!CreapsLinks.OpenHub()) Toast(Loc.T("creaps.hub_open_failed"), seconds: 5); };
            m.Items.Add(hub);
        }
#endif

        var mail = new MenuItem { Header = U.IconText("mail", Loc.T("creaps.feedback"), 16), ToolTip = Loc.F("creaps.feedback_tip", CreapsLinks.FeedbackAddress) };
        mail.Click += (s, e) => SendFeedback();
        m.Items.Add(mail);

        if (CreapsLinks.CoffeeEnabled || CoffeePreview) m.Items.Add(CoffeeButton(() => m.IsOpen = false));
    }

#if !MAC
    void UpdateHubItem()
    {
        if (hubItem == null) return;
        string text = hubBusy ? (hubPct >= 0 ? Loc.F("creaps.hub_installing_pct", hubPct) : Loc.T("creaps.hub_installing"))
                    : CreapsLinks.HubInstalled ? Loc.T("creaps.hub_open") : Loc.T("creaps.hub_install");
        hubItem.Header = U.IconText(hubBusy ? "refresh" : "hub", text, 16);
        hubItem.ToolTip = hubBusy ? null : Loc.T("creaps.hub_tip");
        hubItem.Cursor = hubBusy ? Cursors.Wait : null;
    }

    async void InstallHub()
    {
        if (hubBusy) return;
        hubBusy = true; hubPct = -1; UpdateHubItem();
        string ua = "Creaps-" + AppPaths.AppName + "/" + AppVersion;
        LogUpdate("hub install: start");
        string err;
        try
        {
            err = await Task.Run(() => CreapsLinks.InstallHub(ua, (got, total) =>
            {
                if (total <= 0) return;
                int p = (int)(got * 100 / total);
                Dispatcher.BeginInvoke(() => { if (hubBusy && p != hubPct) { hubPct = p; UpdateHubItem(); } });
            }, null));
        }
        catch (Exception ex) { err = ex.Message; }
        hubBusy = false; hubPct = -1;
        UpdateHubItem();
        if (err == null) { LogUpdate("hub install: ok"); Toast(Loc.T("creaps.hub_installed"), seconds: 4); }
        else { LogUpdate("hub install failed: " + err); Toast(Loc.T("creaps.hub_failed"), seconds: 6); }
    }

#endif

    void SendFeedback()
    {
        string app = AppPaths.AppName, ver = AppVersion;
#if MAC
        bool ok = CreapsLinks.OpenUrl(CreapsLinks.FeedbackMailto(app, ver, Loc.IsTr));
#else
        bool ok = CreapsLinks.HasMailApp()
            ? CreapsLinks.OpenUrl(CreapsLinks.FeedbackMailto(app, ver, Loc.IsTr))
            : CreapsLinks.OpenUrl(CreapsLinks.FeedbackGmailUrl(app, ver, Loc.IsTr));
#endif
        if (!ok) Toast(Loc.F("creaps.feedback_failed", CreapsLinks.FeedbackAddress), seconds: 6);
    }

    /// <summary>Small warm pill: cup glyph + "Buy me a coffee". Opens CreapsLinks.CoffeeUrl.</summary>
    static FrameworkElement CoffeeButton(Action closeMenu)
    {
        var warm = WColor.FromRgb(0xE8, 0x91, 0x3A);
        Brush Tint(byte a) { var b = new SolidColorBrush(WColor.FromArgb(a, warm.R, warm.G, warm.B)); b.Freeze(); return b; }
        Brush idle = Tint(0x22), hover = Tint(0x3A), line = Tint(0x66);
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(Icons.Get("coffee", 15, 1.9, new SolidColorBrush(warm)));
        row.Children.Add(new TextBlock { Text = Loc.T("creaps.coffee"), Foreground = U.Ink, FontSize = 12.5, FontWeight = FontWeights.SemiBold, Margin = new Thickness(7, 0, 0, 1), VerticalAlignment = VerticalAlignment.Center });
        var pill = new Border
        {
            Background = idle, BorderBrush = line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(14),
            Padding = new Thickness(11, 4, 13, 5), Cursor = Cursors.Hand, HorizontalAlignment = HorizontalAlignment.Left,
            Child = row, ToolTip = Loc.T("creaps.coffee_tip"),
        };
        pill.MouseEnter += (s, e) => pill.Background = hover;
        pill.MouseLeave += (s, e) => pill.Background = idle;
        pill.MouseLeftButtonUp += (s, e) => { e.Handled = true; closeMenu(); if (!string.IsNullOrEmpty(CreapsLinks.CoffeeUrl)) CreapsLinks.OpenUrl(CreapsLinks.CoffeeUrl); };
        return new Border { Margin = new Thickness(8, 4, 8, 6), Child = pill };
    }
}
