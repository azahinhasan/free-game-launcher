using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FreeGameLauncher.Core;
using FreeGameLauncher.Core.Accounts;
using FreeGameLauncher.Core.Data;

namespace FreeGameLauncher.App.ViewModels;

/// <summary>
/// Settings, Accounts (accounts-redesign, idea A): one card per launcher on this PC, its accounts inside.
/// Switching, renaming, forgetting and adding use the shell's code; this page only arranges them.
/// </summary>
public sealed partial class AccountsViewModel : ObservableObject
{
    /// <summary>Order of the cards. Each next card goes in the shortest column.</summary>
    public static readonly string[] Palette = ["#E8D37A", "#8FC7FF", "#FFC46B", "#F2A3C7", "#C3B2FF", "#FFA98F", "#A5E3E0"];
    public static readonly string[] PaletteNames = ["Yellow", "Blue", "Orange", "Pink", "Purple", "Coral", "Teal"];

    readonly MainViewModel shell;
    List<LauncherCard> cards = [];
    double contentWidth = 1000, windowWidth = 1280;

    public AccountsViewModel(MainViewModel shell)
    {
        this.shell = shell;
        shell.AccountsChanged += () => _ = ReloadAsync();
    }

    public MainViewModel Shell => shell;
    public ObservableCollection<IReadOnlyList<LauncherCard>> Columns { get; } = [];
    [ObservableProperty] public partial string Summary { get; set; } = "";
    [ObservableProperty] public partial bool ShowFind { get; set; }
    [ObservableProperty] public partial bool NoMatch { get; set; }
    /// <summary>The row being switched: its button says "Switching…" and the other Switch buttons are off.</summary>
    [ObservableProperty] public partial AccountRowViewModel? Busy { get; set; }
    [ObservableProperty] public partial string Query { get; set; } = "";

    public bool HideNames => shell.Settings.HideAccountNames;
    public string HideNamesLabel => HideNames ? "Show names" : "Hide names";

    partial void OnQueryChanged(string value) => Arrange();
    partial void OnBusyChanged(AccountRowViewModel? value) { foreach (var r in cards.SelectMany(c => c.Rows)) r.BusyChanged(); }

    [RelayCommand]
    void ToggleNames()
    {
        shell.Settings.HideAccountNames = !shell.Settings.HideAccountNames;
        shell.SettingsStore.SaveQuietly();
        OnPropertyChanged(nameof(HideNames));
        OnPropertyChanged(nameof(HideNamesLabel));
        // Home and the Library show the names too.
        _ = shell.RefreshAsync().ContinueWith(_ => ReloadAsync(), TaskScheduler.FromCurrentSynchronizationContext());
    }

    [RelayCommand]
    async Task AddAsync(string? source)
    {
        await shell.AddAccountAsync(source);
        await ReloadAsync();
    }

    public async Task ReloadAsync()
    {
        var all = await shell.Db.GetAccountsAsync(true);
        var avatars = AvatarDir(shell);
        cards = shell.AccountLaunchers().Select(source =>
        {
            var mine = shell.AccountsOf(source);
            var rows = mine.Select(a => new AccountRowViewModel(this, a, avatars))
                .OrderByDescending(r => r.IsSignedIn).ThenByDescending(r => r.Account.LastUsed ?? DateTime.MinValue).ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
            // A saved login is deleted when forgotten, so only Steam and Battle.net (which keep their own) can show one again.
            var forgotten = shell.AccountSwitchers.For(source) is SavedSignInAccounts ? [] : all.Where(a => a.Source == source && a.Forgotten).ToList();
            return new LauncherCard(this, source, rows, forgotten);
        }).ToList();
        var count = cards.Sum(c => c.Rows.Count);
        var launchers = cards.Count(c => c.Rows.Count > 0);
        Summary = $"{count} {(count == 1 ? "account" : "accounts")} on {launchers} {(launchers == 1 ? "launcher" : "launchers")}";
        ShowFind = count > 8;
        if (!ShowFind) Query = "";
        Busy = null;
        Arrange();
    }

    /// <summary>The page's width and the window's: 3 columns when the window is wider than 1700 px, else 2 (1 when very narrow).</summary>
    public void SetWidth(double content, double window)
    {
        var before = ColumnCount;
        (contentWidth, windowWidth) = (content, window);
        if (ColumnCount != before) Arrange();
    }

    int ColumnCount => windowWidth > 1700 ? 3 : contentWidth < 720 ? 1 : 2; // one column when two would cut the second line short

    void Arrange()
    {
        var q = Query.Trim();
        foreach (var c in cards) c.Filter(q);
        var shown = cards.Where(c => q.Length == 0 || c.Visible.Count > 0).ToList();
        NoMatch = q.Length > 0 && shown.Count == 0;
        var n = ColumnCount;
        var columns = Enumerable.Range(0, n).Select(_ => new List<LauncherCard>()).ToList();
        var heights = new double[n];
        foreach (var c in shown)
        {
            var i = Array.IndexOf(heights, heights.Min());
            columns[i].Add(c);
            heights[i] += c.EstimatedHeight;
        }
        Columns.Clear();
        foreach (var col in columns) Columns.Add(col);
    }

    internal static Brush ColourBrush(string hex)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }

    /// <summary>Steam's folder of account pictures on this PC, or null.</summary>
    internal static string? AvatarDir(MainViewModel shell) => shell.Sync.Steam.Path is { } steamPath ? Path.Combine(steamPath, "config", "avatarcache") : null;

    /// <summary>The account's picture: Steam keeps a copy of each one on this PC. Null for other launchers.</summary>
    internal static ImageSource? Avatar(Account account, string? avatarDir, int pixels)
    {
        if (account.Source != SourceIds.Steam || avatarDir is null || Path.Combine(avatarDir, account.SourceAccountId + ".png") is not { } file || !File.Exists(file)) return null;
        try
        {
            var img = new BitmapImage();
            img.BeginInit();
            img.CacheOption = BitmapCacheOption.OnLoad;
            img.DecodePixelWidth = pixels;
            img.UriSource = new Uri(file);
            img.EndInit();
            img.Freeze();
            return img;
        }
        catch (Exception e) when (e is IOException or NotSupportedException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>The account's colour, or one picked from its id so it stays the same every time.</summary>
    internal static string ColourOf(Account a) =>
        a.Colour is { } c && Palette.Contains(c, StringComparer.OrdinalIgnoreCase) ? c : Palette[a.SourceAccountId.Sum(ch => ch) % Palette.Length];
}

/// <summary>One launcher's card: its name, how many accounts, "+" and the accounts.</summary>
public sealed partial class LauncherCard : ObservableObject
{
    readonly AccountsViewModel page;
    readonly IReadOnlyList<Account> forgotten;

    public LauncherCard(AccountsViewModel page, string source, IReadOnlyList<AccountRowViewModel> rows, IReadOnlyList<Account> forgotten)
    {
        (this.page, Source, Rows, this.forgotten) = (page, source, rows, forgotten);
        Visible = rows;
    }

    public string Source { get; }
    public string Name => SourceIds.DisplayName(Source);
    public string Badge => MainViewModel.Badge(Source);
    public IReadOnlyList<AccountRowViewModel> Rows { get; }
    [ObservableProperty] public partial IReadOnlyList<AccountRowViewModel> Visible { get; set; }
    public string CountText => $"{Rows.Count} {(Rows.Count == 1 ? "account" : "accounts")}";
    public bool IsEmpty => Rows.Count == 0;
    public string AddName => $"Add a {Name} account";
    public string? ForgottenText => forgotten.Count == 0 ? null : $"Show {forgotten.Count} forgotten {(forgotten.Count == 1 ? "account" : "accounts")} again";
    public double EstimatedHeight => 90 + (IsEmpty ? 90 : Visible.Count * 64) + (ForgottenText is null ? 0 : 44);

    public void Filter(string q) => Visible = q.Length == 0 ? Rows : Rows.Where(r => r.Matches(q) || Name.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();

    [RelayCommand]
    async Task ShowForgottenAsync()
    {
        foreach (var a in forgotten) await page.Shell.Db.SetAccountForgottenAsync(a.Source, a.SourceAccountId, false);
        await page.Shell.RefreshAsync();
        await page.ReloadAsync();
    }
}

/// <summary>One account: picture, name, "N games · used X", then Signed in, Switch or Sign in, and the "⋯" menu.</summary>
public sealed partial class AccountRowViewModel : ObservableObject
{
    readonly AccountsViewModel page;
    MainViewModel Shell => page.Shell;

    public AccountRowViewModel(AccountsViewModel page, Account account, string? avatarDir)
    {
        (this.page, Account) = (page, account);
        IsSignedIn = Shell.IsSignedIn(account);
        NeedsSignIn = !IsSignedIn && Shell.NeedsSignIn(account);
        Colour = AccountsViewModel.ColourBrush(AccountsViewModel.ColourOf(account));
        if (!page.HideNames) Picture = AccountsViewModel.Avatar(account, avatarDir, 76);
    }

    public Account Account { get; }
    public bool IsSignedIn { get; }
    public bool NeedsSignIn { get; }
    public Brush Colour { get; }
    public ImageSource? Picture { get; }
    public string Launcher => SourceIds.DisplayName(Account.Source);

    /// <summary>The name without the login added for twins: the login goes on the second line instead.</summary>
    string OwnName => string.IsNullOrWhiteSpace(Account.Nickname) ? Account.DisplayName : Account.Nickname;
    public string Name => page.HideNames ? Shell.NameOf(Account) : OwnName;
    public string Initial => page.HideNames ? Name.Split(' ')[^1] : OwnName.Length > 0 ? OwnName[..1].ToUpperInvariant() : "?";

    public string Detail
    {
        get
        {
            var parts = new List<string>();
            if (Account.SameNameAsAnother && !page.HideNames) parts.Add(Account.LoginName);
            if (Shell.AccountGames(Account) is { } n) parts.Add($"{n} {(n == 1 ? "game" : "games")}");
            if (!NeedsSignIn) parts.Add(Account.LastUsed is { } t ? $"used {GameTileViewModel.Ago(t)}" : IsSignedIn ? "signed in now" : "not used yet");
            // "Needs you to sign in" follows in amber.
            return string.Join(" \u00B7 ", parts) + (NeedsSignIn && parts.Count > 0 ? " \u00B7 " : "");
        }
    }

    public string AutomationName => $"{Name}, {Launcher}" + (IsSignedIn ? ", signed in" : NeedsSignIn ? ", needs you to sign in" : "");
    public string MoreName => $"More for {AutomationName}";

    public bool Matches(string q) =>
        Name.Contains(q, StringComparison.OrdinalIgnoreCase) || (!page.HideNames && (Account.LoginName.Contains(q, StringComparison.OrdinalIgnoreCase)
            || Account.DisplayName.Contains(q, StringComparison.OrdinalIgnoreCase)));

    // ---- switch ----

    public bool IsSwitching => page.Busy == this;
    public bool CanSwitch => page.Busy is null;
    public string SwitchLabel => IsSwitching ? "Switching\u2026" : "Switch";
    public bool ShowSwitch => !IsSignedIn && !NeedsSignIn;

    public void BusyChanged()
    {
        OnPropertyChanged(nameof(IsSwitching));
        OnPropertyChanged(nameof(CanSwitch));
        OnPropertyChanged(nameof(SwitchLabel));
    }

    [RelayCommand]
    async Task SwitchAsync()
    {
        if (page.Busy is not null) return;
        page.Busy = this;
        try { await Shell.SwitchAccountAsync(Account); }
        finally { page.Busy = null; }
        await page.ReloadAsync(); // the signed-in row moves to the top
    }

    /// <summary>The login has expired: the steps to sign in to it again in its launcher.</summary>
    [RelayCommand]
    async Task SignInAsync()
    {
        await Shell.AddAccountAsync(Account.Source);
        await page.ReloadAsync();
    }

    // ---- rename in place ----

    [ObservableProperty] public partial bool IsEditing { get; set; }
    [ObservableProperty] public partial string EditName { get; set; } = "";

    [RelayCommand]
    void Rename()
    {
        EditName = OwnName;
        IsEditing = true;
    }

    /// <summary>Enter or clicking away. An empty name goes back to the launcher's name.</summary>
    [RelayCommand]
    async Task SaveNameAsync()
    {
        if (!IsEditing) return;
        IsEditing = false;
        var name = EditName.Trim();
        var nickname = name.Length == 0 || name == Account.DisplayName ? null : name;
        if (nickname == (string.IsNullOrWhiteSpace(Account.Nickname) ? null : Account.Nickname)) return;
        await Shell.Db.SetAccountLookAsync(Account.Source, Account.SourceAccountId, nickname, Account.Colour);
        await Shell.RefreshAsync();
        await page.ReloadAsync();
    }

    [RelayCommand]
    void CancelRename() => IsEditing = false;

    // ---- the "⋯" menu ----

    public IReadOnlyList<ColourChoice> Colours => AccountsViewModel.Palette.Select((hex, i) =>
        new ColourChoice(AccountsViewModel.PaletteNames[i], AccountsViewModel.ColourBrush(hex), hex, string.Equals(hex, AccountsViewModel.ColourOf(Account), StringComparison.OrdinalIgnoreCase), SetColourCommand)).ToList();

    [RelayCommand]
    async Task SetColourAsync(string? hex)
    {
        await Shell.Db.SetAccountLookAsync(Account.Source, Account.SourceAccountId, Account.Nickname, hex);
        await Shell.RefreshAsync();
        await page.ReloadAsync();
    }

    [RelayCommand]
    void ShowGames() => Shell.ShowAccountGames(Account);

    [RelayCommand]
    void CreateShortcut() => Shell.CreateAccountShortcut(Account);

    [RelayCommand]
    Task ForgetAsync() => Shell.ForgetAccountAsync(Account); // the page reloads when the account goes, and again on Undo
}

public sealed record ColourChoice(string Name, Brush Brush, string Hex, bool IsCurrent, System.Windows.Input.ICommand Pick);
