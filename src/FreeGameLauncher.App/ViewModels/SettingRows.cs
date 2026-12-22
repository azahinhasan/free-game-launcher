using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace FreeGameLauncher.App.ViewModels;

/// <summary>One row of Settings. Each type of row has its own DataTemplate.</summary>
public abstract partial class SettingRow(string key, string label, string? help, Func<bool>? needs) : ObservableObject
{
    public string Key { get; } = key;
    public string Label { get; } = label;
    [ObservableProperty] public partial string? Help { get; set; } = help;

    /// <summary>A setting that depends on another is faded and disabled, not hidden.</summary>
    public bool IsEnabled => needs?.Invoke() ?? true;

    /// <summary>Re-reads the value and whether the row is enabled, after any change.</summary>
    public virtual void Refresh() => OnPropertyChanged(nameof(IsEnabled));
}

public sealed class ToggleRow(string key, string label, Func<bool> get, Action<bool> set, string? help = null, Func<bool>? needs = null)
    : SettingRow(key, label, help, needs)
{
    public bool Value { get => get(); set { if (value != get()) set(value); OnPropertyChanged(); } }
    public override void Refresh() { base.Refresh(); OnPropertyChanged(nameof(Value)); }
}

public sealed class ChoiceRow(string key, string label, Func<IReadOnlyList<Choice>> options, Func<object?> get, Action<object?> set, string? help = null, Func<bool>? needs = null)
    : SettingRow(key, label, help, needs)
{
    public IReadOnlyList<Choice> Options => options();

    public Choice? Value
    {
        get => Options.FirstOrDefault(o => Equals(o.Value, get())) ?? Options.FirstOrDefault();
        set { if (value is not null && !Equals(value.Value, get())) set(value.Value); OnPropertyChanged(); }
    }

    public override void Refresh() { base.Refresh(); OnPropertyChanged(nameof(Options)); OnPropertyChanged(nameof(Value)); }
}

/// <summary>One or two buttons. Danger rows use the red text.</summary>
public sealed class ButtonRow(string key, string label, string? help, DialogButton first, DialogButton? second = null, Func<bool>? needs = null)
    : SettingRow(key, label, help, needs)
{
    public DialogButton First { get; } = first;
    public DialogButton? Second { get; } = second;
    public IRelayCommand Press { get; } = new RelayCommand<DialogButton>(b => b?.Run?.Invoke());
}

/// <summary>A row in a list inside a setting (a folder, a removed game, a launcher, an account).</summary>
public sealed partial class ListItem : ObservableObject
{
    public required string Title { get; init; }
    [ObservableProperty] public partial string? Detail { get; set; }
    /// <summary>Colour dot for accounts; null for none.</summary>
    public string? Dot { get; init; }
    public IReadOnlyList<DialogButton> Buttons { get; init; } = [];
    /// <summary>For launchers: the on/off switch. Null hides it.</summary>
    public Func<bool>? GetOn { get; init; }
    public Action<bool>? SetOn { get; init; }
    public bool HasSwitch => GetOn is not null;
    public bool On { get => GetOn?.Invoke() ?? false; set { SetOn?.Invoke(value); OnPropertyChanged(); } }
    public IRelayCommand Press { get; } = new RelayCommand<DialogButton>(b => b?.Run?.Invoke());
}

/// <summary>A list with an optional button at the top right and below (folders, removed games, launchers, accounts).</summary>
public sealed class ListRow(string key, string label, string? help, string empty, DialogButton? headerButton = null, DialogButton? footerButton = null, Func<bool>? needs = null)
    : SettingRow(key, label, help, needs)
{
    public ObservableCollection<ListItem> Items { get; } = [];
    public string Empty { get; } = empty;
    public DialogButton? HeaderButton { get; } = headerButton;
    public DialogButton? FooterButton { get; } = footerButton;
    public IRelayCommand Press { get; } = new RelayCommand<DialogButton>(b => b?.Run?.Invoke());
}

/// <summary>A section of Settings: the list on the left, its rows on the right.</summary>
public sealed partial class SettingsSection(string id, string title, IReadOnlyList<SettingRow> rows, object? page = null) : ObservableObject
{
    public string Id { get; } = id;
    public string Title { get; } = title;
    public IReadOnlyList<SettingRow> Rows { get; } = rows;
    /// <summary>Not null: the section shows this page (Accounts) in place of its rows.</summary>
    public object? Page { get; } = page;
    [ObservableProperty] public partial bool IsChecked { get; set; }
}
