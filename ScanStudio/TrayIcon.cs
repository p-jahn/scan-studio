using System.IO;
using System.Windows;
using Forms = System.Windows.Forms;

namespace ScanStudio;

internal sealed class TrayIcon : IDisposable
{
    private readonly Forms.NotifyIcon icon;
    private readonly Forms.ContextMenuStrip menu = new();
    private readonly System.Drawing.Icon image;

    public TrayIcon(Action open, Action quit)
    {
        using var stream = Application.GetResourceStream(new Uri("pack://application:,,,/ScanStudio;component/Assets/ScanStudio.ico")).Stream;
        image = new System.Drawing.Icon(stream);
        menu.Items.Add(Text.Get("OpenApp"), null, (_, _) => open());
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add(Text.Get("QuitApp"), null, (_, _) => quit());
        icon = new Forms.NotifyIcon { Icon = image, Text = "Scan Studio", ContextMenuStrip = menu, Visible = true };
        icon.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) open(); };
    }

    public void Dispose() { icon.Visible = false; icon.Dispose(); menu.Dispose(); image.Dispose(); }
}
