using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Painter;

public partial class MainWindow
{
    bool modelsBusy;
    /// <summary>Tests: download missing models without asking.</summary>
    public bool AutoModels;

    /// <summary>
    /// Makes sure the AI model files exist. If not, asks once ("download now?") and downloads them with a progress card.
    /// true = the models are ready. ask=false downloads without asking (tests).
    /// </summary>
    public async Task<bool> EnsureModels(ModelFile[] files, string toolName, bool ask = true)
    {
        if (ModelStore.HasAll(files)) return true;
        if (modelsBusy) return false;
        modelsBusy = true;
        try
        {
            long bytes = ModelStore.MissingBytes(files);
            string mb = Loc.F("models.mb", Math.Ceiling(bytes / 1048576.0));
            if (ask && !AutoModels)
            {
                int r = await Ask(Loc.T("models.ask_title"), Loc.F("models.ask_msg", toolName, mb),
                    Loc.T("models.download"), Loc.T("common.not_now"));
                if (r != 0) return false;
            }
            ModelStore.CleanPartials();
            using var cts = new CancellationTokenSource();
            var (bar, text) = ShowDownloadCard(toolName, cts);
            var prog = new Progress<(long done, long total)>(p =>
            {
                bar.Maximum = Math.Max(1, p.total); bar.Value = p.done;
                text.Text = Loc.F("models.progress", p.done / 1048576.0, p.total / 1048576.0, p.total > 0 ? p.done * 100.0 / p.total : 0);
            });
            try
            {
                await Task.Run(() => ModelStore.DownloadAsync(files, prog, cts.Token));
                CloseModal();
                NotifyModelsReady(toolName, bytes);
                return true;
            }
            catch (OperationCanceledException) { CloseModal(); Toast(Loc.T("models.cancelled")); return false; }
            catch (Exception ex)
            {
                CloseModal();
                if (!TestMode) await Ask(Loc.T("models.err_title"), Loc.F("models.err_msg", ex.Message), Loc.T("common.ok"));
                else Toast(Loc.F("models.err_msg", ex.Message), seconds: 6);
                return false;
            }
        }
        finally { modelsBusy = false; }
    }

    void CloseModal() { if (cancelAsk != null) return; /* a question has taken its place */ ModalHost.Visibility = Visibility.Collapsed; ModalHost.Children.Clear(); }

    (ProgressBar bar, TextBlock text) ShowDownloadCard(string toolName, CancellationTokenSource cts)
    {
        ModalHost.Children.Clear();
        var sp = new StackPanel();
        sp.Children.Add(new TextBlock { Text = Loc.F("models.downloading", toolName), Foreground = U.Ink, FontSize = 17, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 12), TextWrapping = TextWrapping.Wrap });
        var bar = new ProgressBar { Height = 8, Minimum = 0, Maximum = 1, Value = 0, Foreground = U.Accent, Background = U.Line, BorderThickness = new Thickness(0) };
        sp.Children.Add(bar);
        var text = new TextBlock { Text = Loc.T("models.connecting"), Foreground = U.Sub, Margin = new Thickness(0, 8, 0, 0) };
        sp.Children.Add(text);
        sp.Children.Add(new TextBlock { Text = Loc.F("models.where", U.ShowPath(ModelStore.Dir)), Foreground = U.Sub, FontSize = 11.5, Margin = new Thickness(0, 10, 0, 0), TextWrapping = TextWrapping.Wrap });
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
        var cancel = U.Btn(Loc.T("common.cancel"), null, () => cts.Cancel());
        cancel.MinWidth = 90;
        row.Children.Add(cancel);
        sp.Children.Add(row);
        var card = new Border
        {
            Background = U.Card, CornerRadius = new CornerRadius(14), Padding = new Thickness(24, 22, 22, 18), Width = 460, Child = sp,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Effect = new DropShadowEffect { BlurRadius = 30, ShadowDepth = 4, Opacity = 0.25 }
        };
        ModalHost.Children.Add(card);
        ModalHost.Visibility = Visibility.Visible;
        return (bar, text);
    }
}
