using System.Windows;
using FreeGameLauncher.App.Services;
using FreeGameLauncher.App.ViewModels;
using FreeGameLauncher.Core;
using FreeGameLauncher.Core.Data;
using FreeGameLauncher.Core.Steam;
using FreeGameLauncher.Core.Sync;
using Microsoft.Extensions.DependencyInjection;

namespace FreeGameLauncher.App.Views;

/// <summary>First run: detect launchers, show accounts, sync.</summary>
public partial class FirstRunWindow : Window
{
    sealed class Row
    {
        public required string Id { get; init; }
        public required string Name { get; init; }
        public required bool Detected { get; init; }
        public required string Status { get; init; }
        public bool Enabled { get; set; }
    }

    readonly IServiceProvider sp;
    List<Row> rows = [];

    FirstRunWindow(IServiceProvider sp)
    {
        this.sp = sp;
        InitializeComponent();
        Loaded += async (_, _) => await LoadAsync();
    }

    public static void Show(Window? owner, IServiceProvider sp) => new FirstRunWindow(sp) { Owner = owner }.ShowDialog();

    async Task LoadAsync()
    {
        var sync = sp.GetRequiredService<SyncEngine>();
        foreach (var s in sync.AllSources())
        {
            var st = await s.DetectAsync(default);
            rows.Add(new Row { Id = s.Id, Name = SourceIds.DisplayName(s.Id), Detected = st.Installed, Enabled = st.Installed, Status = st.Installed ? "found" : "not found" });
        }
        SourcesList.ItemsSource = rows;
        var steam = sync.Steam;
        var accounts = SteamAccounts.Read(steam.LoginUsersFile);
        AccountsText.Text = accounts.Count == 0
            ? "None yet."
            : string.Join("\n", accounts.Select(a => $"{a.PersonaName} ({a.AccountName}){(a.AccountId == steam.ActiveAccountId ? "  ● active" : "")}"));
    }

    void SaveChoices()
    {
        var settings = sp.GetRequiredService<SettingsService>();
        // Only remember a choice the user could make: an undetected launcher stays automatic, so installing it later works.
        foreach (var r in rows) settings.Current.Source(r.Id).Enabled = r.Detected ? r.Enabled : null;
        settings.Save();
    }

    async void Sync_Click(object sender, RoutedEventArgs e)
    {
        SaveChoices();
        SyncButton.IsEnabled = false;
        ResultText.Text = "Syncing...";
        var vm = sp.GetRequiredService<MainViewModel>();
        await vm.SyncNowAsync();
        ResultText.Text = vm.Status + "\nPress Done to see your library.";
        SyncButton.IsEnabled = true;
    }

    void Done_Click(object sender, RoutedEventArgs e) => SaveChoices();
}
