using System.Drawing;
using System.Windows.Forms;
using FreeGameLauncher.Core.Settings;

namespace FreeGameLauncher.App.Services;

/// <summary>What the tray menu lists; asked for each time the menu opens.</summary>
public sealed record TrayItems(IReadOnlyList<(string Title, Action Play)> RecentGames, IReadOnlyList<(string Name, bool Active, Action Switch)> SteamAccounts);

/// <summary>Tray icon (WPF has none of its own). Menu: Open, the last 5 games, Switch Steam account, Sync now, Exit.</summary>
public sealed class TrayIcon : IDisposable
{
    readonly NotifyIcon icon;

    readonly Func<TrayIconChoice> choice;

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr handle);

    public TrayIcon(Action open, Func<TrayItems> items, Action sync, Action exit, Func<TrayIconChoice> choice)
    {
        this.choice = choice;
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

    static Icon? Load(string file) =>
        System.Windows.Application.GetResourceStream(new Uri($"pack://application:,,,/Assets/{file}")) is { } res ? new Icon(res.Stream, SystemInformation.SmallIconSize) : null;

    /// <summary>
    /// The icon chosen in Settings. Automatic: light ink on a dark taskbar, dark ink on a light one. The colours are the
    /// white icon painted in that colour, so there is one shape and no picture file per colour.
    /// </summary>
    public void UpdateIcon()
    {
        var chosen = choice();
        var next = chosen switch
        {
            TrayIconChoice.App => Load("app.ico"),
            TrayIconChoice.White => Load("tray-dark-taskbar.ico"),
            TrayIconChoice.Dark => Load("tray-light-taskbar.ico"),
            TrayIconChoice.Mint => Painted(Color.FromArgb(0x7F, 0xE0, 0xA8)),
            TrayIconChoice.Amber => Painted(Color.FromArgb(0xFF, 0xC4, 0x6B)),
            TrayIconChoice.Blue => Painted(Color.FromArgb(0x8F, 0xC7, 0xFF)),
            _ => Load(ThemeService.TaskbarIsLight ? "tray-light-taskbar.ico" : "tray-dark-taskbar.ico"),
        };
        var (old, oldHandle) = (icon.Icon, painted);
        painted = paintedNext;
        paintedNext = IntPtr.Zero;
        icon.Icon = next ?? SystemIcons.Application;
        old?.Dispose();
        if (oldHandle != IntPtr.Zero) DestroyIcon(oldHandle); // an icon made from a bitmap is ours to free
    }

    IntPtr painted, paintedNext;

    /// <summary>The white icon with every pixel in <paramref name="colour"/>; how see-through each pixel is stays.</summary>
    Icon? Painted(Color colour)
    {
        try
        {
            using var white = Load("tray-dark-taskbar.ico");
            if (white is null) return null;
            // Drawn onto a see-through picture (Icon.ToBitmap cannot read every icon file).
            using var bitmap = new Bitmap(white.Width, white.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bitmap)) g.DrawIcon(white, new Rectangle(0, 0, white.Width, white.Height));
            for (var y = 0; y < bitmap.Height; y++)
                for (var x = 0; x < bitmap.Width; x++)
                    bitmap.SetPixel(x, y, Color.FromArgb(bitmap.GetPixel(x, y).A, colour));
            paintedNext = bitmap.GetHicon();
            return Icon.FromHandle(paintedNext);
        }
        // The colour is a nicety: without it the tray shows the automatic icon, never no icon.
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.Runtime.InteropServices.ExternalException)
        {
            Serilog.Log.Warning(e, "Could not colour the tray icon");
            return Load(ThemeService.TaskbarIsLight ? "tray-light-taskbar.ico" : "tray-dark-taskbar.ico");
        }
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
        if (painted != IntPtr.Zero) DestroyIcon(painted);
    }
}
