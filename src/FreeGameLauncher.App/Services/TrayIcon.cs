using System.Drawing;
using System.Windows.Forms;

namespace FreeGameLauncher.App.Services;

/// <summary>Tray icon (WPF has none of its own).</summary>
public sealed class TrayIcon : IDisposable
{
    readonly NotifyIcon icon;

    public TrayIcon(Action open, Action sync, Action exit)
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add("Open Free Game Launcher", null, (_, _) => open());
        menu.Items.Add("Sync now", null, (_, _) => sync());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => exit());
        icon = new NotifyIcon
        {
            Text = "Free Game Launcher",
            Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!) ?? SystemIcons.Application,
            ContextMenuStrip = menu,
            Visible = true,
        };
        icon.DoubleClick += (_, _) => open();
    }

    public void Notify(string text) => icon.ShowBalloonTip(3000, "Free Game Launcher", text, ToolTipIcon.Info);

    public void Dispose()
    {
        icon.Visible = false;
        icon.Dispose();
    }
}
