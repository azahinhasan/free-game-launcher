using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FreeGameLauncher.Core;
using FreeGameLauncher.Core.Data;

namespace FreeGameLauncher.App.ViewModels;

/// <summary>
/// The Launchers page: one row per launcher on this PC, its saved accounts as buttons. Clicking an account switches to it
/// and opens its launcher. Switching, adding and forgetting use the shell's code; this page only arranges them.
/// </summary>
public sealed partial class LaunchersViewModel : ObservableObject
{
    readonly MainViewModel shell;
    /// <summary>The order of each launcher's accounts since the page was opened: it does not move under the mouse.</summary>
    readonly Dictionary<string, List<string>> order = [];
    (string Source, string Id)? busy;

    public LaunchersViewModel(MainViewModel shell)
    {
        this.shell = shell;
        shell.AccountsChanged += () => { if (shell.Page == this) Reload(); };
    }

    internal MainViewModel Shell => shell;
    [ObservableProperty] public partial IReadOnlyList<LauncherGroup> Groups { get; private set; } = [];
    public bool IsEmpty => Groups.Count == 0;

    /// <summary>A switch is running: its account shows a turning ring and no other switch starts.</summary>
    internal bool IsBusy => busy is not null;
    internal bool IsOpening(Account a) => busy == (a.Source, a.SourceAccountId);

    internal void SetBusy(Account? a)
    {
        busy = a is null ? null : (a.Source, a.SourceAccountId);
        foreach (var t in Groups.SelectMany(g => g.Tiles)) t.BusyChanged();
    }

    /// <summary>Opening the page sorts: signed in first, then last used. Later reloads keep that order; new accounts go last.</summary>
    public void Reload(bool sort = false)
    {
        if (sort) order.Clear();
        var avatars = AccountsViewModel.AvatarDir(shell);
        var switchable = shell.AccountLaunchers();
        Groups = shell.OpenableLaunchers().Select(source =>
        {
            var accounts = shell.AccountsOf(source);
            if (!order.TryGetValue(source, out var ids))
                ids = order[source] = accounts.OrderByDescending(shell.IsSignedIn).ThenByDescending(a => a.LastUsed ?? DateTime.MinValue)
                    .ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase).Select(a => a.SourceAccountId).ToList();
            foreach (var a in accounts) if (!ids.Contains(a.SourceAccountId)) ids.Add(a.SourceAccountId);
            var hidden = shell.Settings.HideAccountNames;
            var sorted = accounts.OrderBy(a => ids.IndexOf(a.SourceAccountId)).ToList();
            var initials = hidden ? sorted.Select(a => shell.NameOf(a).Split(' ')[^1]).ToList() : Account.Initials(sorted.Select(ProfileTile.OwnName).ToList());
            return new LauncherGroup(source, sorted.Select((a, i) => new ProfileTile(this, a, avatars, initials[i])).ToList(), switchable.Contains(source));
        }).ToList();
        OnPropertyChanged(nameof(IsEmpty));
    }

    [RelayCommand]
    void Open(string source) => shell.OpenLauncher(source);

    [RelayCommand]
    async Task AddAsync(string? source)
    {
        await shell.AddAccountAsync(source);
        Reload();
    }

    [RelayCommand]
    void Manage() => shell.Navigate(Tab.Settings, "accounts");
}

/// <summary>One launcher's row: its badge and name, a button per account, then "+".</summary>
public sealed class LauncherGroup(string source, IReadOnlyList<ProfileTile> tiles, bool canAdd)
{
    public string Source { get; } = source;
    public string Name => SourceIds.DisplayName(Source);
    public string Badge => MainViewModel.Badge(Source);
    public IReadOnlyList<ProfileTile> Tiles { get; } = tiles;
    /// <summary>The accounts, then "+". A launcher the app cannot switch (GOG Galaxy) has one button that opens it.</summary>
    public IReadOnlyList<object> Items => canAdd ? [.. Tiles, new AddTile(Source, Name)] : [new OpenTile(Source, Name)];
}

public sealed record AddTile(string Source, string Name);
public sealed record OpenTile(string Source, string Name);

/// <summary>One account's button: its picture or letter and its name. Clicking switches to it and opens its launcher.</summary>
public sealed partial class ProfileTile : ObservableObject
{
    readonly LaunchersViewModel page;
    readonly bool hidden;
    MainViewModel Shell => page.Shell;

    public ProfileTile(LaunchersViewModel page, Account account, string? avatarDir, string initial)
    {
        (this.page, Account, Initial) = (page, account, initial);
        IsSignedIn = Shell.IsSignedIn(account);
        NeedsSignIn = !IsSignedIn && Shell.NeedsSignIn(account);
        hidden = Shell.Settings.HideAccountNames;
        Name = hidden ? Shell.NameOf(account) : OwnName(account);
        Colour = AccountsViewModel.ColourBrush(AccountsViewModel.ColourOf(account));
        if (!hidden) Picture = AccountsViewModel.Avatar(account, avatarDir, 72);
    }

    /// <summary>The name without the login added for twins: the login goes on the second line instead.</summary>
    internal static string OwnName(Account a) => string.IsNullOrWhiteSpace(a.Nickname) ? a.DisplayName : a.Nickname;

    public Account Account { get; }
    public string Name { get; }
    /// <summary>One line on the button: at most 24 characters, then "…". The tooltip has the whole name.</summary>
    public string ShortName => Short(Name);
    static string Short(string s) => s.Length > 24 ? s[..24].TrimEnd() + "\u2026" : s;
    public string Initial { get; }
    public bool IsSignedIn { get; }
    public bool NeedsSignIn { get; }
    public Brush Colour { get; }
    public ImageSource? Picture { get; }
    string Launcher => SourceIds.DisplayName(Account.Source);

    /// <summary>The second line: the login name when two accounts share a name, or that the login has expired.</summary>
    public string? Detail => NeedsSignIn ? "Sign in again" : Account.SameNameAsAnother && !hidden ? Short(Account.LoginName) : null;

    public bool IsOpening => page.IsOpening(Account);
    public string Hint => NeedsSignIn ? $"Its login has expired. Sign in to it again in {Launcher}"
        : IsSignedIn ? $"{Name} is signed in. Open {Launcher}" : $"Switch to {Name} and open {Launcher}";
    public string AutomationName =>
        (IsSignedIn ? "Open " : "Switch to ") + string.Join(", ", new[] { Name, Account.SameNameAsAnother && !hidden ? Account.LoginName : null, Launcher }.Where(s => s is not null))
        + (IsSignedIn ? ", signed in" : NeedsSignIn ? ", needs you to sign in" : "");

    public void BusyChanged() => OnPropertyChanged(nameof(IsOpening));

    [RelayCommand]
    async Task OpenAsync()
    {
        if (page.IsBusy) return; // a double-click, or another switch is running
        page.SetBusy(Account);
        // Opening a launcher that is signed in already takes no time: keep the ring long enough to see, and to drop a double-click.
        try { await Task.WhenAll(Shell.OpenAsAsync(Account), Task.Delay(700)); }
        finally { page.SetBusy(null); }
        page.Reload();
    }

    // ---- right-click ----

    [RelayCommand]
    async Task RenameAsync()
    {
        if (await SettingsViewModel.RenameAccountAsync(Shell, Account)) page.Reload();
    }

    public IReadOnlyList<ColourChoice> Colours => AccountsViewModel.Palette.Select((hex, i) =>
        new ColourChoice(AccountsViewModel.PaletteNames[i], AccountsViewModel.ColourBrush(hex), hex, string.Equals(hex, AccountsViewModel.ColourOf(Account), StringComparison.OrdinalIgnoreCase), SetColourCommand)).ToList();

    [RelayCommand]
    async Task SetColourAsync(string? hex)
    {
        await Shell.Db.SetAccountLookAsync(Account.Source, Account.SourceAccountId, Account.Nickname, hex);
        await Shell.RefreshAsync();
        page.Reload();
    }

    [RelayCommand]
    void ShowGames() => Shell.ShowAccountGames(Account);

    [RelayCommand]
    void CreateShortcut() => Shell.CreateAccountShortcut(Account);

    [RelayCommand]
    Task ForgetAsync() => Shell.ForgetAccountAsync(Account); // the page reloads when the account goes, and again on Undo
}
