using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using xRepoNotes.Services;

namespace xRepoNotes;

public partial class SettingsWindow : Window
{
    private readonly Database _db;
    private bool _clearKey;
    private bool _isKeyModified;
    private bool _suppressKeyEvents;
    private string _savedKey = "";
    private bool _clearNotesApiKey;
    private bool _isRetentionModified;
    private bool _suppressRetentionEvents;

    private enum KeyStatus { NotSet, Saved, UnsavedChanges, Cleared }

    public SettingsWindow(Database db)
    {
        InitializeComponent();
        Native.Attach(this, cloakUntilRendered: false);
        _db = db;

        RootBox.Text = db.GetSetting("root");
        NotesApiUrlBox.Text = db.GetSetting("notes_api_url");
        NotesApiKeyBox.Password = db.GetSecret("notes_api_key");
        _suppressRetentionEvents = true;
        var cachedDays = db.GetCachedRecycleBinRetentionDays();
        RecycleBinRetentionBox.Text = cachedDays.ToString(System.Globalization.CultureInfo.InvariantCulture);
        UpdateRetentionHint(cachedDays, fromServer: false);
        _suppressRetentionEvents = false;
        UrlBox.Text = db.GetSetting("ai_url");

        var model = db.GetSetting("ai_model");
        if (string.IsNullOrWhiteSpace(model)) model = db.GetSetting("model");
        ModelBox.Text = model;


        _suppressKeyEvents = true;
        _savedKey = db.GetSecret("ai_key");
        if (_savedKey.Length == 0) _savedKey = db.GetSecret("gemini");
        if (_savedKey.Length > 0)
        {
            KeyBox.Password = _savedKey;
            KeyTextBox.Text = _savedKey;
            SetKeyBadge(KeyStatus.Saved);
        }
        else
        {
            SetKeyBadge(KeyStatus.NotSet);
        }
        _suppressKeyEvents = false;
        RefreshGitHubBackupSummary();

        SourceInitialized += (_, _) => FitToVisibleWorkArea();
        Loaded += async (_, _) =>
        {
            FitToVisibleWorkArea();
            await LoadServerRecycleRetentionAsync();
            await AutoFetchModelsAsync();
        };
    }

    private void FitToVisibleWorkArea()
    {
        var area = SystemParameters.WorkArea;
        if (area.Width <= 0 || area.Height <= 0) return;

        // Keep the settings window within the usable desktop (excluding taskbar)
        // even when the owner is maximized or positioned near a screen edge.
        Width = Math.Min(920, Math.Max(MinWidth, area.Width * 0.90));
        Height = Math.Min(580, Math.Max(MinHeight, area.Height * 0.90));
        if (Width > area.Width - 16) Width = Math.Max(320, area.Width - 16);
        if (Height > area.Height - 16) Height = Math.Max(320, area.Height - 16);
        MinWidth = Math.Min(680, Width);
        MinHeight = Math.Min(500, Height);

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

    private void SetKeyBadge(KeyStatus status)
    {
        switch (status)
        {
            case KeyStatus.Saved:
                KeyStatusBadge.Text = "● SAVED";
                KeyStatusBadge.Foreground = new SolidColorBrush(Color.FromRgb(0x4E, 0xCA, 0x81));
                KeyStatusBadgeBorder.Background = new SolidColorBrush(Color.FromArgb(0x33, 0x4E, 0xCA, 0x81));
                KeyHint.Text = "Your API key is saved and stored encrypted. Leave as is, or paste a new one to replace it.";
                break;
            case KeyStatus.UnsavedChanges:
                KeyStatusBadge.Text = "● UNSAVED";
                KeyStatusBadge.Foreground = new SolidColorBrush(Color.FromRgb(0xE3, 0xB3, 0x41));
                KeyStatusBadgeBorder.Background = new SolidColorBrush(Color.FromArgb(0x33, 0xE3, 0xB3, 0x41));
                KeyHint.Text = "Click Save to apply your new API key.";
                break;
            case KeyStatus.Cleared:
                KeyStatusBadge.Text = "● CLEARED";
                KeyStatusBadge.Foreground = new SolidColorBrush(Color.FromRgb(0xE5, 0x53, 0x4B));
                KeyStatusBadgeBorder.Background = new SolidColorBrush(Color.FromArgb(0x33, 0xE5, 0x53, 0x4B));
                KeyHint.Text = "The saved key will be removed when you click Save.";
                break;
            default:
                KeyStatusBadge.Text = "● NOT SET";
                KeyStatusBadge.Foreground = new SolidColorBrush(Color.FromRgb(0x8B, 0x94, 0x9E));
                KeyStatusBadgeBorder.Background = new SolidColorBrush(Color.FromArgb(0x22, 0x8B, 0x94, 0x9E));
                KeyHint.Text = "Required for cloud services (Gemini) or authenticated servers (xAssistant). Stored encrypted.";
                break;
        }
    }

    private void KeyBox_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (_suppressKeyEvents) return;
        _isKeyModified = true;
        _clearKey = false;
        if (KeyTextBox.Visibility != Visibility.Visible)
        {
            _suppressKeyEvents = true;
            KeyTextBox.Text = KeyBox.Password;
            _suppressKeyEvents = false;
        }
        SetKeyBadge(string.IsNullOrWhiteSpace(KeyBox.Password) ? KeyStatus.NotSet : KeyStatus.UnsavedChanges);
    }

    private void KeyTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressKeyEvents) return;
        _isKeyModified = true;
        _clearKey = false;
        if (KeyBox.Visibility != Visibility.Visible)
        {
            _suppressKeyEvents = true;
            KeyBox.Password = KeyTextBox.Text;
            _suppressKeyEvents = false;
        }
        SetKeyBadge(string.IsNullOrWhiteSpace(KeyTextBox.Text) ? KeyStatus.NotSet : KeyStatus.UnsavedChanges);
    }

    private void ToggleKey_Click(object sender, RoutedEventArgs e)
    {
        if (KeyTextBox.Visibility == Visibility.Visible)
        {
            _suppressKeyEvents = true;
            KeyBox.Password = KeyTextBox.Text;
            _suppressKeyEvents = false;
            KeyTextBox.Visibility = Visibility.Collapsed;
            KeyBox.Visibility = Visibility.Visible;
            ToggleKeyBtn.Content = "👁 Show";
            KeyBox.Focus();
        }
        else
        {
            _suppressKeyEvents = true;
            KeyTextBox.Text = KeyBox.Password;
            _suppressKeyEvents = false;
            KeyBox.Visibility = Visibility.Collapsed;
            KeyTextBox.Visibility = Visibility.Visible;
            ToggleKeyBtn.Content = "🙈 Hide";
            KeyTextBox.Focus();
        }
    }

    private void ModelBox_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (ModelBox.SelectedItem is string selected && !string.IsNullOrWhiteSpace(selected))
        {
            ModelBox.Text = selected;
        }
    }

    private string GetEffectiveApiKey()
    {
        var current = (KeyTextBox.Visibility == Visibility.Visible ? KeyTextBox.Text : KeyBox.Password).Trim();
        return !string.IsNullOrWhiteSpace(current) ? current : _savedKey;
    }

    private async Task AutoFetchModelsAsync()
    {
        var url = UrlBox.Text.Trim();
        var key = GetEffectiveApiKey();
        if (string.IsNullOrWhiteSpace(url) && string.IsNullOrWhiteSpace(key)) return;

        try
        {
            var models = await AiFormatter.FetchModelsAsync(url, key);
            if (models.Count > 0)
            {
                var current = (ModelBox.SelectedItem as string ?? ModelBox.Text).Trim();
                ModelBox.ItemsSource = models;
                var match = models.FirstOrDefault(m => string.Equals(m, current, StringComparison.OrdinalIgnoreCase));
                if (match != null)
                {
                    ModelBox.SelectedItem = match;
                    ModelBox.Text = match;
                }
                else if (!string.IsNullOrWhiteSpace(current))
                {
                    ModelBox.Text = current;
                }
                else
                {
                    ModelBox.SelectedIndex = 0;
                }
            }
        }
        catch { }
    }

    private async void FetchModels_Click(object sender, RoutedEventArgs e)
    {
        FetchModelsBtn.IsEnabled = false;
        FetchModelsBtn.Content = "Fetching…";
        StatusText.Visibility = Visibility.Collapsed;
        try
        {
            var url = UrlBox.Text.Trim();
            var key = GetEffectiveApiKey();
            var models = await AiFormatter.FetchModelsAsync(url, key);

            if (models.Count > 0)
            {
                var current = (ModelBox.SelectedItem as string ?? ModelBox.Text).Trim();
                ModelBox.ItemsSource = models;
                var match = models.FirstOrDefault(m => string.Equals(m, current, StringComparison.OrdinalIgnoreCase));
                if (match != null)
                {
                    ModelBox.SelectedItem = match;
                    ModelBox.Text = match;
                }
                else
                {
                    ModelBox.SelectedIndex = 0;
                }
                DarkDialog.Show(this, "Models Found", $"Successfully retrieved {models.Count} model(s) from the server:\n\n" + string.Join("\n", models.Select(m => $" • {m}")));
            }
            else
            {
                DarkDialog.Show(this, "No Models Found", "Could not retrieve models list from the server. Check your Server URL or API key.");
            }
        }
        catch (Exception ex)
        {
            DarkDialog.Show(this, "Error Fetching Models", ex.Message);
        }
        finally
        {
            FetchModelsBtn.IsEnabled = true;
            FetchModelsBtn.Content = "🔍 Fetch models";
        }
    }

    private async void TestConnection_Click(object sender, RoutedEventArgs e)
    {
        TestConnBtn.IsEnabled = false;
        TestConnBtn.Content = "Testing…";
        try
        {
            var url = UrlBox.Text.Trim();
            var key = GetEffectiveApiKey();
            var model = (ModelBox.SelectedItem as string ?? ModelBox.Text).Trim();

            var (success, message, models) = await AiFormatter.TestConnectionAsync(url, key, model);

            if (models.Count > 0)
            {
                var current = (ModelBox.SelectedItem as string ?? ModelBox.Text).Trim();
                ModelBox.ItemsSource = models;
                var match = models.FirstOrDefault(m => string.Equals(m, current, StringComparison.OrdinalIgnoreCase));
                if (match != null)
                {
                    ModelBox.SelectedItem = match;
                    ModelBox.Text = match;
                }
                else if (!string.IsNullOrWhiteSpace(current))
                {
                    ModelBox.Text = current;
                }
                else
                {
                    ModelBox.SelectedIndex = 0;
                }
            }

            DarkDialog.Show(this, success ? "Connection Successful" : "Connection Failed", message);
        }
        catch (Exception ex)
        {
            DarkDialog.Show(this, "Test Connection Error", ex.Message);
        }
        finally
        {
            TestConnBtn.IsEnabled = true;
            TestConnBtn.Content = "⚡ Test connection";
        }
    }

    private void ClearNotesApiKey_Click(object sender, RoutedEventArgs e)
    {
        NotesApiKeyBox.Clear();
        _clearNotesApiKey = true;
    }

    private void RecycleBinRetentionBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressRetentionEvents) return;
        _isRetentionModified = true;
        if (int.TryParse(RecycleBinRetentionBox.Text.Trim(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var days) &&
            days >= 0 && days <= 36500)
        {
            UpdateRetentionHint(days, fromServer: false);
        }
        else
        {
            RecycleBinRetentionHint.Text = "Enter a whole number from 0 (indefinite) to 36500";
        }
    }

    private void RetentionPreset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string tag)
        {
            RecycleBinRetentionBox.Text = tag;
            RecycleBinRetentionBox.Focus();
            RecycleBinRetentionBox.CaretIndex = RecycleBinRetentionBox.Text.Length;
        }
    }

    private void UpdateRetentionHint(int days, bool fromServer)
    {
        var label = days == 0 ? "Kept indefinitely" : $"Auto-deleted after {days} day{(days == 1 ? "" : "s")}";
        RecycleBinRetentionHint.Text = fromServer ? $"{label} (synced from Server)" : label;
    }

    private async Task LoadServerRecycleRetentionAsync()
    {
        var url = NotesApiUrlBox.Text.Trim();
        var key = NotesApiKeyBox.Password.Trim();
        if (string.IsNullOrWhiteSpace(url) || string.IsNullOrWhiteSpace(key)) return;

        try
        {
            using var client = new NotesApiClient(url, key);
            var settings = await client.GetServerSettingsAsync();
            var days = Math.Max(0, settings.RecycleBinRetentionDays);
            _db.SetSetting(Database.RecycleBinRetentionSettingKey, days.ToString(System.Globalization.CultureInfo.InvariantCulture));

            if (!_isRetentionModified)
            {
                _suppressRetentionEvents = true;
                RecycleBinRetentionBox.Text = days.ToString(System.Globalization.CultureInfo.InvariantCulture);
                UpdateRetentionHint(days, fromServer: true);
                _suppressRetentionEvents = false;
            }
        }
        catch { }
    }

    private async void TestNotesApi_Click(object sender, RoutedEventArgs e)
    {
        var btn = sender as Button;
        if (btn != null) btn.IsEnabled = false;
        try
        {
            var url = NotesApiUrlBox.Text.Trim();
            var key = NotesApiKeyBox.Password.Trim();
            if (url.Length == 0 || key.Length == 0)
            {
                DarkDialog.Show(this, "Database settings missing", "Enter the Notes API URL and API key first.");
                return;
            }

            using var client = new NotesApiClient(url, key);
            var notes = await client.GetNotesAsync();
            DarkDialog.Show(this, "Database connection successful", $"Connected to the central database. {notes.Count} notes found.");
        }
        catch (Exception ex)
        {
            DarkDialog.Show(this, "Database connection failed", ex.Message);
        }
        finally
        {
            if (btn != null) btn.IsEnabled = true;
        }
    }

    private void RefreshGitHubBackupSummary()
    {
        var status = GitHubBackupService.GetStatus(_db);
        if (status.IsSignedIn && status.IsEnabled)
        {
            GitHubStatusBadge.Text = $"● ACTIVE (@{status.Username})";
            GitHubStatusBadge.Foreground = new SolidColorBrush(Color.FromRgb(0x4E, 0xCA, 0x81));
            GitHubStatusBadgeBorder.Background = new SolidColorBrush(Color.FromArgb(0x33, 0x4E, 0xCA, 0x81));
            var cadence = status.IntervalHours == 1 ? "hourly" : status.IntervalHours == 24 ? "daily (every 24h)" : $"every {status.IntervalHours} hours";
            var lastPush = status.LastPushUtc is DateTimeOffset lp ? $" • Last push: {lp.ToLocalTime():g}" : "";
            GitHubSummaryText.Text = $"Private repo: {status.Username}/{status.RepoName} • Checks {cadence} (one-way backup only){lastPush}";
        }
        else if (status.IsSignedIn)
        {
            GitHubStatusBadge.Text = $"● PAUSED (@{status.Username})";
            GitHubStatusBadge.Foreground = new SolidColorBrush(Color.FromRgb(0xE3, 0xB3, 0x41));
            GitHubStatusBadgeBorder.Background = new SolidColorBrush(Color.FromArgb(0x33, 0xE3, 0xB3, 0x41));
            GitHubSummaryText.Text = $"Signed in as @{status.Username} ({status.RepoName}, private), but automatic backup is paused.";
        }
        else
        {
            GitHubStatusBadge.Text = "● NOT CONFIGURED";
            GitHubStatusBadge.Foreground = new SolidColorBrush(Color.FromRgb(0x8B, 0x94, 0x9E));
            GitHubStatusBadgeBorder.Background = new SolidColorBrush(Color.FromArgb(0x22, 0x8B, 0x94, 0x9E));
            GitHubSummaryText.Text = "Back up %LOCALAPPDATA%\\xRepoNotes\\Backups one-way to a single PRIVATE GitHub repository on an hourly to daily schedule.";
        }
    }

    private void GitHubBackup_Click(object sender, RoutedEventArgs e)
    {
        var modal = new GitHubBackupWindow(_db) { Owner = this };
        modal.ShowDialog();
        RefreshGitHubBackupSummary();
    }

    private async void ExportBackup_Click(object sender, RoutedEventArgs e)
    {
        var savePicker = new SaveFileDialog
        {
            Title = "Save local notes backup",
            Filter = "SQLite Backup Database (*.db)|*.db|Zip Archive (*.zip)|*.zip|All files (*.*)|*.*",
            FileName = $"xRepoNotes_Backup_{DateTime.Now:yyyy-MM-dd}.db"
        };
        if (savePicker.ShowDialog(this) != true) return;

        var button = sender as Button;
        if (button != null)
        {
            button.IsEnabled = false;
            button.Content = "Exporting…";
        }
        try
        {
            var path = savePicker.FileName;
            var count = await Task.Run(() => Database.ExportLocalBackup(path));
            DarkDialog.Show(this, "Export complete", $"Successfully exported local notes backup containing {count:N0} note(s) to:\n\n{path}");
        }
        catch (Exception ex)
        {
            DarkDialog.Show(this, "Export failed", ex.Message);
        }
        finally
        {
            if (button != null)
            {
                button.IsEnabled = true;
                button.Content = "Export local backup…";
            }
        }
    }

    private async void ImportBackup_Click(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog
        {
            Title = "Select your xRepoNotes database backup",
            Filter = "SQLite database (notes.db)|notes.db|SQLite database files (*.db;*.sqlite;*.sqlite3)|*.db;*.sqlite;*.sqlite3|All files (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false
        };
        if (picker.ShowDialog(this) != true) return;

        if (!DarkDialog.Show(this, "Import database backup?",
            "Notes from the selected backup will be imported into the existing Server database.\n\n" +
            "Matching note IDs on the Server will be replaced with the backup versions. Other Server notes will remain. " +
            "Your selected file and the Server database file will not be overwritten.",
            "Import", "Cancel"))
            return;

        var button = sender as Button;
        if (button != null)
        {
            button.IsEnabled = false;
            button.Content = "Importing…";
        }
        try
        {
            var count = await Task.Run(() => _db.ImportDatabaseBackup(picker.FileName));
            DarkDialog.Show(this, "Import complete", $"Imported {count:N0} notes into Server.");
            DialogResult = true;
        }
        catch (Exception ex)
        {
            DarkDialog.Show(this, "Database import failed", ex.Message);
        }
        finally
        {
            if (button != null)
            {
                button.IsEnabled = true;
                button.Content = "Import local notes…";
            }
        }
    }

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog
        {
            Title = "Select your main repos directory",
            InitialDirectory = RootBox.Text
        };
        if (dlg.ShowDialog(this) == true)
        {
            RootBox.Text = dlg.FolderName;
        }
    }

    private void ClearKey_Click(object sender, RoutedEventArgs e)
    {
        _clearKey = true;
        _isKeyModified = true;
        _savedKey = "";
        _suppressKeyEvents = true;
        KeyBox.Clear();
        KeyTextBox.Clear();
        _suppressKeyEvents = false;
        SetKeyBadge(KeyStatus.Cleared);
    }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        var root = RootBox.Text.Trim();
        if (root.Length > 0 && !System.IO.Directory.Exists(root))
        {
            DarkDialog.Show(this, "Folder not found", "That repos directory doesn't exist on disk.");
            return;
        }

        if (!int.TryParse(RecycleBinRetentionBox.Text.Trim(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var retentionDays) ||
            retentionDays < 0 || retentionDays > 36500)
        {
            DarkDialog.Show(this, "Invalid Recycle Bin retention", "Enter a whole number of days between 0 (keep indefinitely) and 36500.");
            return;
        }

        var chosenModel = (ModelBox.SelectedItem as string ?? ModelBox.Text).Trim();

        _db.SetSetting("root", root);
        var notesApiUrl = NotesApiUrlBox.Text.Trim();
        if (!string.Equals(_db.GetSetting("notes_api_url").Trim(), notesApiUrl, StringComparison.OrdinalIgnoreCase))
        {
            _db.SetSetting("notes_api_initialized_for", "");
            _db.SetSetting("sync_revision", "0");
        }
        _db.SetSetting("notes_api_url", notesApiUrl);
        if (_clearNotesApiKey && string.IsNullOrWhiteSpace(NotesApiKeyBox.Password))
            _db.SetSecret("notes_api_key", "");
        else if (!string.IsNullOrWhiteSpace(NotesApiKeyBox.Password))
            _db.SetSecret("notes_api_key", NotesApiKeyBox.Password.Trim());

        _db.SetSetting("ai_url", UrlBox.Text.Trim());
        _db.SetSetting("ai_model", chosenModel);
        _db.SetSetting("model", chosenModel);

        if (_clearKey)
        {
            _db.SetSecret("ai_key", "");
            _db.SetSecret("gemini", "");
        }
        else if (_isKeyModified)
        {
            var keyToSave = (KeyTextBox.Visibility == Visibility.Visible ? KeyTextBox.Text : KeyBox.Password).Trim();
            _db.SetSecret("ai_key", keyToSave);
            _db.SetSecret("gemini", keyToSave);
        }
        else if (_savedKey.Length > 0)
        {
            _db.SetSecret("ai_key", _savedKey);
            _db.SetSecret("gemini", _savedKey);
        }

        var effectiveNotesKey = _clearNotesApiKey && string.IsNullOrWhiteSpace(NotesApiKeyBox.Password)
            ? ""
            : (!string.IsNullOrWhiteSpace(NotesApiKeyBox.Password) ? NotesApiKeyBox.Password.Trim() : _db.GetSecret("notes_api_key"));

        if (!string.IsNullOrWhiteSpace(notesApiUrl) && !string.IsNullOrWhiteSpace(effectiveNotesKey))
        {
            SaveButton.IsEnabled = false;
            SaveButton.Content = "Saving…";
            try
            {
                using var client = new NotesApiClient(notesApiUrl, effectiveNotesKey);
                var saved = await client.UpdateServerSettingsAsync(retentionDays);
                _db.SetSetting(
                    Database.RecycleBinRetentionSettingKey,
                    Math.Max(0, saved.RecycleBinRetentionDays).ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
            catch (Exception ex)
            {
                DarkDialog.Show(this, "Could not sync Recycle Bin retention",
                    $"Settings were saved locally, but updating the Recycle Bin retention on the Server failed:\n\n{ex.Message}");
                return;
            }
            finally
            {
                SaveButton.IsEnabled = true;
                SaveButton.Content = "Save";
            }
        }
        else
        {
            _db.SetSetting(
                Database.RecycleBinRetentionSettingKey,
                retentionDays.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        DialogResult = true;
    }
}
