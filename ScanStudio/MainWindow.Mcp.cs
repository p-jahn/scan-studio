using System.Windows;

namespace ScanStudio;

public partial class MainWindow
{
    private bool syncingMcp = true;
    private void McpChanged(object? sender, EventArgs e) => RenderMcp();
    private void RenderMcp()
    {
        if (Application.Current is not App app) return;
        syncingMcp = true;
        McpEnabledCheck.IsEnabled = !app.McpInitializing;
        McpEnabledCheck.IsChecked = app.McpSettings.Enabled;
        McpStatusText.Text = app.McpStatus;
        McpCopyButton.IsEnabled = app.McpRunning;
        syncingMcp = false;
    }

    private async void McpEnabled_Changed(object sender, RoutedEventArgs e)
    {
        if (syncingMcp || Application.Current is not App app) return;
        McpEnabledCheck.IsEnabled = false;
        try { await app.SetMcpEnabledAsync(McpEnabledCheck.IsChecked == true); }
        catch (Exception error) { McpStatusText.Text = Text.Get("McpFailed", error.Message); }
        finally { McpEnabledCheck.IsEnabled = true; }
    }

    private void McpCopy_Click(object sender, RoutedEventArgs e)
    {
        if (Application.Current is not App { McpRunning: true } app) return;
        try
        {
            Clipboard.SetText(app.ClientConfiguration(McpTransportBox.SelectedIndex == 1));
            McpStatusText.Text = Text.Get("McpCopied");
        }
        catch (Exception error) { McpStatusText.Text = error.Message; }
    }
}
