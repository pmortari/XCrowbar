using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;

namespace XCrowbar;

public sealed class GameRow(Game game, bool added) : INotifyPropertyChanged
{
    public Game Game => game;
    public bool Available => !added;
    public string Status => added ? "In Steam" : "Available";
    public string Initial => string.IsNullOrEmpty(game.Title) ? "?" : game.Title[..1];
    public BitmapImage? Art { get; } = Images.Load(game.Icon);
    bool selected;
    public bool Selected
    {
        get => selected;
        set { selected = value && Available; PropertyChanged?.Invoke(this, new(nameof(Selected))); }
    }
    public event PropertyChangedEventHandler? PropertyChanged;

}

public sealed class ProfileRow(Profile profile)
{
    public Profile Profile => profile;
    public BitmapImage? Avatar { get; } = Images.Load(profile.AvatarPath);
    public override string ToString() => Profile.Label;
}

static class Images
{
    public static BitmapImage? Load(string? path)
    {
        if (path == null) return null;
        try
        {
            using var input = File.OpenRead(path);
            var image = new BitmapImage();
            image.BeginInit();
            image.StreamSource = input;
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = 96;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception) { return null; }
    }
}

public partial class MainWindow : Window
{
    SteamClient? steam;
    Catalog catalog = new([], []);
    GameRow[] rows = [], visible = [];
    bool busy, valid;
    public MainWindow()
    {
        InitializeComponent();
        Loaded += Refresh;
        Closing += (_, e) => e.Cancel = busy;
    }

    void ShowAbout(object sender, RoutedEventArgs e)
    {
        var about = new AboutWindow { Owner = this };
        about.ShowDialog();
    }

    void SetBusy(bool value, string message)
    {
        busy = value;
        Page.IsEnabled = !value;
        Status.Text = message;
    }

    async void Refresh(object sender, RoutedEventArgs e)
    {
        if (busy) return;
        string? previous = (Profiles.SelectedItem as ProfileRow)?.Profile.Id;
        SetBusy(true, "Scanning installed games and Steam profiles…");
        try
        {
            catalog = await Task.Run(GameScanner.Scan);
            ApplyDetection(await Task.Run(SteamClient.Detect), previous);
        }
        catch (Exception error)
        {
            ShowWarning("Scan failed. " + DisplayError(error));
        }
    }

    void ApplyDetection(SteamDetection result, string? previous)
    {
        if (result.Status != SteamStatus.Ready)
        {
            ShowWarning(result.Status switch
            {
                SteamStatus.NotFound => "Steam was not found on this computer. Install Steam and click Refresh to continue.",
                SteamStatus.Incomplete => "Your Steam installation appears to be incomplete. Verify your installation and click Refresh.",
                SteamStatus.NoProfiles => "No Steam profiles found. Sign in to Steam and click Refresh to continue.",
                _ => "XCrowbar could not read your Steam installation. Check folder permissions and click Refresh."
            });
            return;
        }

        steam = result.Client;
        var profiles = result.Profiles.Select(p => new ProfileRow(p)).ToArray();
        Profiles.ItemsSource = profiles;
        Profiles.SelectedItem = profiles.FirstOrDefault(p => p.Profile.Id == previous) ?? profiles.FirstOrDefault();
        Profiles.IsEnabled = true;
        WarningBanner.Visibility = Visibility.Collapsed;
        WarningText.Text = "";
        SetBusy(false, "");
        LoadProfile();
    }

    void ShowWarning(string message)
    {
        valid = false;
        steam = null;
        Profiles.ItemsSource = null;
        Profiles.IsEnabled = false;
        WarningText.Text = message;
        WarningBanner.Visibility = Visibility.Visible;
        SetBusy(false, "Import unavailable");
        BindRows(null);
    }
    void ProfileChanged(object sender, RoutedEventArgs e)
    {
        if (!busy && IsLoaded) LoadProfile();
    }

    string DisplayError(Exception error)
    {
        string message = error.GetBaseException().Message;
        if (Profiles.SelectedItem is ProfileRow row)
            message = message.Replace($@"\{row.Profile.Id}\", $@"\{row.Profile.MaskedId}\");
        return message;
    }

    void LoadProfile()
    {
        valid = false;
        ShortcutFile? library = null;
        try
        {
            if (Profiles.SelectedItem is not ProfileRow { Profile: var profile })
                throw new InvalidOperationException("Sign in to Steam, then refresh.");
            library = ShortcutFile.Open(profile.FilePath);
            valid = true;
            Status.Text = catalog.Warnings.Count == 0 ? "Ready to import" : catalog.Warnings[0];
        }
        catch (Exception error) { Status.Text = "Import unavailable. " + DisplayError(error); }
        BindRows(library);
    }

    void BindRows(ShortcutFile? library)
    {
        rows = catalog.Games.Select(g => new GameRow(g, library?.Contains(g) == true)).ToArray();
        FilterChanged(this, new());
    }

    void FilterChanged(object sender, RoutedEventArgs e)
    {
        if (List == null) return;
        Hint.Visibility = Search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        visible = rows.Where(r => (Others.IsChecked == true || r.Game.Classified)
            && (HideAdded.IsChecked != true || r.Available)
            && r.Game.Title.Contains(Search.Text.Trim(), StringComparison.CurrentCultureIgnoreCase)).ToArray();
        List.ItemsSource = visible;
        Empty.Text = visible.Length > 0 ? "" : "No matching games. Try another search or show other packaged apps.";
        SelectionChanged(sender, e);
    }

    void ChooseRow(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: GameRow { Available: true } row })
        {
            row.Selected = !row.Selected;
            SelectionChanged(sender, e);
        }
    }

    void ToggleAll(object sender, RoutedEventArgs e)
    {
        foreach (var row in visible.Where(g => g.Available)) row.Selected = All.IsChecked == true;
        SelectionChanged(sender, e);
    }

    void SelectionChanged(object sender, RoutedEventArgs e)
    {
        int count = rows.Count(r => r.Selected);
        Count.Text = $"{count} selected   ·   {visible.Length} shown";
        All.IsEnabled = visible.Any(g => g.Available);
        All.IsChecked = All.IsEnabled && visible.All(r => !r.Available || r.Selected);
        UpdateButton.IsEnabled = valid;
        Finish.IsEnabled = valid && count > 0;
    }

    void Cancel(object sender, RoutedEventArgs e) => Close();

    async void Import(object sender, RoutedEventArgs e) => await SaveShortcuts(false);
    async void UpdateShortcuts(object sender, RoutedEventArgs e) => await SaveShortcuts(true);

    async Task SaveShortcuts(bool update)
    {
        if (busy || !valid || steam == null || Profiles.SelectedItem is not ProfileRow { Profile: var profile }) return;
        var client = steam;
        string action = update ? "Update shortcuts" : "Import";
        string exe = Path.Combine(AppContext.BaseDirectory, "XCrowbar.exe");
        var selected = rows.Where(r => r.Selected).Select(r => r.Game).ToArray();
        try
        {
            ShortcutFile.ValidatePath(exe);
            string[] names;
            if (update)
            {
                var library = ShortcutFile.Open(profile.FilePath);
                names = library.PendingUpdates(exe).Select(e => e.Name).ToArray();
                if (names.Length == 0)
                {
                    MessageBox.Show(this, "No XCrowbar shortcuts need a path update in this profile.",
                        action, MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }
            }
            else
            {
                if (selected.Length == 0) return;
                names = selected.Select(g => g.Title).ToArray();
            }
            bool restart = client.Running;
            string titles = string.Join("\n", names.Take(8).Select(n => "• " + n));
            if (names.Length > 8) titles += $"\n… and {names.Length - 8} more";
            string notice = restart
                ? "Steam will close temporarily and reopen automatically. Downloads may pause. Close any running Steam games first."
                : "Steam is closed and will stay closed.";
            string question = update
                ? $"Update {names.Length} shortcut(s) in Steam profile {profile.Label}?\n\nThis updates all outdated XCrowbar shortcuts in this profile, regardless of selection. Existing shortcut IDs will be kept.\n\nNew target:\n{exe}"
                : $"Add {names.Length} shortcut(s) to Steam profile {profile.Label}?";
            if (MessageBox.Show(this, $"{question}\n\n{titles}\n\n{notice}\n\nKeep this build folder in place. Steam uses it to launch your games.",
                action, MessageBoxButton.OKCancel, MessageBoxImage.Information, MessageBoxResult.Cancel) != MessageBoxResult.OK) return;

            SetBusy(true, restart ? "Waiting for Steam to close, then updating shortcuts…" : "Updating shortcuts…");
            string backups = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "XCrowbar", "Backups");
            var result = await Task.Run(() => update
                ? Importer.UpdatePaths(client, profile, exe, restart, backups)
                : Importer.Run(client, profile, selected, exe, restart, backups));
            string message = update ? $"Updated {result.Changed} shortcut(s)." : $"Added {result.Changed} shortcut(s).";
            if (result.Backup != null) message += "\n\nBackup saved to\n%LOCALAPPDATA%\\XCrowbar\\Backups\\" + profile.MaskedId + "\\" + Path.GetFileName(result.Backup);
            if (result.RestartWarning != null) message += "\n\n" + result.RestartWarning;
            MessageBox.Show(this, message, action, MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception error)
        {
            string recovery = busy ? "\n\nIf Steam is closed, reopen it manually." : "";
            MessageBox.Show(this, DisplayError(error) + recovery, action, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            if (busy) { SetBusy(false, ""); LoadProfile(); }
        }
    }
}