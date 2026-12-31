using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using xRepoNotes.Models;
using xRepoNotes.Services;

namespace xRepoNotes;

public partial class MainWindow : Window
{
    private Database _db = null!;
    private Database _projectsDb = null!;
    private Database _workDb = null!;
    private Database _vaultPersonalDb = null!;
    private Database _vaultProjectsDb = null!;
    private Database _vaultWorkDb = null!;
    private Database _vaultLockedDb = null!;

    private readonly ObservableCollection<NoteVM> _notes = [];
    private readonly ObservableCollection<NoteVM> _projectsNotes = [];
    private readonly ObservableCollection<NoteVM> _workNotes = [];
    private readonly ObservableCollection<NoteVM> _vaultPersonalNotes = [];
    private readonly ObservableCollection<NoteVM> _vaultProjectsNotes = [];
    private readonly ObservableCollection<NoteVM> _vaultWorkNotes = [];
    private readonly ObservableCollection<NoteVM> _vaultLockedNotes = [];
    private readonly ObservableCollection<RecycleBinNote> _recycleBinNotes = [];

    private readonly ObservableCollection<SidebarEntry> _entries = [];
    private readonly ObservableCollection<SidebarEntry> _tabEntries = [];
    private readonly ObservableCollection<RepoChoice> _choices = [];

    private readonly ListCollectionView _view;
    private readonly ListCollectionView _projectsView;
    private readonly ListCollectionView _workView;
    private readonly ListCollectionView _vaultPersonalView;
    private readonly ListCollectionView _vaultProjectsView;
    private readonly ListCollectionView _vaultWorkView;
    private readonly ListCollectionView _vaultLockedView;
    private readonly ListCollectionView _recycleBinView;
    private readonly ListCollectionView _entryView;
    private readonly ListCollectionView _tabEntryView;

    private NoteScope _activeScope = NoteScope.Personal;
    private NoteScope _lastNonVaultScope = NoteScope.Personal;
    private bool _isVaultMode => _activeScope is NoteScope.VaultPersonal or NoteScope.VaultProjects or NoteScope.VaultWork or NoteScope.VaultLocked;
    private bool _isRecycleBinMode;
    private bool _loadingRecycleBin;
    private int _recycleBinTotalCount;
    private int _recycleBinOlderCount;
    private bool _recycleBinHasMore;
    private DateTimeOffset? _recycleBinNextBeforeUtc;
    private long? _recycleBinNextBeforeId;
    private int _recycleBinRetentionDays = Services.Database.DefaultRecycleBinRetentionDays;

    private ObservableCollection<NoteVM> ActiveNotes => NotesForScope(_activeScope);
    private ListCollectionView ActiveView => ViewForScope(_activeScope);
    private Database ActiveDatabase => DatabaseForScope(_activeScope);

    private readonly HashSet<NoteVM> _dirty = [];
    private readonly DispatcherTimer _saveTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly DispatcherTimer _previewTimer = new() { Interval = TimeSpan.FromMilliseconds(180) };
    private readonly DispatcherTimer _syncTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    private DateTime _lastAutoSyncUtc = DateTime.MinValue;
    private readonly DispatcherTimer _cardDragScrollTimer = new() { Interval = TimeSpan.FromMilliseconds(35) };

    private FlowDocumentScrollViewer? _dragCardViewer;
    private bool _isSelectingCardText;
    private bool _syncing;
    private bool _flushing;
    private bool _reloadingRepos;
    private bool _syncErrorShown;
    private bool _hasSyncConflict;

    private string? _selKey;          // null = all, "" = general, else repo path
    private string? _selTabKey = "";   // null = all, "" = general, else custom tab name; defaults to General
    private bool _suspendSelection;
    private NoteVM? _open;
    private List<string> _repos = [];
    private readonly HashSet<NoteScope> _preloadedScopes = [NoteScope.Personal];

    private void EnsureScopeLoaded(NoteScope scope)
    {
        if (_preloadedScopes.Contains(scope)) return;
        _preloadedScopes.Add(scope);
        var db = DatabaseForScope(scope);
        var target = NotesForScope(scope);
        PreloadScope(db, target, scope);
    }

    public MainWindow() : this(new Database()) { }

    public MainWindow(Database db)
    {
        InitializeComponent();
        Native.Attach(this, cloakUntilRendered: true);

        _db = db;
        _projectsDb = new Database(remoteEnabled: true, databaseFileName: "projects_notebook.db", scope: NoteScope.Projects);
        _workDb = new Database(remoteEnabled: true, databaseFileName: "work_notebook.db", scope: NoteScope.Work);
        _vaultPersonalDb = new Database(remoteEnabled: true, databaseFileName: "vault_personal.db", scope: NoteScope.VaultPersonal);
        _vaultProjectsDb = new Database(remoteEnabled: true, databaseFileName: "vault_projects.db", scope: NoteScope.VaultProjects);
        _vaultWorkDb = new Database(remoteEnabled: true, databaseFileName: "vault_work.db", scope: NoteScope.VaultWork);
        _vaultLockedDb = new Database(remoteEnabled: true, databaseFileName: "vault_locked.db", scope: NoteScope.VaultLocked);
        SyncRemoteDbSettings();
        AutoBackupService.Initialize(_db);
        GitHubBackupService.Initialize(_db);

        // Pre-clamp and restore window size, position, and maximized state BEFORE the window is displayed
        InitWindowBoundsPreLoad();
        RestoreWindowBounds();

        PreloadScope(_db, _notes, NoteScope.Personal);
        MigrateLegacyNotesIfNeeded();

        _view = CreateNoteView(_notes, ScopedNoteFilter);
        _projectsView = CreateNoteView(_projectsNotes, ScopedNoteFilter);
        _workView = CreateNoteView(_workNotes, ScopedNoteFilter);
        _vaultPersonalView = CreateNoteView(_vaultPersonalNotes, ScopedNoteFilter);
        _vaultProjectsView = CreateNoteView(_vaultProjectsNotes, ScopedNoteFilter);
        _vaultWorkView = CreateNoteView(_vaultWorkNotes, ScopedNoteFilter);
        _vaultLockedView = CreateNoteView(_vaultLockedNotes, ScopedNoteFilter);
        NotesList.ItemsSource = _view;

        _recycleBinView = new ListCollectionView(_recycleBinNotes) { Filter = RecycleBinFilter };
        RecycleBinList.ItemsSource = _recycleBinView;

        _entryView = new ListCollectionView(_entries) { Filter = EntryFilter };
        RepoList.ItemsSource = _entryView;
        RepoCombo.ItemsSource = _choices;

        _tabEntryView = new ListCollectionView(_tabEntries) { Filter = TabEntryFilter };
        TabList.ItemsSource = _tabEntryView;

        // Populate base sidebar entries and tabs
        ApplyActiveScopeUi();

        _saveTimer.Tick += async (_, _) => await FlushSavesAsync();
        _previewTimer.Tick += (_, _) => { _previewTimer.Stop(); UpdatePreview(); };
        _syncTimer.Tick += async (_, _) => await RefreshFromServerAsync();
        Activated += async (_, _) =>
        {
            if ((DateTime.UtcNow - _lastAutoSyncUtc).TotalSeconds >= 2)
                await RefreshFromServerAsync();
        };
        _cardDragScrollTimer.Tick += CardDragScrollTimer_Tick;
        Loaded += async (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(_db.LastRemoteError))
                DarkDialog.Show(this, "Central database unavailable", _db.LastRemoteError);

            await Task.Run(() =>
            {
                var secondary = new[]
                {
                    (db: _projectsDb, target: _projectsNotes, scope: NoteScope.Projects),
                    (db: _workDb, target: _workNotes, scope: NoteScope.Work),
                    (db: _vaultPersonalDb, target: _vaultPersonalNotes, scope: NoteScope.VaultPersonal),
                    (db: _vaultProjectsDb, target: _vaultProjectsNotes, scope: NoteScope.VaultProjects),
                    (db: _vaultWorkDb, target: _vaultWorkNotes, scope: NoteScope.VaultWork),
                    (db: _vaultLockedDb, target: _vaultLockedNotes, scope: NoteScope.VaultLocked)
                };

                foreach (var item in secondary)
                {
                    var loaded = item.db.LoadLocalNotes();
                    var defaultRepo = Database.DefaultRepoPathFor(item.scope);
                    foreach (var n in loaded)
                    {
                        if (item.scope != NoteScope.Personal && item.scope != NoteScope.Work && string.IsNullOrEmpty(n.RepoPath))
                            n.SetRepoPathSilent(defaultRepo);
                        n.Edited += OnEdited;
                    }

                    Dispatcher.Invoke(() =>
                    {
                        foreach (var n in loaded)
                        {
                            if (!item.target.Contains(n))
                                item.target.Add(n);
                        }
                        _preloadedScopes.Add(item.scope);
                    });
                }
            });

            await ReloadReposAsync();
            _ = AutoBackupService.EnsureUpToDateAsync();
            _syncTimer.Start();
        };
        Closing += (_, e) =>
        {
            _syncTimer.Stop();
            FlushSavesSync();
            if (_dirty.Count > 0)
            {
                bool discard = DarkDialog.Show(
                    this,
                    "Unsaved changes",
                    "Some edits could not reach the Server. Discard those pending edits and close?",
                    "Discard",
                    "Keep editing");
                if (!discard)
                {
                    e.Cancel = true;
                    return;
                }
                _dirty.Clear();
            }
            AutoBackupService.FlushIfPending();
            GitHubBackupService.Shutdown();
            SaveWindowBounds();
        };
    }

    private ObservableCollection<NoteVM> NotesForScope(NoteScope scope) => scope switch
    {
        NoteScope.Personal => _notes,
        NoteScope.Projects => _projectsNotes,
        NoteScope.Work => _workNotes,
        NoteScope.VaultPersonal => _vaultPersonalNotes,
        NoteScope.VaultProjects => _vaultProjectsNotes,
        NoteScope.VaultWork => _vaultWorkNotes,
        NoteScope.VaultLocked => _vaultLockedNotes,
        _ => _notes
    };

    private ListCollectionView ViewForScope(NoteScope scope) => scope switch
    {
        NoteScope.Personal => _view,
        NoteScope.Projects => _projectsView,
        NoteScope.Work => _workView,
        NoteScope.VaultPersonal => _vaultPersonalView,
        NoteScope.VaultProjects => _vaultProjectsView,
        NoteScope.VaultWork => _vaultWorkView,
        NoteScope.VaultLocked => _vaultLockedView,
        _ => _view
    };

    private Database DatabaseForScope(NoteScope scope) => scope switch
    {
        NoteScope.Personal => _db,
        NoteScope.Projects => _projectsDb,
        NoteScope.Work => _workDb,
        NoteScope.VaultPersonal => _vaultPersonalDb,
        NoteScope.VaultProjects => _vaultProjectsDb,
        NoteScope.VaultWork => _vaultWorkDb,
        NoteScope.VaultLocked => _vaultLockedDb,
        _ => _db
    };

    private NoteScope ScopeForNote(NoteVM n)
    {
        if (_notes.Contains(n)) return NoteScope.Personal;
        if (_projectsNotes.Contains(n)) return NoteScope.Projects;
        if (_workNotes.Contains(n)) return NoteScope.Work;
        if (_vaultPersonalNotes.Contains(n)) return NoteScope.VaultPersonal;
        if (_vaultProjectsNotes.Contains(n)) return NoteScope.VaultProjects;
        if (_vaultWorkNotes.Contains(n)) return NoteScope.VaultWork;
        if (_vaultLockedNotes.Contains(n)) return NoteScope.VaultLocked;
        return _activeScope;
    }

    private void PreloadScope(Database db, ObservableCollection<NoteVM> target, NoteScope scope)
    {
        try
        {
            var defaultRepo = Database.DefaultRepoPathFor(scope);
            foreach (var n in db.LoadLocalNotes())
            {
                if (scope != NoteScope.Personal && scope != NoteScope.Work && string.IsNullOrEmpty(n.RepoPath))
                    n.SetRepoPathSilent(defaultRepo);
                n.Edited += OnEdited;
                target.Add(n);
            }
        }
        catch { }
    }

    private static ListCollectionView CreateNoteView(ObservableCollection<NoteVM> source, Predicate<object> filter)
    {
        var view = new ListCollectionView(source) { Filter = filter };
        view.SortDescriptions.Add(new SortDescription(nameof(NoteVM.CreatedUtc), ListSortDirection.Descending));
        return view;
    }

    private void SyncRemoteDbSettings()
    {
        var url = _db.GetSetting("notes_api_url");
        var key = _db.GetSecret("notes_api_key");
        foreach (var remoteDb in new[] { _projectsDb, _workDb, _vaultPersonalDb, _vaultProjectsDb, _vaultWorkDb, _vaultLockedDb })
        {
            remoteDb.ConfigureRemote(url, key);
        }
        NoteImageStore.Configure(url, key);
    }

    private async Task RefreshFromServerAsync(bool forceFullSync = false)
    {
        var activeScope = _activeScope;
        var activeDb = DatabaseForScope(activeScope);
        var activeNotes = NotesForScope(activeScope);

        if (!activeDb.IsRemoteConfigured || _syncing || _flushing || _isSelectingCardText)
            return;

        _syncing = true;
        _lastAutoSyncUtc = DateTime.UtcNow;
        try
        {
            await NoteImageStore.UploadPendingImagesAsync();
            var sync = await activeDb.SyncDeltaAsync(forceFullSync);
            if (_isSelectingCardText || _activeScope != activeScope)
                return;

            if (!string.IsNullOrWhiteSpace(activeDb.LastRemoteError))
            {
                if (!_syncErrorShown)
                {
                    _syncErrorShown = true;
                    DarkDialog.Show(this, "Central database connection lost", activeDb.LastRemoteError);
                }
                return;
            }

            _syncErrorShown = false;
            if (sync.HasChanges && sync.Notes != null)
                MergeServerNotes(activeNotes, sync.Notes, activeScope);
        }
        catch (Exception ex)
        {
            if (!_syncErrorShown)
            {
                _syncErrorShown = true;
                DarkDialog.Show(this, "Notes sync failed", ex.Message);
            }
        }
        finally
        {
            _syncing = false;
        }
    }

    private void MergeServerNotes(ObservableCollection<NoteVM> target, List<NoteVM> refreshed, NoteScope scope)
    {
        var defaultRepo = Database.DefaultRepoPathFor(scope);
        foreach (var note in refreshed)
        {
            if (scope != NoteScope.Personal && scope != NoteScope.Work && string.IsNullOrEmpty(note.RepoPath))
                note.SetRepoPathSilent(defaultRepo);
        }

        var refreshedById = refreshed.ToDictionary(n => n.Id);
        bool structureChanged = false;
        bool anyChanged = false;

        for (int i = target.Count - 1; i >= 0; i--)
        {
            var existing = target[i];
            if (existing.Id > 0 && !refreshedById.ContainsKey(existing.Id))
            {
                existing.Edited -= OnEdited;
                target.RemoveAt(i);
                structureChanged = true;
                anyChanged = true;
            }
        }

        var existingById = target.Where(n => n.Id > 0).ToDictionary(n => n.Id);
        bool openNoteUpdated = false;
        foreach (var serverNote in refreshed)
        {
            if (existingById.TryGetValue(serverNote.Id, out var existing))
            {
                if (_dirty.Contains(existing) || existing.IsEditingInline)
                    continue;

                bool contentChanged =
                    !string.Equals(existing.Title, serverNote.Title, StringComparison.Ordinal) ||
                    !string.Equals(existing.Body, serverNote.Body, StringComparison.Ordinal) ||
                    !string.Equals(existing.RepoPath, serverNote.RepoPath, StringComparison.Ordinal) ||
                    existing.UpdatedUtc != serverNote.UpdatedUtc;

                if (existing.RepoPath != serverNote.RepoPath || existing.CreatedUtc != serverNote.CreatedUtc)
                    structureChanged = true;

                if (contentChanged)
                {
                    anyChanged = true;
                    if (ReferenceEquals(existing, _open))
                        openNoteUpdated = true;
                }

                existing.ApplyServerState(
                    serverNote.RepoPath,
                    serverNote.Title,
                    serverNote.Body,
                    serverNote.CreatedUtc,
                    serverNote.UpdatedUtc);
            }
            else
            {
                serverNote.Edited += OnEdited;
                target.Add(serverNote);
                structureChanged = true;
                anyChanged = true;
            }
        }

        if (openNoteUpdated)
            UpdatePreview();

        if (structureChanged)
        {
            double savedOffset = DashScroll.VerticalOffset;
            if (scope == NoteScope.Projects) Recount();
            else if (scope == NoteScope.Personal || scope == NoteScope.Work) RecountTabs();
            RefreshView();
            DashScroll.ScrollToVerticalOffset(savedOffset);
        }

        if (anyChanged)
            AutoBackupService.ScheduleBackup();
    }

    private void InitWindowBoundsPreLoad()
    {
        try
        {
            var wa = SystemParameters.WorkArea;
            if (wa.Width > 0 && wa.Height > 0)
            {
                Width = Math.Min(1020, Math.Max(MinWidth, wa.Width * 0.75));
                Height = Math.Min(620, Math.Max(MinHeight, wa.Height * 0.78));
            }
        }
        catch { }
    }

    private void RestoreWindowBounds()
    {
        if (_db == null) return;
        try
        {
            var vLeft = SystemParameters.VirtualScreenLeft;
            var vTop = SystemParameters.VirtualScreenTop;
            var vWidth = SystemParameters.VirtualScreenWidth;
            var vHeight = SystemParameters.VirtualScreenHeight;

            if (double.TryParse(_db.GetSetting("win_width"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var sw) && sw >= MinWidth && sw <= vWidth)
                Width = sw;
            if (double.TryParse(_db.GetSetting("win_height"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var sh) && sh >= MinHeight && sh <= vHeight)
                Height = sh;
            if (double.TryParse(_db.GetSetting("win_left"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var sl) &&
                double.TryParse(_db.GetSetting("win_top"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var st))
            {
                if (sl >= vLeft - 20 && sl + Width <= vLeft + vWidth + 20 &&
                    st >= vTop - 20 && st + Height <= vTop + vHeight + 20)
                {
                    Left = sl;
                    Top = st;
                }
            }

            var maxStr = _db.GetSetting("win_maximized");
            if (maxStr == "1" || string.Equals(maxStr, "true", StringComparison.OrdinalIgnoreCase))
            {
                WindowState = WindowState.Maximized;
            }
        }
        catch { }
    }

    private void SaveWindowBounds()
    {
        if (_db == null) return;
        try
        {
            bool isMax = WindowState == WindowState.Maximized;
            _db.SetSetting("win_maximized", isMax ? "1" : "0");

            Rect bounds = (WindowState == WindowState.Normal) ? new Rect(Left, Top, Width, Height) : RestoreBounds;
            if (bounds.Width >= MinWidth && bounds.Height >= MinHeight)
            {
                _db.SetSetting("win_width", bounds.Width.ToString(System.Globalization.CultureInfo.InvariantCulture));
                _db.SetSetting("win_height", bounds.Height.ToString(System.Globalization.CultureInfo.InvariantCulture));
                _db.SetSetting("win_left", bounds.Left.ToString(System.Globalization.CultureInfo.InvariantCulture));
                _db.SetSetting("win_top", bounds.Top.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
        }
        catch { }
    }

    // ---------- startup ----------
    private async void RefreshProjects_Click(object sender, RoutedEventArgs e)
    {
        await ReloadReposAsync();
    }

    private async Task ReloadReposAsync()
    {
        if (_reloadingRepos) return;
        _reloadingRepos = true;
        if (RefreshProjectsButton != null) RefreshProjectsButton.IsEnabled = false;
        try
        {
            var root = _db.GetSetting("root");
            if (root.Length == 0 || !Directory.Exists(root))
            {
                NoRootText.Text = root.Length == 0
                    ? "Select your main repos directory in Settings to list git projects."
                    : "The repos directory no longer exists. Choose it again in Settings.";
                NoRootHint.Visibility = Visibility.Visible;
                _repos = [];
            }
            else
            {
                NoRootHint.Visibility = Visibility.Collapsed;
                ScanBar.Visibility = Visibility.Visible;
                if (_entries.Count == 0) RebuildEntries();
                try
                {
                    var missingPaths = _projectsNotes.Select(n => n.RepoPath)
                        .Where(p => p.Length > 0 && !Directory.Exists(p))
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToList();
                    var (scannedRepos, appliedMigrations, migratedProjects) = await Task.Run(() =>
                    {
                        var scanned = RepoScanner.Scan(root);
                        var (applied, names) = DetectAndMigrateRenamedProjects(scanned, missingPaths);
                        return (scanned, applied, names);
                    });
                    _repos = scannedRepos;
                    foreach (var (oldPath, newPath) in appliedMigrations)
                    {
                        foreach (var note in _projectsNotes.Where(n => string.Equals(n.RepoPath, oldPath, StringComparison.OrdinalIgnoreCase)))
                            note.RepoPath = newPath;
                    }
                    if (migratedProjects.Count > 0)
                    {
                        var msg = string.Join("\n", migratedProjects.Select(m => $" • '{m.OldName}' → '{m.NewName}'"));
                        DarkDialog.Show(this, "Renamed projects detected", $"The following renamed projects were detected and their notes were automatically migrated:\n\n{msg}");
                    }
                }
                finally { ScanBar.Visibility = Visibility.Collapsed; }
            }
            RebuildEntries();

            // Publish the desktop's authoritative local Git repository list for mobile clients.
            if (_db.IsRemoteConfigured)
            {
                try
                {
                    await _db.PublishRepositoriesAsync(_repos);
                }
                catch (Exception ex)
                {
                    DarkDialog.Show(this, "Could not publish project list", ex.Message);
                }
            }
        }
        finally
        {
            _reloadingRepos = false;
            if (RefreshProjectsButton != null) RefreshProjectsButton.IsEnabled = true;
        }
    }

    private (List<(string OldPath, string NewPath)> Applied, List<(string OldName, string NewName)> Names) DetectAndMigrateRenamedProjects(
        List<string> repos,
        List<string> missingNotePaths)
    {
        var knownFingerprints = _db.GetAllFingerprints();
        var appliedMigrations = new List<(string OldPath, string NewPath)>();
        var migratedProjects = new List<(string OldName, string NewName)>();

        foreach (var r in repos)
        {
            var currentFp = ProjectFingerprint.Compute(r);
            if (string.IsNullOrEmpty(currentFp)) continue;

            if (knownFingerprints.TryGetValue(r, out var storedFp))
            {
                if (storedFp != currentFp)
                    _db.SaveFingerprint(r, currentFp);
                continue;
            }

            string? matchedOldPath = null;
            foreach (var (oldPath, oldFp) in knownFingerprints)
            {
                if (!Directory.Exists(oldPath) && string.Equals(oldFp, currentFp, StringComparison.OrdinalIgnoreCase))
                {
                    matchedOldPath = oldPath;
                    break;
                }
            }

            if (matchedOldPath == null)
            {
                foreach (var missingPath in missingNotePaths)
                {
                    var missingFp = ProjectFingerprint.Compute(missingPath);
                    if (!string.IsNullOrEmpty(missingFp) && string.Equals(missingFp, currentFp, StringComparison.OrdinalIgnoreCase))
                    {
                        matchedOldPath = missingPath;
                        break;
                    }
                }
            }

            if (matchedOldPath != null)
            {
                bool migrated = _projectsDb.MigrateProjectNotes(matchedOldPath, r);
                if (migrated)
                {
                    appliedMigrations.Add((matchedOldPath, r));
                    migratedProjects.Add((Path.GetFileName(matchedOldPath.TrimEnd('\\', '/')), Path.GetFileName(r.TrimEnd('\\', '/'))));
                }
            }

            _db.SaveFingerprint(r, currentFp);
        }

        return (appliedMigrations, migratedProjects);
    }

    private void RebuildEntries()
    {
        var prev = _selKey;
        _suspendSelection = true;
        bool detachRepoCombo = _open != null;
        if (detachRepoCombo) RepoCombo.DataContext = null;
        string defaultProj = _projectsDb.GetDefaultTab();
        try
        {
            _entries.Clear();
            _choices.Clear();

            _entries.Add(new SidebarEntry { Key = null, Display = "All notes", Dot = RepoColors.For("").accent, IsDefaultTab = string.Equals(defaultProj, "__all__", StringComparison.OrdinalIgnoreCase) });
            _entries.Add(new SidebarEntry { Key = "", Display = "General", Dot = RepoColors.For("").accent, IsDefaultTab = defaultProj == "" });
            _choices.Add(new RepoChoice { Path = "", Name = "General (no project)" });

            foreach (var r in _repos)
            {
                var name = Path.GetFileName(r);
                bool isDef = string.Equals(defaultProj, r, StringComparison.OrdinalIgnoreCase) || string.Equals(defaultProj, name, StringComparison.OrdinalIgnoreCase);
                _entries.Add(new SidebarEntry { Key = r, Display = name, IsRepo = true, Dot = RepoColors.For(r).accent, IsDefaultTab = isDef });
                _choices.Add(new RepoChoice { Path = r, Name = name });
            }

            var known = new HashSet<string>(_repos, StringComparer.OrdinalIgnoreCase);
            foreach (var o in _projectsNotes.Select(n => n.RepoPath).Where(p => p.Length > 0 && !known.Contains(p) && !Database.IsSpecialScopeRepoPath(p)).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var name = Path.GetFileName(o.TrimEnd('\\', '/'));
                bool isDef = string.Equals(defaultProj, o, StringComparison.OrdinalIgnoreCase) || string.Equals(defaultProj, name, StringComparison.OrdinalIgnoreCase);
                _entries.Add(new SidebarEntry { Key = o, Display = name, IsRepo = true, Missing = true, Dot = RepoColors.For(o).accent, IsDefaultTab = isDef });
                _choices.Add(new RepoChoice { Path = o, Name = name + " (not found)" });
            }

            Recount();
        }
        finally
        {
            if (detachRepoCombo) RepoCombo.ClearValue(DataContextProperty);
            _suspendSelection = false;
        }

        string? keyToMatch = prev ?? (string.Equals(defaultProj, "__all__", StringComparison.OrdinalIgnoreCase) ? null : defaultProj);
        SidebarEntry? targetToSelect = null;
        if (keyToMatch == null)
        {
            targetToSelect = _entries.FirstOrDefault(e => e.Key == null);
        }
        else
        {
            targetToSelect = _entries.FirstOrDefault(e =>
                string.Equals(e.Key, keyToMatch, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(e.Display, keyToMatch, StringComparison.OrdinalIgnoreCase) ||
                (e.Key != null && string.Equals(Path.GetFileName(e.Key.TrimEnd('\\', '/')), keyToMatch, StringComparison.OrdinalIgnoreCase))
            );
        }

        RepoList.SelectedItem = targetToSelect ?? _entries.FirstOrDefault(e => e.IsDefaultTab) ?? _entries[0];
        if (RepoList.SelectedItem is SidebarEntry selEntry)
        {
            _selKey = selEntry.Key;
        }
        RefreshView();
    }

    private void Recount()
    {
        foreach (var e in _entries)
        {
            if (e.Key == null)
                e.Count = _projectsNotes.Count;
            else if (e.Key == "")
                e.Count = _projectsNotes.Count(n => string.IsNullOrEmpty(n.RepoPath) || Database.IsSpecialScopeRepoPath(n.RepoPath) || string.Equals(n.RepoPath, "General", StringComparison.OrdinalIgnoreCase));
            else
                e.Count = _projectsNotes.Count(n => string.Equals(n.RepoPath, e.Key, StringComparison.OrdinalIgnoreCase));
        }
    }

    // ---------- custom tabs sidebar ----------

    private void RebuildTabEntries()
    {
        var prev = _selTabKey;
        _suspendSelection = true;
        var activeDb = ActiveDatabase;
        var activeNotes = ActiveNotes;
        string defaultTabKey = activeDb.GetDefaultTab();
        try
        {
            _tabEntries.Clear();

            _tabEntries.Add(new SidebarEntry { Key = null, Display = "All notes", Dot = RepoColors.For("").accent, IsDefaultTab = string.Equals(defaultTabKey, "__all__", StringComparison.OrdinalIgnoreCase) });
            _tabEntries.Add(new SidebarEntry { Key = "", Display = "General", Dot = RepoColors.For("").accent, IsDefaultTab = defaultTabKey == "" });

            var customTabs = activeDb.GetCustomTabs();
            foreach (var tab in customTabs)
            {
                _tabEntries.Add(new SidebarEntry { Key = tab, Display = tab, Dot = RepoColors.For(tab).accent, IsDefaultTab = string.Equals(defaultTabKey, tab, StringComparison.OrdinalIgnoreCase) });
            }

            var known = new HashSet<string>(customTabs, StringComparer.OrdinalIgnoreCase);
            foreach (var tab in activeNotes
                .Select(n => Database.GetTabNameForScope(_activeScope, n.RepoPath))
                .Where(t => !string.IsNullOrEmpty(t) && !known.Contains(t))
                .Distinct(StringComparer.OrdinalIgnoreCase))
            {
                _tabEntries.Add(new SidebarEntry { Key = tab, Display = tab, Dot = RepoColors.For(tab).accent, IsDefaultTab = string.Equals(defaultTabKey, tab, StringComparison.OrdinalIgnoreCase) });
            }

            RecountTabs();
        }
        finally
        {
            _suspendSelection = false;
        }

        string? tabKeyToMatch = prev ?? (string.Equals(defaultTabKey, "__all__", StringComparison.OrdinalIgnoreCase) ? null : defaultTabKey);
        SidebarEntry? targetTabToSelect = null;
        if (tabKeyToMatch == null)
        {
            targetTabToSelect = _tabEntries.FirstOrDefault(e => e.Key == null);
        }
        else
        {
            targetTabToSelect = _tabEntries.FirstOrDefault(e =>
                string.Equals(e.Key, tabKeyToMatch, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(e.Display, tabKeyToMatch, StringComparison.OrdinalIgnoreCase)
            );
        }

        TabList.SelectedItem = targetTabToSelect ?? _tabEntries.FirstOrDefault(e => e.IsDefaultTab) ?? _tabEntries[0];
        if (TabList.SelectedItem is SidebarEntry selTab)
        {
            _selTabKey = selTab.Key;
        }
        RefreshView();
    }

    private void RecountTabs()
    {
        var activeNotes = ActiveNotes;
        var scope = _activeScope;
        foreach (var e in _tabEntries)
        {
            if (e.Key == null)
            {
                e.Count = activeNotes.Count;
            }
            else if (e.Key == "")
            {
                e.Count = activeNotes.Count(n => Database.GetTabNameForScope(scope, n.RepoPath) == "");
            }
            else
            {
                e.Count = activeNotes.Count(n => string.Equals(Database.GetTabNameForScope(scope, n.RepoPath), e.Key, StringComparison.OrdinalIgnoreCase));
            }
        }
    }

    private void TabList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suspendSelection) return;
        if (_open != null) CloseEditor();

        if (TabList.SelectedItem is SidebarEntry entry)
            _selTabKey = entry.Key;

        string notebookName = _activeScope == NoteScope.Work ? "Work" : "Personal";
        string tabName = (TabList.SelectedItem as SidebarEntry)?.Display ?? "All notes";
        ViewTitle.Text = $"{notebookName} — {tabName}";
        RefreshView();
    }

    private void TabFilter_TextChanged(object sender, TextChangedEventArgs e)
    {
        _tabEntryView.Refresh();
    }

    private bool TabEntryFilter(object o)
    {
        var e = (SidebarEntry)o;
        var q = TabFilter?.Text.Trim() ?? "";
        return q.Length == 0 || e.Display.Contains(q, StringComparison.OrdinalIgnoreCase);
    }

    private void NewTab_Click(object sender, RoutedEventArgs e)
    {
        var name = DarkInputDialog.Show(this, "New Tab", "Enter a name for the new tab:");
        if (string.IsNullOrWhiteSpace(name)) return;
        if (string.Equals(name, "General", StringComparison.OrdinalIgnoreCase) || string.Equals(name, "All notes", StringComparison.OrdinalIgnoreCase))
        {
            DarkDialog.Show(this, "Invalid Name", "'General' and 'All notes' are reserved default tab names.");
            return;
        }

        ActiveDatabase.AddCustomTab(name);
        _selTabKey = name;
        RebuildTabEntries();
    }

    private async void RenameTab_Click(object sender, RoutedEventArgs e)
    {
        if (TabList.SelectedItem is not SidebarEntry entry || entry.Key == null || entry.Key == "")
        {
            DarkDialog.Show(this, "Cannot Rename", "The default tabs ('All notes' and 'General') cannot be renamed.");
            return;
        }

        var newName = DarkInputDialog.Show(this, "Rename Tab", $"Enter new name for tab '{entry.Display}':", entry.Display);
        if (string.IsNullOrWhiteSpace(newName) || string.Equals(newName, entry.Display, StringComparison.OrdinalIgnoreCase))
            return;

        var trimmedNew = newName.Trim();
        var scope = _activeScope;
        ActiveDatabase.RenameCustomTab(entry.Display, trimmedNew);
        var encodedNew = Database.EncodeRepoPathForScope(scope, trimmedNew);
        foreach (var note in ActiveNotes.Where(n => string.Equals(Database.GetTabNameForScope(scope, n.RepoPath), entry.Display, StringComparison.OrdinalIgnoreCase)))
        {
            note.RepoPath = encodedNew;
        }
        _selTabKey = trimmedNew;
        RebuildTabEntries();
        await FlushSavesAsync();
    }

    private async void DeleteTab_Click(object sender, RoutedEventArgs e)
    {
        if (TabList.SelectedItem is not SidebarEntry entry || entry.Key == null || entry.Key == "")
        {
            DarkDialog.Show(this, "Cannot Delete", "The default tabs ('All notes' and 'General') cannot be deleted.");
            return;
        }

        if (!DarkDialog.Show(this, "Delete Tab?", $"Are you sure you want to delete tab '{entry.Display}'?\n\nNotes in this tab will be moved to 'General'.", "Delete", "Cancel"))
            return;

        var scope = _activeScope;
        ActiveDatabase.DeleteCustomTab(entry.Display);
        var generalRepo = Database.EncodeRepoPathForScope(scope, "");
        foreach (var note in ActiveNotes.Where(n => string.Equals(Database.GetTabNameForScope(scope, n.RepoPath), entry.Display, StringComparison.OrdinalIgnoreCase)))
        {
            note.RepoPath = generalRepo;
        }

        _selTabKey = "";
        RebuildTabEntries();
        await FlushSavesAsync();
    }

    private void SetDefaultTab_Click(object sender, RoutedEventArgs e)
    {
        if (TabList.SelectedItem is not SidebarEntry entry) return;
        var activeDb = ActiveDatabase;
        string currentDefault = activeDb.GetDefaultTab();
        string targetSetting = entry.Key switch
        {
            null => "__all__",
            "" => "",
            _ => entry.Display
        };

        if (string.Equals(currentDefault, targetSetting, StringComparison.OrdinalIgnoreCase))
        {
            activeDb.SetDefaultTab("");
            DarkDialog.Show(this, "Default Tab Cleared", $"Cleared default tab for {(_activeScope == NoteScope.Work ? "Work" : "Personal")} Notebook.");
        }
        else
        {
            activeDb.SetDefaultTab(targetSetting);
            DarkDialog.Show(this, "Default Tab Set", $"'{entry.Display}' is now the default tab when opening {(_activeScope == NoteScope.Work ? "Work" : "Personal")} Notebook.");
        }
        _selTabKey = targetSetting == "__all__" ? null : targetSetting;
        RebuildTabEntries();
    }

    private void TabList_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (TabList.SelectedItem is SidebarEntry entry)
        {
            string currentDefault = ActiveDatabase.GetDefaultTab();
            string targetSetting = entry.Key switch
            {
                null => "__all__",
                "" => "",
                _ => entry.Display
            };
            bool isCurrentDefault = string.Equals(currentDefault, targetSetting, StringComparison.OrdinalIgnoreCase);
            if (SetDefaultTabMenuItem != null)
            {
                SetDefaultTabMenuItem.Header = isCurrentDefault ? "❌ Clear default tab" : "📌 Set as default tab";
            }
        }
    }

    private void SetDefaultRepo_Click(object sender, RoutedEventArgs e)
    {
        if (RepoList.SelectedItem is not SidebarEntry entry) return;
        string currentDefault = _projectsDb.GetDefaultTab();
        string targetSetting = entry.Key switch
        {
            null => "__all__",
            "" => "",
            _ => entry.Display
        };

        if (string.Equals(currentDefault, targetSetting, StringComparison.OrdinalIgnoreCase))
        {
            _projectsDb.SetDefaultTab("");
            DarkDialog.Show(this, "Default Project Cleared", "Cleared default project selection for Projects Notebook.");
        }
        else
        {
            _projectsDb.SetDefaultTab(targetSetting);
            DarkDialog.Show(this, "Default Project Set", $"'{entry.Display}' is now the default selection when opening Projects Notebook.");
        }
        _selKey = targetSetting == "__all__" ? null : (entry.Key ?? targetSetting);
        RebuildEntries();
    }

    private void RepoList_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (RepoList.SelectedItem is SidebarEntry entry)
        {
            string currentDefault = _projectsDb.GetDefaultTab();
            string targetSetting = entry.Key switch
            {
                null => "__all__",
                "" => "",
                _ => entry.Display
            };
            bool isCurrentDefault = string.Equals(currentDefault, targetSetting, StringComparison.OrdinalIgnoreCase);
            if (SetDefaultRepoMenuItem != null)
            {
                SetDefaultRepoMenuItem.Header = isCurrentDefault ? "❌ Clear default project" : "📌 Set as default project";
            }
        }
    }

    // ---------- sidebar selection ----------
    private void RepoList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suspendSelection) return;
        if (_open != null) CloseEditor();

        if (RepoList.SelectedItem is SidebarEntry entry)
            _selKey = entry.Key;

        ViewTitle.Text = _activeScope switch
        {
            NoteScope.Personal => "Personal Notebook",
            NoteScope.Work => "Work Notebook",
            NoteScope.VaultPersonal => "Vault — Personal",
            NoteScope.VaultProjects => "Vault — Projects",
            NoteScope.VaultWork => "Vault — Work",
            NoteScope.VaultLocked => "Vault — Server Vault",
            _ => (RepoList.SelectedItem as SidebarEntry)?.Display ?? "Projects Notebook"
        };
        RefreshView();
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        bool hasText = !string.IsNullOrEmpty(SearchBox.Text);
        if (SearchHint != null) SearchHint.Visibility = hasText ? Visibility.Collapsed : Visibility.Visible;
        if (ClearSearchButton != null) ClearSearchButton.Visibility = hasText ? Visibility.Visible : Visibility.Collapsed;
        if (_isRecycleBinMode)
        {
            _recycleBinView.Refresh();
            UpdateRecycleBinUi();
        }
        else
        {
            RefreshView();
        }
    }

    private void SearchBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && !string.IsNullOrEmpty(SearchBox.Text))
        {
            SearchBox.Text = "";
            e.Handled = true;
        }
    }

    private void ClearSearch_Click(object sender, RoutedEventArgs e)
    {
        SearchBox.Text = "";
        SearchBox.Focus();
    }

    private void RefreshView()
    {
        ActiveView.Refresh();
    }

    private void MigrateLegacyNotesIfNeeded()
    {
        if (_projectsNotes.Count == 0 && _notes.Count > 0)
        {
            var projectNotesToMigrate = _notes
                .Where(n => !string.IsNullOrEmpty(n.RepoPath) &&
                            !Database.IsSpecialScopeRepoPath(n.RepoPath) &&
                            (n.RepoPath.Contains('\\') || n.RepoPath.Contains('/')))
                .ToList();
            if (projectNotesToMigrate.Count > 0)
            {
                foreach (var note in projectNotesToMigrate)
                {
                    try
                    {
                        _db.DeleteLocalOnly(note.Id);
                        long oldId = note.Id;
                        note.Id = _projectsDb.InsertLocalOnly(note);
                    }
                    catch { }
                    _notes.Remove(note);
                    _projectsNotes.Add(note);
                }
            }
        }
    }

    private bool ScopedNoteFilter(object o)
    {
        var n = (NoteVM)o;
        var q = SearchBox.Text.Trim();

        if ((_activeScope == NoteScope.Projects || _activeScope == NoteScope.VaultProjects) && _selKey != null)
        {
            if (_selKey == "")
            {
                bool isGeneral = string.IsNullOrEmpty(n.RepoPath) || Database.IsSpecialScopeRepoPath(n.RepoPath) || string.Equals(n.RepoPath, "General", StringComparison.OrdinalIgnoreCase);
                if (!isGeneral) return false;
            }
            else
            {
                bool isMatch = string.Equals(n.RepoPath, _selKey, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(n.RepoLabel, _selKey, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(Path.GetFileName(n.RepoPath.TrimEnd('\\', '/')), _selKey, StringComparison.OrdinalIgnoreCase);
                if (!isMatch) return false;
            }
        }
        else if ((_activeScope == NoteScope.Personal || _activeScope == NoteScope.Work || _activeScope == NoteScope.VaultPersonal || _activeScope == NoteScope.VaultWork || _activeScope == NoteScope.VaultLocked) && _selTabKey != null)
        {
            var noteTab = Database.GetTabNameForScope(_activeScope, n.RepoPath);
            if (_selTabKey == "")
            {
                if (noteTab != "") return false;
            }
            else
            {
                bool isMatch = string.Equals(noteTab, _selTabKey, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(n.RepoPath, _selTabKey, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(n.RepoLabel, _selTabKey, StringComparison.OrdinalIgnoreCase);
                if (!isMatch) return false;
            }
        }

        return q.Length == 0
            || n.Title.Contains(q, StringComparison.OrdinalIgnoreCase)
            || n.Body.Contains(q, StringComparison.OrdinalIgnoreCase)
            || n.RepoLabel.Contains(q, StringComparison.OrdinalIgnoreCase);
    }

    private bool EntryFilter(object o)
    {
        var e = (SidebarEntry)o;
        var q = RepoFilter?.Text.Trim() ?? "";
        return !e.IsRepo || q.Length == 0 || e.Display.Contains(q, StringComparison.OrdinalIgnoreCase);
    }

    private void RepoFilter_TextChanged(object sender, TextChangedEventArgs e)
    {
        _entryView.Refresh();
    }

    // ---------- persistence ----------
    private void OnEdited(NoteVM n)
    {
        _dirty.Add(n);
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    private void FlushSavesSync()
    {
        _saveTimer.Stop();
        if (_db == null || _dirty.Count == 0) return;
        bool savedAny = false;
        try
        {
            foreach (var n in _dirty.ToList())
            {
                var db = DatabaseForScope(ScopeForNote(n));
                if (n.Id <= 0)
                {
                    if (string.IsNullOrWhiteSpace(n.Title) && string.IsNullOrWhiteSpace(n.Body))
                    {
                        _dirty.Remove(n);
                        continue;
                    }
                    n.Id = db.Insert(n);
                    _dirty.Remove(n);
                    savedAny = true;
                    continue;
                }
                db.Update(n);
                _dirty.Remove(n);
                savedAny = true;
            }
            _hasSyncConflict = false;
            Recount();
            RecountTabs();
            if (savedAny)
                AutoBackupService.ScheduleBackup();
        }
        catch (Exception ex)
        {
            _hasSyncConflict = ex is NoteConflictException;
            DarkDialog.Show(this, "Could not save note", ex.Message);
        }
    }

    private async Task FlushSavesAsync()
    {
        _saveTimer.Stop();
        if (_db == null || _dirty.Count == 0 || _flushing) return;
        _flushing = true;
        bool savedAny = false;
        try
        {
            foreach (var n in _dirty.ToList())
            {
                var db = DatabaseForScope(ScopeForNote(n));
                if (n.Id <= 0)
                {
                    if (string.IsNullOrWhiteSpace(n.Title) && string.IsNullOrWhiteSpace(n.Body))
                    {
                        _dirty.Remove(n);
                        continue;
                    }
                    n.Id = await db.InsertAsync(n);
                    _dirty.Remove(n);
                    savedAny = true;
                    continue;
                }
                await db.UpdateAsync(n);
                _dirty.Remove(n);
                savedAny = true;
            }
            _hasSyncConflict = false;
            Recount();
            RecountTabs();
            if (savedAny)
                AutoBackupService.ScheduleBackup();
        }
        catch (Exception ex)
        {
            _hasSyncConflict = ex is NoteConflictException;
            DarkDialog.Show(this, "Could not save note", ex.Message);
        }
        finally
        {
            _flushing = false;
        }
    }

    // ---------- notes ----------
    private async void ManualSync_Click(object sender, RoutedEventArgs e)
    {
        if (_syncing) return;
        var activeDb = ActiveDatabase;
        if (!activeDb.IsRemoteConfigured)
        {
            DarkDialog.Show(this, "Server is not configured", "Open Settings, enter the Server Notes API URL and key, and test the connection first.");
            return;
        }

        if (_isRecycleBinMode)
        {
            SyncButton.IsEnabled = false;
            SyncButton.Content = "Syncing…";
            try
            {
                await LoadRecycleBinAsync(loadMore: false);
            }
            finally
            {
                SyncButton.Content = "⟳  Sync";
                SyncButton.IsEnabled = true;
            }
            return;
        }

        await FlushSavesAsync();
        if (_dirty.Count > 0)
        {
            DarkDialog.Show(this, "Sync unavailable", "Resolve the pending note save before syncing.");
            return;
        }

        if (_open != null) CloseEditor();
        Keyboard.ClearFocus();
        SyncButton.IsEnabled = false;
        SyncButton.Content = "Syncing…";
        try
        {
            await RefreshFromServerAsync(forceFullSync: true);
        }
        finally
        {
            SyncButton.Content = "⟳  Sync";
            SyncButton.IsEnabled = true;
        }
    }

    private async void PersonalMode_Click(object sender, RoutedEventArgs e) => await SwitchScopeAsync(NoteScope.Personal, forceResetTab: true);

    private async void ProjectsMode_Click(object sender, RoutedEventArgs e) => await SwitchScopeAsync(NoteScope.Projects, forceResetTab: true);

    private async void WorkMode_Click(object sender, RoutedEventArgs e) => await SwitchScopeAsync(NoteScope.Work, forceResetTab: true);

    private async void VaultMode_Click(object sender, RoutedEventArgs e)
    {
        if (_isVaultMode) return;
        _lastNonVaultScope = _activeScope;
        var vaultTarget = _activeScope switch
        {
            NoteScope.Work => NoteScope.VaultWork,
            NoteScope.Projects => NoteScope.VaultProjects,
            _ => NoteScope.VaultPersonal
        };
        await SwitchScopeAsync(vaultTarget, forceResetTab: true);
    }

    private async void VaultPersonalMode_Click(object sender, RoutedEventArgs e) => await SwitchScopeAsync(NoteScope.VaultPersonal, forceResetTab: true);

    private async void VaultProjectsMode_Click(object sender, RoutedEventArgs e) => await SwitchScopeAsync(NoteScope.VaultProjects, forceResetTab: true);

    private async void VaultWorkMode_Click(object sender, RoutedEventArgs e) => await SwitchScopeAsync(NoteScope.VaultWork, forceResetTab: true);
    private async void VaultLockedMode_Click(object sender, RoutedEventArgs e) => await SwitchScopeAsync(NoteScope.VaultLocked, forceResetTab: true);

    private async void RecycleBinMode_Click(object sender, RoutedEventArgs e)
    {
        if (_open != null) CloseEditor();
        await FlushSavesAsync();
        if (_dirty.Count > 0)
        {
            DarkDialog.Show(this, "Switch unavailable", "Resolve the pending note save before opening the Recycle Bin.");
            return;
        }

        StopCardDragScroll();
        _isRecycleBinMode = true;
        SearchBox.Clear();
        ProjectsSection.Visibility = Visibility.Collapsed;
        TabsSection.Visibility = Visibility.Collapsed;
        DashboardRoot.Visibility = Visibility.Collapsed;
        EditorRoot.Visibility = Visibility.Collapsed;
        RecycleBinRoot.Visibility = Visibility.Visible;
        NewNoteButton.Visibility = Visibility.Collapsed;
        UpdateSidebarNavigationUi();
        UpdateRecycleBinGridWidth();
        await LoadRecycleBinAsync(loadMore: false);
    }

    private async Task SwitchScopeAsync(NoteScope targetScope, bool forceResetTab = false)
    {
        if (!_isRecycleBinMode && _activeScope == targetScope && !forceResetTab) return;
        if (_open != null) CloseEditor();
        await FlushSavesAsync();
        if (_dirty.Count > 0)
        {
            DarkDialog.Show(this, "Switch unavailable", "Resolve the pending note save before switching views.");
            return;
        }

        StopCardDragScroll();
        _isRecycleBinMode = false;
        RecycleBinRoot.Visibility = Visibility.Collapsed;
        DashboardRoot.Visibility = Visibility.Visible;
        NewNoteButton.Visibility = Visibility.Visible;
        _activeScope = targetScope;
        EnsureScopeLoaded(targetScope);
        if (!_isVaultMode) _lastNonVaultScope = targetScope;

        SearchBox.Clear();
        var activeDb = DatabaseForScope(targetScope);
        string configuredDefault = activeDb.GetDefaultTab();

        if (targetScope is NoteScope.Projects or NoteScope.VaultProjects)
        {
            _selKey = string.Equals(configuredDefault, "__all__", StringComparison.OrdinalIgnoreCase) ? null : configuredDefault;
            _selTabKey = null;
        }
        else if (targetScope is NoteScope.Personal or NoteScope.Work or NoteScope.VaultPersonal or NoteScope.VaultWork or NoteScope.VaultLocked)
        {
            _selKey = null;
            _selTabKey = string.Equals(configuredDefault, "__all__", StringComparison.OrdinalIgnoreCase) ? null : configuredDefault;
        }
        else
        {
            _selKey = null;
            _selTabKey = null;
        }

        ApplyActiveScopeUi();

        RefreshView();
        DashScroll.ScrollToTop();
    }

    private void ApplyActiveScopeUi()
    {
        UpdateSidebarNavigationUi();

        if (_activeScope == NoteScope.Projects)
        {
            ProjectsSection.Visibility = Visibility.Visible;
            TabsSection.Visibility = Visibility.Collapsed;
            RebuildEntries();
        }
        else if (_activeScope == NoteScope.Personal || _activeScope == NoteScope.Work)
        {
            TabsSection.Visibility = Visibility.Visible;
            ProjectsSection.Visibility = Visibility.Collapsed;
            RebuildTabEntries();
        }
        else
        {
            ProjectsSection.Visibility = Visibility.Collapsed;
            TabsSection.Visibility = Visibility.Collapsed;
        }

        if (_isVaultMode)
        {
            VaultModeSwitch.Visibility = Visibility.Visible;

            bool isVaultPersonal = _activeScope == NoteScope.VaultPersonal;
            bool isVaultProjects = _activeScope == NoteScope.VaultProjects;
            bool isVaultWork = _activeScope == NoteScope.VaultWork;
            bool isVaultLocked = _activeScope == NoteScope.VaultLocked;

            VaultPersonalButton.Background = isVaultPersonal ? (Brush)FindResource("AccentSoft") : Brushes.Transparent;
            VaultPersonalButton.Foreground = isVaultPersonal ? (Brush)FindResource("Accent") : (Brush)FindResource("TextDim");
            VaultPersonalButton.FontWeight = isVaultPersonal ? FontWeights.SemiBold : FontWeights.Normal;

            VaultProjectsButton.Background = isVaultProjects ? (Brush)FindResource("AccentSoft") : Brushes.Transparent;
            VaultProjectsButton.Foreground = isVaultProjects ? (Brush)FindResource("Accent") : (Brush)FindResource("TextDim");
            VaultProjectsButton.FontWeight = isVaultProjects ? FontWeights.SemiBold : FontWeights.Normal;

            VaultWorkButton.Background = isVaultWork ? (Brush)FindResource("AccentSoft") : Brushes.Transparent;
            VaultWorkButton.Foreground = isVaultWork ? (Brush)FindResource("Accent") : (Brush)FindResource("TextDim");
            VaultWorkButton.FontWeight = isVaultWork ? FontWeights.SemiBold : FontWeights.Normal;
            VaultLockedButton.Background = isVaultLocked ? (Brush)FindResource("AccentSoft") : Brushes.Transparent;
            VaultLockedButton.Foreground = isVaultLocked ? (Brush)FindResource("Accent") : (Brush)FindResource("TextDim");
            VaultLockedButton.FontWeight = isVaultLocked ? FontWeights.SemiBold : FontWeights.Normal;
        }
        else
        {
            VaultModeSwitch.Visibility = Visibility.Collapsed;
        }

        ViewTitle.Text = _activeScope switch
        {
            NoteScope.Personal => "Personal — " + ((TabList.SelectedItem as SidebarEntry)?.Display ?? "All notes"),
            NoteScope.Work => "Work — " + ((TabList.SelectedItem as SidebarEntry)?.Display ?? "All notes"),
            NoteScope.VaultPersonal => "Vault — Personal",
            NoteScope.VaultProjects => "Vault — Projects",
            NoteScope.VaultWork => "Vault — Work",
            NoteScope.VaultLocked => "Vault — Server Vault",
            _ => (RepoList.SelectedItem as SidebarEntry)?.Display ?? "Projects Notebook"
        };

        NotesList.ItemsSource = ActiveView;
    }

    private void UpdateSidebarNavigationUi()
    {
        SetSidebarButtonActive(PersonalNotebookButton, !_isRecycleBinMode && _activeScope == NoteScope.Personal);
        SetSidebarButtonActive(ProjectsNotebookButton, !_isRecycleBinMode && _activeScope == NoteScope.Projects);
        SetSidebarButtonActive(WorkNotebookButton, !_isRecycleBinMode && _activeScope == NoteScope.Work);
        SetSidebarButtonActive(VaultButton, !_isRecycleBinMode && _isVaultMode);
        SetSidebarButtonActive(RecycleBinButton, _isRecycleBinMode);
    }

    private void SetSidebarButtonActive(Button button, bool active)
    {
        if (button == null) return;
        if (active)
        {
            button.Background = (Brush)FindResource("AccentSoft");
            button.Foreground = (Brush)FindResource("Accent");
            button.BorderBrush = (Brush)FindResource("Accent");
        }
        else
        {
            button.ClearValue(BackgroundProperty);
            button.ClearValue(ForegroundProperty);
            button.ClearValue(BorderBrushProperty);
        }
    }

    private void NewNote_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrEmpty(SearchBox.Text))
        {
            SearchBox.Text = "";
        }
        NewNote();
    }

    private void NewNote()
    {
        if (_db == null) return;
        if (_open != null) CloseEditor();

        string defaultRepo;
        if (_activeScope == NoteScope.Projects)
            defaultRepo = _selKey ?? Database.DefaultRepoPathFor(_activeScope);
        else if (_activeScope == NoteScope.Personal || _activeScope == NoteScope.Work)
            defaultRepo = Database.EncodeRepoPathForScope(_activeScope, _selTabKey);
        else
            defaultRepo = Database.DefaultRepoPathFor(_activeScope);

        var n = new NoteVM { RepoPath = defaultRepo, IsEditingInline = true };
        n.Edited += OnEdited;
        ActiveNotes.Add(n);

        if (_activeScope == NoteScope.Projects) Recount();
        else if (_activeScope == NoteScope.Personal || _activeScope == NoteScope.Work) RecountTabs();

        RefreshView();
        DashScroll.ScrollToTop();
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (NotesList.ItemContainerGenerator.ContainerFromItem(n) is ContentPresenter cp)
            {
                cp.ApplyTemplate();
                (cp.ContentTemplate.FindName("InlineBodyBox", cp) as TextBox)?.Focus();
            }
        });
    }

    private void DashScroll_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateNotesGridWidth();
    }

    private void UpdateNotesGridWidth()
    {
        const double cardWidthWithMargin = 312.0; // 300 width + 12 right margin
        double available = DashScroll.ActualWidth;
        if (available <= 0) return;

        double contentWidth = available - 24.0;
        if (DashScroll.ComputedVerticalScrollBarVisibility == Visibility.Visible)
        {
            contentWidth -= SystemParameters.VerticalScrollBarWidth;
        }

        int cols = (int)Math.Floor(contentWidth / cardWidthWithMargin);
        if (cols < 1) cols = 1;

        NotesList.Width = cols * cardWidthWithMargin;
    }

    private static NoteVM? NoteOf(object sender) => (sender as FrameworkElement)?.DataContext as NoteVM;

    private async void CopyNote_Click(object sender, RoutedEventArgs e)
    {
        if (NoteOf(sender) is not { } n) return;

        string textToCopy = "";
        if (n.IsEditingInline)
        {
            textToCopy = n.Body ?? "";
        }
        else
        {
            if (sender is FrameworkElement fe && FindTemplateElement<FlowDocumentScrollViewer>(fe, "CardViewer") is { Document: { } cardDoc })
            {
                var tr = new System.Windows.Documents.TextRange(cardDoc.ContentStart, cardDoc.ContentEnd);
                textToCopy = tr.Text.TrimEnd('\r', '\n');
            }
            else
            {
                var fallbackDoc = MarkdownRenderer.Render(n.Body ?? "");
                var tr = new System.Windows.Documents.TextRange(fallbackDoc.ContentStart, fallbackDoc.ContentEnd);
                textToCopy = tr.Text.TrimEnd('\r', '\n');
            }
        }

        if (string.IsNullOrEmpty(textToCopy) && !string.IsNullOrEmpty(n.Title))
            textToCopy = n.Title;

        await PerformCopyFeedback(sender as Button, textToCopy, "Copied displayed text!");
    }

    private async void CopyNote_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (NoteOf(sender) is not { } n) return;

        var textToCopy = n.Body ?? "";
        if (string.IsNullOrEmpty(textToCopy) && !string.IsNullOrEmpty(n.Title))
            textToCopy = n.Title;

        await PerformCopyFeedback(sender as Button, textToCopy, "Copied raw markdown!");
    }

    private static async Task PerformCopyFeedback(Button? btn, string textToCopy, string feedbackTip)
    {
        try
        {
            Clipboard.SetDataObject(textToCopy, true);
            if (btn != null)
            {
                var oldTip = btn.ToolTip;
                btn.ToolTip = feedbackTip;
                await Task.Delay(1500);
                btn.ToolTip = oldTip;
            }
        }
        catch { }
    }

    private void ToggleQuickEdit_Click(object sender, RoutedEventArgs e)
    {
        if (NoteOf(sender) is { } n) n.IsEditingInline = !n.IsEditingInline;
    }

    private void EmptyNote_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (NoteOf(sender) is { } n)
        {
            n.IsEditingInline = true;
            e.Handled = true;
        }
    }

    private void InlineBodyBox_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is TextBox tb && tb.IsVisible)
        {
            tb.Focus();
            tb.CaretIndex = tb.Text.Length;
        }
    }

    private void InlineBodyBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape || (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Control) != 0))
        {
            if (NoteOf(sender) is { } n)
            {
                n.IsEditingInline = false;
                e.Handled = true;
            }
        }
    }

    private static T? FindTemplateElement<T>(FrameworkElement element, string name) where T : FrameworkElement
    {
        DependencyObject? current = element;
        while (current != null && current is not ContentPresenter)
        {
            current = System.Windows.Media.VisualTreeHelper.GetParent(current);
        }
        if (current is ContentPresenter cp && cp.ContentTemplate?.FindName(name, cp) is T found)
        {
            return found;
        }
        return null;
    }

    private void Expand_Click(object sender, RoutedEventArgs e)
    {
        if (NoteOf(sender) is { } n) OpenEditor(n);
    }

    private void Undo_Click(object sender, RoutedEventArgs e) => NoteOf(sender)?.UndoAi();

    private void CancelAi_Click(object sender, RoutedEventArgs e) => NoteOf(sender)?.AiCts?.Cancel();

    private async void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (NoteOf(sender) is not { } n) return;
        bool hasContent = n.Title.Length > 0 || n.Body.Trim().Length > 0;
        string deleteMessage = ActiveDatabase.IsRemoteConfigured
            ? $"“{(n.Title.Length > 0 ? n.Title : "Untitled")}” will be moved to the Recycle Bin."
            : $"“{(n.Title.Length > 0 ? n.Title : "Untitled")}” will be permanently deleted.";
        if (hasContent && !DarkDialog.Show(this, "Delete this note?", deleteMessage, "Delete", "Cancel"))
            return;
        if (_open == n) CloseEditor();
        n.AiCts?.Cancel();
        _dirty.Remove(n);
        try
        {
            if (n.Id > 0)
                await ActiveDatabase.DeleteAsync(n.Id, n.ServerUpdatedUtc);
            ActiveNotes.Remove(n);

            if (_activeScope == NoteScope.Projects) Recount();
            else if (_activeScope == NoteScope.Personal || _activeScope == NoteScope.Work) RecountTabs();

            RefreshView();
            AutoBackupService.ScheduleBackup();
        }
        catch (Exception ex)
        {
            DarkDialog.Show(this, "Could not delete note", ex.Message);
        }
    }

    // ---------- large editor ----------
    private void OpenEditor(NoteVM n)
    {
        n.IsEditingInline = false;
        _open = n;
        EditorRoot.DataContext = n;
        RepoCombo.Visibility = _activeScope == NoteScope.Projects ? Visibility.Visible : Visibility.Collapsed;
        CloseEditorButton.Content = _activeScope switch
        {
            NoteScope.Personal => "←  Personal Notebook",
            NoteScope.Work => "←  Work Notebook",
            NoteScope.VaultPersonal or NoteScope.VaultProjects or NoteScope.VaultWork or NoteScope.VaultLocked => "←  Vault",
            _ => "←  Projects Notebook"
        };
        n.PropertyChanged += OnOpenNoteChanged;
        DashboardRoot.Visibility = Visibility.Collapsed;
        EditorRoot.Visibility = Visibility.Visible;
        UpdatePreview();
        EditorBox.Focus();
        EditorBox.CaretIndex = EditorBox.Text.Length;
    }

    private void CloseEditor()
    {
        if (_open == null) return;
        _open.PropertyChanged -= OnOpenNoteChanged;
        _open = null;
        EditorRoot.DataContext = null;
        RepoCombo.Visibility = Visibility.Visible;
        EditorRoot.Visibility = Visibility.Collapsed;
        DashboardRoot.Visibility = Visibility.Visible;
        _ = FlushSavesAsync();
        RefreshView();
    }

    private void CloseEditor_Click(object sender, RoutedEventArgs e) => CloseEditor();

    private void OnOpenNoteChanged(object? s, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(NoteVM.Body)) { _previewTimer.Stop(); _previewTimer.Start(); }
    }

    private void EditorBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_open != null)
        {
            _previewTimer.Stop();
            _previewTimer.Start();
        }
    }

    private void NoteTextBox_CanPaste(object sender, CanExecuteRoutedEventArgs e)
    {
        if (sender is TextBox tb && !tb.IsReadOnly)
        {
            bool canPaste = false;
            try
            {
                canPaste = NoteImageStore.HasClipboardImage() || Clipboard.ContainsText();
            }
            catch
            {
                // Clipboard may be temporarily locked by another process.
            }
            e.CanExecute = canPaste;
            e.Handled = true;
        }
    }

    private void NoteTextBox_Paste(object sender, ExecutedRoutedEventArgs e)
    {
        if (sender is not TextBox tb || tb.IsReadOnly) return;

        if (NoteImageStore.HasClipboardImage() && PasteImageIntoTextBox(tb))
        {
            e.Handled = true;
            return;
        }

        try
        {
            if (Clipboard.ContainsText())
            {
                tb.Paste();
                e.Handled = true;
            }
        }
        catch
        {
            // Clipboard may be temporarily locked by another process.
        }
    }

    private bool PasteImageIntoTextBox(TextBox tb)
    {
        var imageId = NoteImageStore.SaveClipboardImage();
        if (string.IsNullOrEmpty(imageId)) return false;

        if (tb.DataContext is NoteVM note)
        {
            var ids = NoteImageStore.ExtractImageIds(note.Body);
            ids.Add(imageId);
            note.Body = NoteImageStore.CombineBodyAndImages(note.EditableBody, ids);
            if (_open == note)
            {
                UpdatePreview();
                RefreshEditorAttachments();
            }
        }
        else
        {
            int selStart = tb.SelectionStart;
            int selLength = tb.SelectionLength;
            string text = tb.Text ?? "";
            string prefix = selStart > 0 && text[selStart - 1] != '\n' ? "\n" : "";
            string markdown = $"{prefix}![image](xreponotes-image://{imageId})\n";

            tb.Text = string.Concat(text.AsSpan(0, selStart), markdown, text.AsSpan(selStart + selLength));
            tb.CaretIndex = selStart + markdown.Length;
        }

        _ = NoteImageStore.UploadImageAsync(imageId);
        return true;
    }

    private void UpdatePreview()
    {
        var text = _open != null ? _open.Body : "";
        Preview.Document = MarkdownRenderer.Render(
            text,
            onImageClick: imageId => _ = OpenImageLightboxForOpenNoteAsync(imageId));
        RefreshEditorAttachments();
    }

    private void AddImage_Click(object sender, RoutedEventArgs e)
    {
        if (_open == null) return;
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Attach image(s)",
            Multiselect = true,
            Filter = "Images (*.png;*.jpg;*.jpeg;*.gif;*.bmp;*.webp)|*.png;*.jpg;*.jpeg;*.gif;*.bmp;*.webp|All files (*.*)|*.*"
        };
        if (dlg.ShowDialog(this) == true && dlg.FileNames.Length > 0)
        {
            AttachImageFilesToOpenNote(dlg.FileNames);
        }
    }

    private void EditorRoot_PreviewDragOver(object sender, DragEventArgs e)
    {
        if (_open != null && e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            if (e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Any(NoteImageStore.IsSupportedImageFile))
            {
                e.Effects = DragDropEffects.Copy;
                e.Handled = true;
                return;
            }
        }
    }

    private void EditorRoot_PreviewDrop(object sender, DragEventArgs e)
    {
        if (_open == null || !e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] files) return;
        var imageFiles = files.Where(f => File.Exists(f) && NoteImageStore.IsSupportedImageFile(f)).ToArray();
        if (imageFiles.Length == 0) return;
        AttachImageFilesToOpenNote(imageFiles);
        e.Handled = true;
    }

    private void AttachImageFilesToOpenNote(IEnumerable<string> filePaths)
    {
        if (_open == null) return;
        var ids = NoteImageStore.ExtractImageIds(_open.Body);
        var added = new List<string>();
        foreach (var path in filePaths)
        {
            var id = NoteImageStore.SaveImageFile(path);
            if (!string.IsNullOrEmpty(id))
            {
                ids.Add(id);
                added.Add(id);
            }
        }
        if (added.Count == 0) return;
        _open.Body = NoteImageStore.CombineBodyAndImages(_open.EditableBody, ids);
        UpdatePreview();
        foreach (var id in added)
            _ = NoteImageStore.UploadImageAsync(id);
    }

    private void RefreshEditorAttachments()
    {
        EditorAttachmentsPanel.Children.Clear();
        if (_open == null)
        {
            EditorAttachmentsBorder.Visibility = Visibility.Collapsed;
            return;
        }

        var ids = NoteImageStore.ExtractImageIds(_open.Body);
        if (ids.Count == 0)
        {
            EditorAttachmentsBorder.Visibility = Visibility.Collapsed;
            return;
        }

        EditorAttachmentsHeader.Text = $"Attachments ({ids.Count}) — click image to zoom";
        EditorAttachmentsBorder.Visibility = Visibility.Visible;

        for (int i = 0; i < ids.Count; i++)
        {
            var imageId = ids[i];
            int displayIndex = i + 1;

            var card = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(0x1A, 0x1A, 0x1E)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(0x2C, 0x2C, 0x33)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(8),
                Margin = new Thickness(0, 0, 8, 8)
            };

            var stack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

            var thumbBorder = new Border
            {
                Width = 52,
                Height = 52,
                CornerRadius = new CornerRadius(6),
                ClipToBounds = true,
                Background = new SolidColorBrush(Color.FromRgb(0x12, 0x12, 0x14)),
                Cursor = Cursors.Hand,
                ToolTip = "Click to zoom and pan"
            };
            var thumbImg = new Image { Stretch = Stretch.UniformToFill };
            thumbBorder.Child = thumbImg;

            var cached = NoteImageStore.TryGetCachedThumbnail(imageId);
            if (cached != null)
            {
                thumbImg.Source = cached;
            }
            else
            {
                _ = Task.Run(async () =>
                {
                    var loaded = await NoteImageStore.LoadThumbnailAsync(imageId).ConfigureAwait(false);
                    if (loaded != null)
                        _ = Dispatcher.BeginInvoke(() => thumbImg.Source = loaded);
                });
            }

            thumbBorder.MouseLeftButtonUp += async (_, _) => await OpenImageLightboxForOpenNoteAsync(imageId);
            stack.Children.Add(thumbBorder);

            var info = new StackPanel { Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            info.Children.Add(new TextBlock
            {
                Text = $"Image {displayIndex} ({(imageId.Length > 6 ? imageId[..6] : imageId)})",
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromRgb(0xF4, 0xF4, 0xF5))
            });

            var actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };

            var ocrBtn = new Button
            {
                Content = "To Text",
                ToolTip = "Extract text from image (OCR) and add to note",
                FontSize = 11,
                Padding = new Thickness(8, 2, 8, 2),
                Margin = new Thickness(0, 0, 4, 0),
                Cursor = Cursors.Hand
            };
            ocrBtn.Click += async (_, _) =>
            {
                ocrBtn.IsEnabled = false;
                ocrBtn.Content = "OCR…";
                try
                {
                    await ExtractImageTextIntoOpenNoteAsync(imageId);
                }
                finally
                {
                    ocrBtn.IsEnabled = true;
                    ocrBtn.Content = "To Text";
                }
            };
            actions.Children.Add(ocrBtn);

            var delBtn = new Button
            {
                Content = "Delete",
                ToolTip = "Delete attachment and image",
                FontSize = 11,
                Padding = new Thickness(8, 2, 8, 2),
                Foreground = new SolidColorBrush(Color.FromRgb(0xEF, 0x44, 0x44)),
                Cursor = Cursors.Hand
            };
            delBtn.Click += (_, _) => DeleteAttachmentFromOpenNote(imageId);
            actions.Children.Add(delBtn);

            info.Children.Add(actions);
            stack.Children.Add(info);
            card.Child = stack;
            EditorAttachmentsPanel.Children.Add(card);
        }
    }

    private Task OpenImageLightboxForOpenNoteAsync(string imageId)
        => _open != null ? OpenImageLightboxForNoteAsync(_open, imageId) : Task.CompletedTask;

    public async Task OpenImageLightboxForNoteAsync(NoteVM note, string imageId)
    {
        var bmp = await NoteImageStore.LoadImageAsync(imageId) ?? NoteImageStore.TryGetCachedThumbnail(imageId);
        if (bmp == null)
        {
            DarkDialog.Show(this, "Image unavailable", "Could not load image.");
            return;
        }
        var allIds = NoteImageStore.ExtractImageIds(note.Body);
        var win = new ImageLightboxWindow(
            imageId,
            bmp,
            onTextExtracted: text => AppendExtractedTextToNote(note, text),
            onDelete: id => DeleteAttachmentFromNote(note, id),
            allImageIds: allIds)
        {
            Owner = this
        };
        win.ShowDialog();
    }

    private async Task ExtractImageTextIntoOpenNoteAsync(string imageId)
    {
        var original = await NoteImageStore.GetOriginalImageAsync(imageId);
        if (original == null)
        {
            DarkDialog.Show(this, "OCR unavailable", "Could not load image data for OCR.");
            return;
        }
        try
        {
            var text = await ImageOcrService.ExtractTextAsync(original.Value.Bytes);
            if (string.IsNullOrWhiteSpace(text))
            {
                DarkDialog.Show(this, "No text found", "No readable text was detected in this image.");
                return;
            }
            AppendExtractedTextToOpenNote(text);
        }
        catch (Exception ex)
        {
            DarkDialog.Show(this, "OCR failed", ex.Message);
        }
    }

    private void AppendExtractedTextToOpenNote(string extractedText)
    {
        if (_open != null)
            AppendExtractedTextToNote(_open, extractedText);
    }

    private void AppendExtractedTextToNote(NoteVM note, string extractedText)
    {
        if (string.IsNullOrWhiteSpace(extractedText)) return;
        var clean = note.EditableBody;
        note.EditableBody = string.IsNullOrWhiteSpace(clean)
            ? extractedText.Trim()
            : $"{clean.TrimEnd()}\n\n{extractedText.Trim()}";
        if (ReferenceEquals(note, _open))
            UpdatePreview();
    }

    private void DeleteAttachmentFromOpenNote(string imageId)
    {
        if (_open != null)
            DeleteAttachmentFromNote(_open, imageId);
    }

    private void DeleteAttachmentFromNote(NoteVM note, string imageId)
    {
        note.Body = NoteImageStore.RemoveImageReference(note.Body, imageId);
        if (ReferenceEquals(note, _open))
            UpdatePreview();
        _ = NoteImageStore.DeleteImageAsync(imageId);
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && _open != null && !RepoCombo.IsDropDownOpen) { CloseEditor(); e.Handled = true; }
        else if (e.Key == Key.N && Keyboard.Modifiers == ModifierKeys.Control) { NewNote(); e.Handled = true; }
    }

    // ---------- settings ----------
    private async void Settings_Click(object sender, RoutedEventArgs e)
    {
        if (_db == null) return;
        await FlushSavesAsync();

        var w = new SettingsWindow(_db) { Owner = this };
        if (w.ShowDialog() == true)
        {
            SyncRemoteDbSettings();
            await ReloadReposAsync();
            if (_isRecycleBinMode)
            {
                await LoadRecycleBinAsync(loadMore: false);
                return;
            }
            if (_open == null && _dirty.Count > 0 && !_hasSyncConflict)
            {
                var sync = await ActiveDatabase.SyncDeltaAsync(forceFullSync: true);
                if (string.IsNullOrWhiteSpace(ActiveDatabase.LastRemoteError))
                {
                    _dirty.Clear();
                    if (sync.HasChanges && sync.Notes != null)
                        MergeServerNotes(ActiveNotes, sync.Notes, _activeScope);
                }
                else
                {
                    DarkDialog.Show(this, "Notes still need syncing", ActiveDatabase.LastRemoteError);
                }
            }
            else if (_open == null && _dirty.Count == 0)
            {
                await RefreshFromServerAsync(forceFullSync: true);
            }
        }
    }

    // ---------- card drag-selection scroll & vault move ----------
    private static readonly PropertyInfo? SelectionAnchorProp =
        typeof(TextSelection).GetProperty("AnchorPosition", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly PropertyInfo? SelectionTextViewProp =
        typeof(TextSelection).GetProperty("TextView", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly Type? TextViewInterfaceType =
        typeof(TextSelection).Assembly.GetType("System.Windows.Documents.ITextView");
    private static readonly PropertyInfo? TextViewRenderScopeProp =
        TextViewInterfaceType?.GetProperty("RenderScope");
    private static readonly MethodInfo? TextViewGetPosMethod =
        TextViewInterfaceType?.GetMethod("GetTextPositionFromPoint");

    private void CardViewer_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        if (e.OriginalSource is DependencyObject src &&
            (FindVisualParent<System.Windows.Controls.Primitives.ScrollBar>(src) != null || src is Image))
            return;

        _dragCardViewer = sender as FlowDocumentScrollViewer;
        _isSelectingCardText = _dragCardViewer != null;
        _cardDragScrollTimer.Stop();
    }

    private void CardViewer_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (!_isSelectingCardText || _dragCardViewer != sender) return;
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            StopCardDragScroll();
            return;
        }

        var pos = e.GetPosition(_dragCardViewer);
        if (pos.Y < 8 || pos.Y > _dragCardViewer.ActualHeight - 8)
        {
            if (!_cardDragScrollTimer.IsEnabled)
                _cardDragScrollTimer.Start();
        }
        else
        {
            _cardDragScrollTimer.Stop();
        }
    }

    private void CardViewer_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e) => StopCardDragScroll();

    private void CardViewer_LostMouseCapture(object sender, MouseEventArgs e)
    {
        if (Mouse.LeftButton != MouseButtonState.Pressed)
            StopCardDragScroll();
    }

    private void CardViewer_RequestBringIntoView(object sender, RequestBringIntoViewEventArgs e)
    {
        e.Handled = true;
    }

    private void StopCardDragScroll()
    {
        _cardDragScrollTimer.Stop();
        _isSelectingCardText = false;
        _dragCardViewer = null;
    }

    private void CardDragScrollTimer_Tick(object? sender, EventArgs e)
    {
        if (_dragCardViewer == null || Mouse.LeftButton != MouseButtonState.Pressed)
        {
            StopCardDragScroll();
            return;
        }

        var sv = FindVisualChild<ScrollViewer>(_dragCardViewer);
        if (sv == null || sv.ScrollableHeight <= 0)
        {
            _cardDragScrollTimer.Stop();
            return;
        }

        var pos = Mouse.GetPosition(_dragCardViewer);
        double delta;
        if (pos.Y < 8)
            delta = -Math.Clamp((8 - pos.Y) * 0.45, 6, 28);
        else if (pos.Y > _dragCardViewer.ActualHeight - 8)
            delta = Math.Clamp((pos.Y - (_dragCardViewer.ActualHeight - 8)) * 0.45, 6, 28);
        else
        {
            _cardDragScrollTimer.Stop();
            return;
        }

        double newOffset = Math.Clamp(sv.VerticalOffset + delta, 0, sv.ScrollableHeight);
        if (Math.Abs(newOffset - sv.VerticalOffset) > 0.1)
        {
            sv.ScrollToVerticalOffset(newOffset);
            sv.UpdateLayout();
        }
        ExtendSelectionToMouse(_dragCardViewer, sv, pos.Y < 8);
    }

    private static void ExtendSelectionToMouse(FlowDocumentScrollViewer viewer, ScrollViewer sv, bool draggingUp)
    {
        try
        {
            var sel = viewer.Selection;
            var anchor = (SelectionAnchorProp?.GetValue(sel) as TextPointer) ?? sel.Start;
            var textView = SelectionTextViewProp?.GetValue(sel);
            if (textView == null || anchor == null || TextViewRenderScopeProp == null || TextViewGetPosMethod == null)
                return;

            if (TextViewRenderScopeProp.GetValue(textView) is not UIElement renderScope)
                return;

            var pt = Mouse.GetPosition(renderScope);
            pt.X = Math.Clamp(pt.X, 0, Math.Max(0, renderScope.RenderSize.Width - 1));
            double minY = sv.VerticalOffset + 2;
            double maxY = Math.Max(minY, sv.VerticalOffset + sv.ViewportHeight - 2);
            pt.Y = draggingUp
                ? Math.Clamp(pt.Y, 0, minY)
                : Math.Clamp(pt.Y, minY, Math.Min(maxY, Math.Max(minY, renderScope.RenderSize.Height - 1)));

            if (TextViewGetPosMethod.Invoke(textView, [pt, true]) is TextPointer target)
                sel.Select(anchor, target);
        }
        catch { }
    }

    private static T? FindVisualParent<T>(DependencyObject? child) where T : DependencyObject
    {
        while (child != null)
        {
            if (child is T match) return match;
            if (child is not Visual and not System.Windows.Media.Media3D.Visual3D) return null;
            child = VisualTreeHelper.GetParent(child);
        }
        return null;
    }

    private static T? FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(parent);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match) return match;
            var nested = FindVisualChild<T>(child);
            if (nested != null) return nested;
        }
        return null;
    }

    private void CardViewer_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        e.Handled = true;
        var src = (sender as FrameworkElement) ?? (e.Source as FrameworkElement);
        if (src == null || NoteOf(src) is not { } note) return;

        var menu = BuildNoteContextMenu(note, includeCopySelectAll: true);
        menu.PlacementTarget = src;
        menu.IsOpen = true;
    }

    private void CardMoveMenu_Click(object sender, RoutedEventArgs e)
    {
        if (NoteOf(sender) is not { } note) return;
        ShowMoveMenu(sender as FrameworkElement, note);
    }

    private void EditorMoveMenu_Click(object sender, RoutedEventArgs e)
    {
        if (_open is not { } note) return;
        ShowMoveMenu(sender as FrameworkElement, note);
    }

    private List<string> GetAllTabsForScope(NoteScope scope)
    {
        var db = DatabaseForScope(scope);
        var notes = NotesForScope(scope);
        var tabs = db.GetCustomTabs();
        var known = new HashSet<string>(tabs, StringComparer.OrdinalIgnoreCase);

        foreach (var tab in notes
                     .Select(n => Database.GetTabNameForScope(scope, n.RepoPath))
                     .Where(t => !string.IsNullOrEmpty(t) && !known.Contains(t))
                     .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            tabs.Add(tab);
        }
        return tabs;
    }

    private void ShowMoveMenu(FrameworkElement? targetElement, NoteVM note)
    {
        if (targetElement == null) return;
        var menu = BuildNoteContextMenu(note, includeCopySelectAll: false);
        menu.PlacementTarget = targetElement;
        menu.IsOpen = true;
    }

    private ContextMenu BuildNoteContextMenu(NoteVM note, bool includeCopySelectAll)
    {
        var menu = new ContextMenu();
        var currentScope = ScopeForNote(note);

        if (includeCopySelectAll)
        {
            var copyItem = new MenuItem { Header = "Copy", Command = System.Windows.Input.ApplicationCommands.Copy };
            menu.Items.Add(copyItem);

            var selectAllItem = new MenuItem { Header = "Select All", Command = System.Windows.Input.ApplicationCommands.SelectAll };
            menu.Items.Add(selectAllItem);

            menu.Items.Add(new Separator());
        }

        bool isVaultNote = currentScope is NoteScope.VaultPersonal or NoteScope.VaultProjects or NoteScope.VaultWork or NoteScope.VaultLocked;
        if (isVaultNote)
        {
            var restoreTargetScope = currentScope switch
            {
                NoteScope.VaultProjects => NoteScope.Projects,
                NoteScope.VaultWork => NoteScope.Work,
                _ => NoteScope.Personal
            };
            var restoreScopeName = restoreTargetScope switch
            {
                NoteScope.Projects => "Projects Notebook",
                NoteScope.Work => "Work Notebook",
                _ => "Personal Notebook"
            };
            var restoreItem = new MenuItem { Header = $"↩ Restore to {restoreScopeName}" };
            restoreItem.Click += async (_, _) => await MoveNoteToScopeAsync(note, restoreTargetScope);
            menu.Items.Add(restoreItem);
            menu.Items.Add(new Separator());
        }

        // 1. Personal Notebook Submenu
        var personalMenu = new MenuItem { Header = "📓 Personal Notebook" };
        var personalTabs = GetAllTabsForScope(NoteScope.Personal);
        AddTabSubmenuItems(personalMenu, note, NoteScope.Personal, personalTabs);
        menu.Items.Add(personalMenu);

        // 2. Projects Notebook Submenu
        var projectsMenu = new MenuItem { Header = "📁 Projects Notebook" };
        var projectsAllItem = new MenuItem
        {
            Header = "General",
            IsEnabled = !(currentScope == NoteScope.Projects && (string.IsNullOrEmpty(note.RepoPath) || string.Equals(note.RepoPath, Database.ProjectsRepoPath, StringComparison.OrdinalIgnoreCase)))
        };
        projectsAllItem.Click += async (_, _) => await MoveNoteToScopeAsync(note, NoteScope.Projects, "");
        projectsMenu.Items.Add(projectsAllItem);

        if (_repos.Count > 0)
        {
            projectsMenu.Items.Add(new Separator());
            foreach (var repoPath in _repos)
            {
                var repoName = Path.GetFileName(repoPath);
                var repoItem = new MenuItem
                {
                    Header = repoName,
                    IsEnabled = !(currentScope == NoteScope.Projects && string.Equals(note.RepoPath, repoPath, StringComparison.OrdinalIgnoreCase))
                };
                repoItem.Click += async (_, _) => await MoveNoteToScopeAsync(note, NoteScope.Projects, repoPath);
                projectsMenu.Items.Add(repoItem);
            }
        }
        menu.Items.Add(projectsMenu);

        // 3. Work Notebook Submenu
        var workMenu = new MenuItem { Header = "💼 Work Notebook" };
        var workTabs = GetAllTabsForScope(NoteScope.Work);
        AddTabSubmenuItems(workMenu, note, NoteScope.Work, workTabs);
        menu.Items.Add(workMenu);

        menu.Items.Add(new Separator());

        // 4. Vault options
        var vaultPersonalItem = new MenuItem { Header = "🔒 Vault — Personal", IsEnabled = currentScope != NoteScope.VaultPersonal };
        vaultPersonalItem.Click += async (_, _) => await MoveNoteToScopeAsync(note, NoteScope.VaultPersonal);
        menu.Items.Add(vaultPersonalItem);

        var vaultProjectsItem = new MenuItem { Header = "🔒 Vault — Projects", IsEnabled = currentScope != NoteScope.VaultProjects };
        vaultProjectsItem.Click += async (_, _) => await MoveNoteToScopeAsync(note, NoteScope.VaultProjects);
        menu.Items.Add(vaultProjectsItem);

        var vaultWorkItem = new MenuItem { Header = "🔒 Vault — Work", IsEnabled = currentScope != NoteScope.VaultWork };
        vaultWorkItem.Click += async (_, _) => await MoveNoteToScopeAsync(note, NoteScope.VaultWork);
        menu.Items.Add(vaultWorkItem);
        var vaultLockedItem = new MenuItem { Header = "🔒 Vault — Server Vault", IsEnabled = currentScope != NoteScope.VaultLocked };
        vaultLockedItem.Click += async (_, _) => await MoveNoteToScopeAsync(note, NoteScope.VaultLocked);
        menu.Items.Add(vaultLockedItem);

        return menu;
    }

    private void AddTabSubmenuItems(MenuItem parentMenu, NoteVM note, NoteScope targetScope, List<string> customTabs)
    {
        var currentScope = ScopeForNote(note);
        var currentTab = Database.GetTabNameForScope(currentScope, note.RepoPath);

        var generalItem = new MenuItem
        {
            Header = "General",
            IsEnabled = !(currentScope == targetScope && currentTab == "")
        };
        generalItem.Click += async (_, _) => await MoveNoteToScopeAsync(note, targetScope, "");
        parentMenu.Items.Add(generalItem);

        if (customTabs.Count > 0)
        {
            parentMenu.Items.Add(new Separator());
            foreach (var tab in customTabs)
            {
                var tabItem = new MenuItem
                {
                    Header = tab,
                    IsEnabled = !(currentScope == targetScope && string.Equals(currentTab, tab, StringComparison.OrdinalIgnoreCase))
                };
                tabItem.Click += async (_, _) => await MoveNoteToScopeAsync(note, targetScope, tab);
                parentMenu.Items.Add(tabItem);
            }
        }

        parentMenu.Items.Add(new Separator());
        var newTabItem = new MenuItem { Header = "＋ Create new tab…" };
        newTabItem.Click += async (_, _) =>
        {
            var newTabName = DarkInputDialog.Show(this, "New Tab", $"Enter name for new tab in {parentMenu.Header}:");
            if (!string.IsNullOrWhiteSpace(newTabName))
            {
                var targetDb = DatabaseForScope(targetScope);
                targetDb.AddCustomTab(newTabName);
                await MoveNoteToScopeAsync(note, targetScope, newTabName);
            }
        };
        parentMenu.Items.Add(newTabItem);
    }

    private void MoveToPersonal_Click(object sender, RoutedEventArgs e)
    {
        if (GetNoteAndTargetElementFromMenuItem(sender) is (var note, var target) && note != null)
            ShowMoveMenu(target ?? this, note);
    }

    private void MoveToWork_Click(object sender, RoutedEventArgs e)
    {
        if (GetNoteAndTargetElementFromMenuItem(sender) is (var note, var target) && note != null)
            ShowMoveMenu(target ?? this, note);
    }

    private async void MoveToProjects_Click(object sender, RoutedEventArgs e) => await TriggerMoveFromMenuItemAsync(sender, NoteScope.Projects);
    private async void MoveToVaultPersonal_Click(object sender, RoutedEventArgs e) => await TriggerMoveFromMenuItemAsync(sender, NoteScope.VaultPersonal);
    private async void MoveToVaultProjects_Click(object sender, RoutedEventArgs e) => await TriggerMoveFromMenuItemAsync(sender, NoteScope.VaultProjects);
    private async void MoveToVaultWork_Click(object sender, RoutedEventArgs e) => await TriggerMoveFromMenuItemAsync(sender, NoteScope.VaultWork);

    private static ContextMenu? GetParentContextMenu(MenuItem menuItem)
    {
        DependencyObject current = menuItem;
        while (current != null)
        {
            if (current is ContextMenu cm) return cm;
            if (current is MenuItem mi) current = mi.Parent;
            else break;
        }
        return null;
    }

    private (NoteVM? note, FrameworkElement? target) GetNoteAndTargetElementFromMenuItem(object sender)
    {
        if (sender is MenuItem mi)
        {
            var cm = GetParentContextMenu(mi);
            if (cm?.PlacementTarget is FrameworkElement target)
            {
                var note = NoteOf(target);
                if (note != null) return (note, target);
            }
        }
        return (_open, sender as FrameworkElement);
    }

    private async Task TriggerMoveFromMenuItemAsync(object sender, NoteScope targetScope)
    {
        var note = NoteOf(sender);
        if (note == null && sender is MenuItem mi)
        {
            var cm = GetParentContextMenu(mi);
            if (cm?.PlacementTarget is FrameworkElement target)
            {
                note = NoteOf(target);
            }
        }
        note ??= _open;
        if (note != null) await MoveNoteToScopeAsync(note, targetScope);
    }

    private async Task MoveNoteToScopeAsync(NoteVM note, NoteScope targetScope, string? targetTab = null)
    {
        note.IsEditingInline = false;
        var fromScope = ScopeForNote(note);
        bool isFromVault = fromScope is NoteScope.VaultPersonal or NoteScope.VaultProjects or NoteScope.VaultWork or NoteScope.VaultLocked;
        bool isToVault = targetScope is NoteScope.VaultPersonal or NoteScope.VaultProjects or NoteScope.VaultWork or NoteScope.VaultLocked;

        await FlushSavesAsync();
        if (_dirty.Count > 0)
        {
            DarkDialog.Show(this, "Move unavailable", "Resolve the pending note save before moving this note.");
            return;
        }

        var sourceDb = DatabaseForScope(fromScope);
        var targetDb = DatabaseForScope(targetScope);
        var sourceNotes = NotesForScope(fromScope);
        var targetNotes = NotesForScope(targetScope);

        if (!string.IsNullOrWhiteSpace(targetTab) && !Database.IsSpecialScopeRepoPath(targetTab))
        {
            targetDb.AddCustomTab(targetTab);
        }

        string targetRepoPath;
        if (isToVault)
        {
            targetRepoPath = Database.EncodeVaultRepoPath(targetScope, targetTab ?? note.RepoPath);
        }
        else if (isFromVault && targetTab == null)
        {
            targetRepoPath = Database.RestoreRepoPathFromVault(targetScope, note.RepoPath);
        }
        else if (targetScope is NoteScope.Personal or NoteScope.Work)
        {
            targetRepoPath = Database.EncodeRepoPathForScope(targetScope, targetTab);
        }
        else if (targetScope == NoteScope.Projects)
        {
            targetRepoPath = string.IsNullOrWhiteSpace(targetTab)
                ? Database.DefaultRepoPathFor(targetScope)
                : targetTab;
        }
        else
        {
            targetRepoPath = targetTab ?? "";
        }

        var previousRepoPath = note.RepoPath;
        note.SetRepoPathSilent(targetRepoPath);
        try
        {
            if (note.Id > 0)
            {
                if (targetDb.IsRemoteConfigured)
                {
                    await targetDb.UpdateAsync(note);
                    await Task.Run(() =>
                    {
                        targetDb.UpsertLocalCache(note);
                        if (fromScope != targetScope) sourceDb.DeleteLocalOnly(note.Id);
                    });
                }
                else
                {
                    if (fromScope != targetScope)
                    {
                        long oldId = note.Id;
                        note.Id = targetDb.InsertLocalOnly(note);
                        sourceDb.DeleteLocalOnly(oldId);
                    }
                    else
                    {
                        await sourceDb.UpdateAsync(note);
                    }
                }
            }

            if (fromScope != targetScope)
            {
                sourceNotes.Remove(note);
                targetNotes.Add(note);
            }

            _dirty.Remove(note);

            if (targetScope == NoteScope.Projects || fromScope == NoteScope.Projects)
                RebuildEntries();
            else
                RebuildTabEntries();

            RefreshView();
            AutoBackupService.ScheduleBackup();
        }
        catch (Exception ex)
        {
            note.SetRepoPathSilent(previousRepoPath);
            DarkDialog.Show(this, "Could not move note", ex.Message);
        }
    }

    // ---------- AI ----------
    private async void Ai_Click(object sender, RoutedEventArgs e)
    {
        if (NoteOf(sender) is not { } n || n.IsBusy) return;

        if (string.IsNullOrWhiteSpace(n.EditableBody))
        {
            DarkDialog.Show(this, "Nothing to format", "Add some text to the note first.");
            return;
        }

        var url = _db.GetSetting("ai_url").Trim();
        var model = _db.GetSetting("ai_model").Trim();
        if (model.Length == 0) model = _db.GetSetting("model").Trim();

        var key = _db.GetSecret("ai_key");
        if (key.Length == 0) key = _db.GetSecret("gemini");
        if (key.Length == 0) key = Environment.GetEnvironmentVariable("GEMINI_API_KEY") ?? "";

        if (string.IsNullOrWhiteSpace(url) && string.IsNullOrWhiteSpace(key))
        {
            if (DarkDialog.Show(this, "AI Configuration Needed",
                "To format notes with AI, please configure your AI server URL or API key in Settings.",
                "Open settings", "Cancel"))
            {
                Settings_Click(this, new RoutedEventArgs());
            }
            return;
        }

        if (!string.IsNullOrWhiteSpace(url) && string.IsNullOrWhiteSpace(model))
        {
            if (DarkDialog.Show(this, "AI Model Name Needed",
                "Please specify the AI model name in Settings (e.g. fast-agent:3b).",
                "Open settings", "Cancel"))
            {
                Settings_Click(this, new RoutedEventArgs());
            }
            return;
        }

        var sent = n.Body;
        var textToFormat = n.EditableBody;
        var preservedImageIds = NoteImageStore.ExtractImageIds(sent);
        n.AiCts = new CancellationTokenSource();
        n.BusyText = "Formatting with AI…";
        n.IsBusy = true;
        try
        {
            var md = await AiFormatter.FormatAsync(url, key, model, textToFormat, n.AiCts.Token);
            if (n.Body != sent) throw new AiException("The note changed while the AI was working, so the result was discarded.");
            var cleanMd = NoteImageStore.StripInternalImageMarkdown(md);
            var combined = NoteImageStore.CombineBodyAndImages(cleanMd, preservedImageIds);
            n.ApplyAi(combined);
            if (ReferenceEquals(n, _open))
                UpdatePreview();
        }
        catch (OperationCanceledException) { }
        catch (AiException ex) { DarkDialog.Show(this, "AI formatting didn't apply", ex.Message); }
        catch (Exception ex) { DarkDialog.Show(this, "AI formatting failed", ex.Message); }
        finally
        {
            n.IsBusy = false;
            n.AiCts?.Dispose();
            n.AiCts = null;
        }
    }

    // ---------- Recycle Bin ----------
    private bool RecycleBinFilter(object o)
    {
        var n = (RecycleBinNote)o;
        var q = SearchBox?.Text.Trim() ?? "";
        return q.Length == 0
            || n.Title.Contains(q, StringComparison.OrdinalIgnoreCase)
            || n.Body.Contains(q, StringComparison.OrdinalIgnoreCase)
            || n.SourceLabel.Contains(q, StringComparison.OrdinalIgnoreCase);
    }

    private void RecycleBinScroll_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateRecycleBinGridWidth();

    private void UpdateRecycleBinGridWidth()
    {
        const double cardWidthWithMargin = 312.0;
        double available = RecycleBinScroll.ActualWidth;
        if (available <= 0) return;

        double contentWidth = available - 24.0;
        if (RecycleBinScroll.ComputedVerticalScrollBarVisibility == Visibility.Visible)
            contentWidth -= SystemParameters.VerticalScrollBarWidth;

        int cols = Math.Max(1, (int)Math.Floor(contentWidth / cardWidthWithMargin));
        RecycleBinList.Width = cols * cardWidthWithMargin;
    }

    private void UpdateRecycleBinUi()
    {
        var visibleCount = _recycleBinView.Count;
        RecycleBinCount.Text = _recycleBinTotalCount == 0
            ? "Empty"
            : _recycleBinNotes.Count < _recycleBinTotalCount
                ? $"Showing {_recycleBinNotes.Count} of {_recycleBinTotalCount}"
                : $"{_recycleBinTotalCount} note{(_recycleBinTotalCount == 1 ? "" : "s")}";

        RecycleBinRetentionText.Text = _recycleBinRetentionDays == 0
            ? "Kept indefinitely"
            : $"Kept for {_recycleBinRetentionDays} day{(_recycleBinRetentionDays == 1 ? "" : "s")}";

        EmptyRecycleBinButton.IsEnabled = !_loadingRecycleBin && _recycleBinTotalCount > 0;
        RefreshRecycleBinButton.IsEnabled = !_loadingRecycleBin;

        bool showLoadMore = _recycleBinHasMore && _recycleBinNotes.Count > 0;
        LoadOlderRecycleBinPanel.Visibility = showLoadMore ? Visibility.Visible : Visibility.Collapsed;
        LoadOlderRecycleBinButton.IsEnabled = !_loadingRecycleBin;
        LoadOlderRecycleBinButton.Content = _recycleBinOlderCount > 0
            ? $"Load older 30 days ({_recycleBinOlderCount} older)"
            : "Load older 30 days";

        if (visibleCount == 0 && !_loadingRecycleBin)
        {
            RecycleBinEmptyState.Visibility = Visibility.Visible;
            if (!string.IsNullOrWhiteSpace(SearchBox?.Text))
            {
                RecycleBinEmptyTitle.Text = "No matching recycled notes";
                RecycleBinEmptySubtitle.Text = _recycleBinHasMore
                    ? "Try clearing the search or loading older deleted notes."
                    : "Try a different search term.";
                RecycleBinEmptyLoadOlderButton.Visibility = _recycleBinHasMore ? Visibility.Visible : Visibility.Collapsed;
                RecycleBinEmptyLoadOlderButton.Content = LoadOlderRecycleBinButton.Content;
            }
            else if (_recycleBinOlderCount > 0)
            {
                RecycleBinEmptyTitle.Text = "No deleted notes in the last 30 days";
                RecycleBinEmptySubtitle.Text = $"{_recycleBinOlderCount} older deleted note{(_recycleBinOlderCount == 1 ? "" : "s")} available in the Recycle Bin.";
                RecycleBinEmptyLoadOlderButton.Visibility = Visibility.Visible;
                RecycleBinEmptyLoadOlderButton.Content = $"Load older 30 days ({_recycleBinOlderCount} older)";
            }
            else
            {
                RecycleBinEmptyTitle.Text = "Recycle Bin is empty";
                RecycleBinEmptySubtitle.Text = "Deleted notes will appear here so you can restore them.";
                RecycleBinEmptyLoadOlderButton.Visibility = Visibility.Collapsed;
            }
        }
        else
        {
            RecycleBinEmptyState.Visibility = Visibility.Collapsed;
        }
    }

    private async Task LoadRecycleBinAsync(bool loadMore)
    {
        if (_loadingRecycleBin) return;
        if (!_db.IsRemoteConfigured)
        {
            _recycleBinNotes.Clear();
            _recycleBinTotalCount = 0;
            _recycleBinOlderCount = 0;
            _recycleBinHasMore = false;
            _recycleBinRetentionDays = _db.GetCachedRecycleBinRetentionDays();
            UpdateRecycleBinUi();
            RecycleBinEmptyTitle.Text = "Server is not configured";
            RecycleBinEmptySubtitle.Text = "Configure the Server Notes API URL and key in Settings to access the Recycle Bin.";
            return;
        }

        _loadingRecycleBin = true;
        RecycleBinLoadingBar.Visibility = Visibility.Visible;
        UpdateRecycleBinUi();
        try
        {
            var page = await _db.GetRecycleBinPageAsync(
                windowDays: 30,
                beforeUtc: loadMore ? _recycleBinNextBeforeUtc : null,
                beforeId: loadMore ? _recycleBinNextBeforeId : null,
                limit: 100);

            if (!loadMore)
                _recycleBinNotes.Clear();

            var seenIds = _recycleBinNotes.Select(n => n.Id).ToHashSet();
            foreach (var note in page.Notes)
            {
                if (seenIds.Add(note.Id))
                    _recycleBinNotes.Add(note);
            }

            _recycleBinTotalCount = page.TotalCount;
            _recycleBinRetentionDays = page.RetentionDays;
            _recycleBinHasMore = page.HasMore;
            _recycleBinOlderCount = page.OlderCount;
            _recycleBinNextBeforeUtc = page.NextBeforeUtc;
            _recycleBinNextBeforeId = page.NextBeforeId;
            _recycleBinView.Refresh();
        }
        catch (Exception ex)
        {
            DarkDialog.Show(this, "Could not load Recycle Bin", ex.Message);
        }
        finally
        {
            _loadingRecycleBin = false;
            RecycleBinLoadingBar.Visibility = Visibility.Collapsed;
            UpdateRecycleBinUi();
        }
    }

    private async void RefreshRecycleBin_Click(object sender, RoutedEventArgs e) => await LoadRecycleBinAsync(loadMore: false);

    private async void LoadOlderRecycleBin_Click(object sender, RoutedEventArgs e)
    {
        if (_recycleBinHasMore)
            await LoadRecycleBinAsync(loadMore: true);
    }

    private async void RestoreRecycledNote_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not RecycleBinNote item) return;
        if (sender is Button btn) btn.IsEnabled = false;
        try
        {
            var restored = await _db.RestoreRecycleBinNoteAsync(item.Id);
            _recycleBinNotes.Remove(item);
            _recycleBinTotalCount = Math.Max(0, _recycleBinTotalCount - 1);
            _recycleBinView.Refresh();
            UpdateRecycleBinUi();

            var targetScope = Database.ScopeForRepoPath(restored.RepoPath);
            EnsureScopeLoaded(targetScope);
            var targetDb = DatabaseForScope(targetScope);
            var targetNotes = NotesForScope(targetScope);
            var sync = await targetDb.SyncDeltaAsync(forceFullSync: true);
            if (sync.HasChanges && sync.Notes != null)
            {
                MergeServerNotes(targetNotes, sync.Notes, targetScope);
            }
            else if (targetNotes.All(n => n.Id != restored.Id))
            {
                restored.Edited += OnEdited;
                targetNotes.Add(restored);
                targetDb.UpsertLocalCache(restored);
                if (targetScope == NoteScope.Projects) Recount();
                else if (targetScope is NoteScope.Personal or NoteScope.Work) RecountTabs();
            }

            AutoBackupService.ScheduleBackup();
        }
        catch (Exception ex)
        {
            if (sender is Button b) b.IsEnabled = true;
            DarkDialog.Show(this, "Could not restore note", ex.Message);
        }
    }

    private async void PermanentDeleteRecycledNote_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not RecycleBinNote item) return;
        if (!DarkDialog.Show(this, "Delete permanently?",
                $"“{item.DisplayTitle}” will be permanently deleted from the Server Recycle Bin and cannot be recovered.",
                "Delete forever", "Cancel"))
            return;

        try
        {
            await _db.PermanentlyDeleteRecycleBinNoteAsync(item.Id);
            _recycleBinNotes.Remove(item);
            _recycleBinTotalCount = Math.Max(0, _recycleBinTotalCount - 1);
            _recycleBinView.Refresh();
            UpdateRecycleBinUi();
        }
        catch (Exception ex)
        {
            DarkDialog.Show(this, "Could not delete note", ex.Message);
        }
    }

    private async void EmptyRecycleBin_Click(object sender, RoutedEventArgs e)
    {
        if (_recycleBinTotalCount <= 0) return;
        if (!DarkDialog.Show(this, "Empty Recycle Bin?",
                $"All {_recycleBinTotalCount} note(s) in the Recycle Bin will be permanently deleted and cannot be recovered.",
                "Empty Recycle Bin", "Cancel"))
            return;

        try
        {
            await _db.EmptyRecycleBinAsync();
            _recycleBinNotes.Clear();
            _recycleBinTotalCount = 0;
            _recycleBinOlderCount = 0;
            _recycleBinHasMore = false;
            _recycleBinNextBeforeUtc = null;
            _recycleBinNextBeforeId = null;
            _recycleBinView.Refresh();
            UpdateRecycleBinUi();
        }
        catch (Exception ex)
        {
            DarkDialog.Show(this, "Could not empty Recycle Bin", ex.Message);
        }
    }
}
