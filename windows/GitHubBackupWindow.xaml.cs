using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using xRepoNotes.Services;

namespace xRepoNotes;

public partial class GitHubBackupWindow : Window
{
    private readonly Database _db;
    private bool _suppressTokenEvents;
    private string _signedInUser = "";

    private sealed record IntervalOption(int Hours, string Label)
    {
        public override string ToString() => Label;
    }

    public GitHubBackupWindow(Database db)
    {
        InitializeComponent();
        Native.Attach(this, cloakUntilRendered: false);
        _db = db;

        PopulateIntervals();
        LoadState();

        SourceInitialized += (_, _) => FitToVisibleWorkArea();
        Loaded += (_, _) => FitToVisibleWorkArea();
    }

    private void PopulateIntervals()
    {
        var items = new List<IntervalOption>(GitHubBackupService.MaxIntervalHours);
        for (int h = GitHubBackupService.MinIntervalHours; h <= GitHubBackupService.MaxIntervalHours; h++)
        {
            var label = h switch
            {
                1 => "Every 1 hour (Default)",
                24 => "Every 24 hours (Daily)",
                _ => $"Every {h} hours"
            };
            items.Add(new IntervalOption(h, label));
        }
        IntervalCombo.ItemsSource = items;
    }

    private void LoadState()
    {
        var status = GitHubBackupService.GetStatus(_db);
        _signedInUser = status.Username;

        var savedToken = _db.GetSecret(GitHubBackupService.TokenSecretKey);
        _suppressTokenEvents = true;
        TokenBox.Password = savedToken;
        TokenTextBox.Text = savedToken;
        _suppressTokenEvents = false;

        RepoNameBox.Text = status.RepoName;
        EnableAutoCheck.IsChecked = status.IsEnabled;

        if (IntervalCombo.ItemsSource is List<IntervalOption> options)
        {
            var match = options.FirstOrDefault(o => o.Hours == status.IntervalHours) ?? options[0];
            IntervalCombo.SelectedItem = match;
        }

        RefreshAuthUi(status);
        RefreshRepoPreview();
        RefreshStatusReadout(status);
    }

    private void FitToVisibleWorkArea()
    {
        var area = SystemParameters.WorkArea;
        if (area.Width <= 0 || area.Height <= 0) return;

        Width = Math.Min(640, Math.Max(MinWidth, area.Width * 0.85));
        Height = Math.Min(560, Math.Max(MinHeight, area.Height * 0.85));
        if (Width > area.Width - 16) Width = Math.Max(320, area.Width - 16);
        if (Height > area.Height - 16) Height = Math.Max(320, area.Height - 16);
        MinWidth = Math.Min(540, Width);
        MinHeight = Math.Min(480, Height);

        double left = area.Left + (area.Width - Width) / 2;
        double top = area.Top + (area.Height - Height) / 2;

        if (Owner is { IsVisible: true, WindowState: not WindowState.Maximized } owner)
        {
            left = owner.Left + (owner.ActualWidth - Width) / 2;
            top = owner.Top + (owner.ActualHeight - Height) / 2;
        }

        Left = Math.Max(area.Left, Math.Min(left, area.Right - Width));
        Top = Math.Max(area.Top, Math.Min(top, area.Bottom - Height));
    }

    private void RefreshAuthUi(GitHubBackupService.BackupStatusSnapshot status)
    {
        if (status.IsSignedIn)
        {
            AuthBadgeText.Text = $"● SIGNED IN (@{status.Username})";
            AuthBadgeText.Foreground = new SolidColorBrush(Color.FromRgb(0x4E, 0xCA, 0x81));
            AuthBadgeBorder.Background = new SolidColorBrush(Color.FromArgb(0x33, 0x4E, 0xCA, 0x81));
            SignedInHint.Text = $"Signed in as @{status.Username}. Your token is stored encrypted locally. Paste a new token and click Sign In to rotate it.";
            SignOutBtn.IsEnabled = true;
            BackupNowBtn.IsEnabled = true;
        }
        else
        {
            AuthBadgeText.Text = "● NOT SIGNED IN";
            AuthBadgeText.Foreground = new SolidColorBrush(Color.FromRgb(0x8B, 0x94, 0x9E));
            AuthBadgeBorder.Background = new SolidColorBrush(Color.FromArgb(0x22, 0x8B, 0x94, 0x9E));
            SignedInHint.Text = "Sign in with a GitHub Personal Access Token (classic token with 'repo' scope, or fine-grained token with repository administration & contents read/write). Stored encrypted locally.";
            SignOutBtn.IsEnabled = false;
            BackupNowBtn.IsEnabled = false;
        }
    }

    private void RefreshRepoPreview()
    {
        var repo = GitHubBackupService.SanitizeRepoName(RepoNameBox.Text);
        var owner = string.IsNullOrWhiteSpace(_signedInUser) ? "<your-username>" : _signedInUser;
        RepoPreviewText.Text = $"Target: https://github.com/{owner}/{repo}  (Private • One-way backup)";
    }

    private void RefreshStatusReadout(GitHubBackupService.BackupStatusSnapshot status)
    {
        StatusLineText.Text = string.IsNullOrWhiteSpace(status.LastStatus)
            ? (status.IsSignedIn ? "Status: Ready to back up" : "Status: Sign in to GitHub to enable backups")
            : $"Status: {status.LastStatus}";

        var lastCheck = status.LastCheckUtc is DateTimeOffset lc ? lc.ToLocalTime().ToString("g") : "Never";
        var lastPush = status.LastPushUtc is DateTimeOffset lp ? lp.ToLocalTime().ToString("g") : "Never";
        TimingLineText.Text = $"Last check: {lastCheck}  •  Last backup push: {lastPush}";
    }

    private string GetCurrentTokenInput() =>
        (TokenTextBox.Visibility == Visibility.Visible ? TokenTextBox.Text : TokenBox.Password).Trim();

    private void TokenBox_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (_suppressTokenEvents) return;
        if (TokenTextBox.Visibility != Visibility.Visible)
        {
            _suppressTokenEvents = true;
            TokenTextBox.Text = TokenBox.Password;
            _suppressTokenEvents = false;
        }
    }

    private void TokenTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressTokenEvents) return;
        if (TokenBox.Visibility != Visibility.Visible)
        {
            _suppressTokenEvents = true;
            TokenBox.Password = TokenTextBox.Text;
            _suppressTokenEvents = false;
        }
    }

    private void ToggleToken_Click(object sender, RoutedEventArgs e)
    {
        if (TokenTextBox.Visibility == Visibility.Visible)
        {
            _suppressTokenEvents = true;
            TokenBox.Password = TokenTextBox.Text;
            _suppressTokenEvents = false;
            TokenTextBox.Visibility = Visibility.Collapsed;
            TokenBox.Visibility = Visibility.Visible;
            ToggleTokenBtn.Content = "👁 Show";
            TokenBox.Focus();
        }
        else
        {
            _suppressTokenEvents = true;
            TokenTextBox.Text = TokenBox.Password;
            _suppressTokenEvents = false;
            TokenBox.Visibility = Visibility.Collapsed;
            TokenTextBox.Visibility = Visibility.Visible;
            ToggleTokenBtn.Content = "🙈 Hide";
            TokenTextBox.Focus();
        }
    }

    private void RepoNameBox_TextChanged(object sender, TextChangedEventArgs e) => RefreshRepoPreview();

    private void OpenTokenPage_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "https://github.com/settings/tokens/new?scopes=repo&description=xRepoNotes%20Private%20Backup",
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            DarkDialog.Show(this, "Could not open browser", ex.Message);
        }
    }

    private async void SignIn_Click(object sender, RoutedEventArgs e)
    {
        var token = GetCurrentTokenInput();
        if (string.IsNullOrWhiteSpace(token))
        {
            DarkDialog.Show(this, "Token required", "Paste your GitHub Personal Access Token first, or click 'Get Token on GitHub' to create one.");
            return;
        }

        SignInBtn.IsEnabled = false;
        SignInBtn.Content = "Signing in…";
        try
        {
            var account = await GitHubBackupService.SignInAsync(_db, token);
            _signedInUser = account.Login;

            // Default to enabling automatic backup on first sign-in.
            if (EnableAutoCheck.IsChecked != true)
                EnableAutoCheck.IsChecked = true;

            SaveCurrentConfig();
            var status = GitHubBackupService.GetStatus(_db);
            RefreshAuthUi(status);
            RefreshRepoPreview();
            RefreshStatusReadout(status);

            DarkDialog.Show(this, "Signed in to GitHub",
                $"Successfully signed in as @{account.Login}.\n\nYour notes will back up one-way to the PRIVATE repository '{account.Login}/{status.RepoName}'.");
        }
        catch (Exception ex)
        {
            DarkDialog.Show(this, "GitHub Sign-In Failed", ex.Message);
        }
        finally
        {
            SignInBtn.IsEnabled = true;
            SignInBtn.Content = "Sign In to GitHub";
        }
    }

    private void SignOut_Click(object sender, RoutedEventArgs e)
    {
        if (!DarkDialog.Show(this, "Sign out of GitHub?",
            "This removes your saved GitHub token from xRepoNotes and disables automatic GitHub backups. Your existing private backup repository on GitHub will not be deleted.",
            "Sign Out", "Cancel"))
            return;

        GitHubBackupService.SignOut(_db);
        _signedInUser = "";
        _suppressTokenEvents = true;
        TokenBox.Clear();
        TokenTextBox.Clear();
        _suppressTokenEvents = false;
        EnableAutoCheck.IsChecked = false;

        var status = GitHubBackupService.GetStatus(_db);
        RefreshAuthUi(status);
        RefreshRepoPreview();
        RefreshStatusReadout(status);
    }

    private bool SaveCurrentConfig()
    {
        var repo = GitHubBackupService.SanitizeRepoName(RepoNameBox.Text);
        if (!GitHubBackupService.IsValidRepoName(repo))
        {
            DarkDialog.Show(this, "Invalid repository name", "Repository name may only contain letters, numbers, '.', '-', and '_'.");
            return false;
        }

        var hours = (IntervalCombo.SelectedItem as IntervalOption)?.Hours ?? GitHubBackupService.DefaultIntervalHours;
        var enabled = EnableAutoCheck.IsChecked == true;
        GitHubBackupService.SaveConfiguration(_db, enabled, repo, hours);
        return true;
    }

    private async void BackupNow_Click(object sender, RoutedEventArgs e)
    {
        if (!SaveCurrentConfig()) return;

        BackupNowBtn.IsEnabled = false;
        BackupNowBtn.Content = "Backing up…";
        StatusLineText.Text = "Status: Checking local backup and pushing to private GitHub repo…";
        try
        {
            var result = await GitHubBackupService.RunBackupAsync(_db, manual: true);
            var status = GitHubBackupService.GetStatus(_db);
            RefreshStatusReadout(status);

            DarkDialog.Show(this,
                result.Success ? "GitHub Backup Complete" : "GitHub Backup Failed",
                result.Message);
        }
        finally
        {
            var status = GitHubBackupService.GetStatus(_db);
            BackupNowBtn.IsEnabled = status.IsSignedIn;
            BackupNowBtn.Content = "Back Up Now";
        }
    }

    private void SaveClose_Click(object sender, RoutedEventArgs e)
    {
        if (!SaveCurrentConfig()) return;
        DialogResult = true;
    }
}
