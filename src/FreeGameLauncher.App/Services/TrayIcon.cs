using System.Drawing;
using System.Windows.Forms;

namespace FreeGameLauncher.App.Services;

/// <summary>What the tray menu lists; asked for each time the menu opens.</summary>
public sealed record TrayItems(IReadOnlyList<(string Title, Action Play)> RecentGames, IReadOnlyList<(string Name, bool Active, Action Switch)> SteamAccounts);

/// <summary>Tray icon (WPF has none of its own). Menu: Open, the last 5 games, Switch Steam account, Sync now, Exit.</summary>
public sealed class TrayIcon : IDisposable
{
    readonly NotifyIcon icon;

    public TrayIcon(Action open, Func<TrayItems> items, Action sync, Action exit)
    {
        var menu = new ContextMenuStrip();
        menu.Opening += (_, _) =>
        {
            menu.Items.Clear();
            menu.Items.Add("Open", null, (_, _) => open());
            var now = items();
            if (now.RecentGames.Count > 0)
            {
                menu.Items.Add(new ToolStripSeparator());
                foreach (var (title, play) in now.RecentGames) menu.Items.Add(title.Replace("&", "&&"), null, (_, _) => play());
            }
            if (now.SteamAccounts.Count > 1)
            {
                menu.Items.Add(new ToolStripSeparator());
                var sw = new ToolStripMenuItem("Switch Steam account");
                foreach (var (name, active, doSwitch) in now.SteamAccounts)
                    sw.DropDownItems.Add(new ToolStripMenuItem(name.Replace("&", "&&"), null, (_, _) => doSwitch()) { Checked = active, Enabled = !active });
                menu.Items.Add(sw);
            }
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Sync now", null, (_, _) => sync());
            menu.Items.Add("Exit", null, (_, _) => exit());
        };
        menu.Items.Add("Open"); // so the menu opens at all; replaced on Opening
        icon = new NotifyIcon { Text = "Free Game Launcher", ContextMenuStrip = menu, Visible = true };
        icon.DoubleClick += (_, _) => open();
        icon.BalloonTipClicked += (_, _) => clicked?.Invoke();
        icon.BalloonTipClosed += (_, _) => clicked = null;
        UpdateIcon();
        ThemeService.WindowsThemeChanged += UpdateIcon;
    }

    /// <summary>Light ink on a dark taskbar, dark ink on a light one.</summary>
    void UpdateIcon()
    {
        var file = ThemeService.TaskbarIsLight ? "tray-light-taskbar.ico" : "tray-dark-taskbar.ico";
        var res = System.Windows.Application.GetResourceStream(new Uri($"pack://application:,,,/Assets/{file}"));
        var old = icon.Icon;
        icon.Icon = res is null ? SystemIcons.Application : new Icon(res.Stream, SystemInformation.SmallIconSize);
        old?.Dispose();
    }

    Action? clicked;

    /// <summary>Shows a notification; <paramref name="onClick"/> runs if the user clicks it.</summary>
    public void Notify(string text, Action? onClick = null)
    {
        clicked = onClick;
        icon.ShowBalloonTip(4000, "Free Game Launcher", text, ToolTipIcon.Info);
    }

    public void Dispose()
    {
        ThemeService.WindowsThemeChanged -= UpdateIcon;
        icon.Visible = false;
        icon.Dispose();
    }
}
