using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using xRepoNotes.Models;

namespace xRepoNotes.Services;

/// <summary>Local SQLite cache and optional central Server notes API client.</summary>
public sealed class Database
{
    public sealed record SyncResult(bool HasChanges, List<NoteVM>? Notes);
    public sealed record RecycleBinPage(
        List<RecycleBinNote> Notes,
        int TotalCount,
        int RetentionDays,
        bool HasMore,
        int OlderCount,
        DateTimeOffset? NextBeforeUtc,
        long? NextBeforeId);

    public const int DefaultRecycleBinRetentionDays = 365;
    public const string RecycleBinRetentionSettingKey = "recycle_bin_retention_days";

    private readonly SqliteConnection _c;
    private readonly object _lock = new();
    private readonly bool _remoteEnabled;
    private readonly NoteScope _scope;
    private string? _overrideUrl;
    private string? _overrideKey;
    private long _lastSyncRevision;

    public const string PersonalRepoPath = "Personal Notebook";
    public const string ProjectsRepoPath = "Projects Notebook";
    public const string WorkRepoPath = "Work Notebook";
    public const string VaultPersonalRepoPath = "Vault - Personal";
    public const string VaultProjectsRepoPath = "Vault - Projects";
    public const string VaultWorkRepoPath = "Vault - Work";
    public const string VaultLockedRepoPath = "Vault - Server Vault";

    public const string WorkTabPrefix = WorkRepoPath + "::";
    public const string VaultPersonalPrefix = VaultPersonalRepoPath + "::";
    public const string VaultProjectsPrefix = VaultProjectsRepoPath + "::";
    public const string VaultWorkPrefix = VaultWorkRepoPath + "::";
    public const string VaultLockedPrefix = VaultLockedRepoPath + "::";

    public static bool IsPersonalRepoPath(string? repoPath) =>
        string.IsNullOrEmpty(repoPath) ||
        string.Equals(repoPath, PersonalRepoPath, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(repoPath, "General", StringComparison.OrdinalIgnoreCase) ||
        (!IsSpecialScopeRepoPath(repoPath) && !repoPath.Contains('\\') && !repoPath.Contains('/'));

    public static bool IsProjectsRepoPath(string? repoPath) =>
        string.Equals(repoPath, ProjectsRepoPath, StringComparison.OrdinalIgnoreCase) ||
        (!string.IsNullOrEmpty(repoPath) && !IsSpecialScopeRepoPath(repoPath) && (repoPath.Contains('\\') || repoPath.Contains('/')));

    public static bool IsWorkRepoPath(string? repoPath) =>
        string.Equals(repoPath, WorkRepoPath, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(repoPath, "work", StringComparison.OrdinalIgnoreCase) ||
        (repoPath?.StartsWith(WorkTabPrefix, StringComparison.OrdinalIgnoreCase) ?? false);

    public static bool IsVaultPersonalRepoPath(string? repoPath) =>
        string.Equals(repoPath, VaultPersonalRepoPath, StringComparison.OrdinalIgnoreCase) ||
        (repoPath?.StartsWith(VaultPersonalPrefix, StringComparison.OrdinalIgnoreCase) ?? false);

    public static bool IsVaultProjectsRepoPath(string? repoPath) =>
        string.Equals(repoPath, VaultProjectsRepoPath, StringComparison.OrdinalIgnoreCase) ||
        (repoPath?.StartsWith(VaultProjectsPrefix, StringComparison.OrdinalIgnoreCase) ?? false);

    public static bool IsVaultWorkRepoPath(string? repoPath) =>
        string.Equals(repoPath, VaultWorkRepoPath, StringComparison.OrdinalIgnoreCase) ||
        (repoPath?.StartsWith(VaultWorkPrefix, StringComparison.OrdinalIgnoreCase) ?? false);

    public static bool IsVaultLockedRepoPath(string? repoPath) =>
        string.Equals(repoPath, VaultLockedRepoPath, StringComparison.OrdinalIgnoreCase) ||
        (repoPath?.StartsWith(VaultLockedPrefix, StringComparison.OrdinalIgnoreCase) ?? false);

    public static bool IsSpecialScopeRepoPath(string? repoPath) =>
        string.Equals(repoPath, PersonalRepoPath, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(repoPath, ProjectsRepoPath, StringComparison.OrdinalIgnoreCase) ||
        IsWorkRepoPath(repoPath) ||
        IsVaultPersonalRepoPath(repoPath) ||
        IsVaultProjectsRepoPath(repoPath) ||
        IsVaultWorkRepoPath(repoPath) ||
        IsVaultLockedRepoPath(repoPath);

    public static string UnwrapRepoPath(string? repoPath)
    {
        if (string.IsNullOrEmpty(repoPath)) return "";
        if (repoPath.StartsWith(VaultPersonalPrefix, StringComparison.OrdinalIgnoreCase))
            return repoPath[VaultPersonalPrefix.Length..];
        if (string.Equals(repoPath, VaultPersonalRepoPath, StringComparison.OrdinalIgnoreCase))
            return "";

        if (repoPath.StartsWith(VaultProjectsPrefix, StringComparison.OrdinalIgnoreCase))
            return repoPath[VaultProjectsPrefix.Length..];
        if (string.Equals(repoPath, VaultProjectsRepoPath, StringComparison.OrdinalIgnoreCase))
            return "";

        if (repoPath.StartsWith(VaultWorkPrefix, StringComparison.OrdinalIgnoreCase))
            return repoPath[VaultWorkPrefix.Length..];
        if (string.Equals(repoPath, VaultWorkRepoPath, StringComparison.OrdinalIgnoreCase))
            return WorkRepoPath;

        if (repoPath.StartsWith(VaultLockedPrefix, StringComparison.OrdinalIgnoreCase))
            return repoPath[VaultLockedPrefix.Length..];
        if (string.Equals(repoPath, VaultLockedRepoPath, StringComparison.OrdinalIgnoreCase))
            return "";

        if (repoPath.StartsWith(WorkTabPrefix, StringComparison.OrdinalIgnoreCase))
            return repoPath[WorkTabPrefix.Length..];
        if (string.Equals(repoPath, WorkRepoPath, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(repoPath, "work", StringComparison.OrdinalIgnoreCase))
            return "";

        return repoPath;
    }

    public static string GetTabNameForScope(NoteScope scope, string? repoPath)
    {
        var trimmed = (repoPath ?? "").Trim();
        if (scope == NoteScope.Work)
        {
            if (trimmed.Length == 0 ||
                string.Equals(trimmed, WorkRepoPath, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "work", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "General", StringComparison.OrdinalIgnoreCase))
                return "";
            if (trimmed.StartsWith(WorkTabPrefix, StringComparison.OrdinalIgnoreCase))
                return trimmed[WorkTabPrefix.Length..].Trim();
            return IsSpecialScopeRepoPath(trimmed) ? "" : trimmed;
        }
        if (scope == NoteScope.Personal)
        {
            if (trimmed.Length == 0 ||
                IsSpecialScopeRepoPath(trimmed) ||
                string.Equals(trimmed, "General", StringComparison.OrdinalIgnoreCase))
                return "";
            return trimmed;
        }
        if (scope is NoteScope.VaultPersonal or NoteScope.VaultWork or NoteScope.VaultLocked)
        {
            var unwrapped = UnwrapRepoPath(trimmed);
            if (unwrapped.Length == 0 ||
                IsSpecialScopeRepoPath(unwrapped) ||
                string.Equals(unwrapped, "General", StringComparison.OrdinalIgnoreCase))
                return "";
            return unwrapped;
        }
        return UnwrapRepoPath(trimmed);
    }

    public static string EncodeRepoPathForScope(NoteScope scope, string? tabOrRepo)
    {
        var trimmed = (tabOrRepo ?? "").Trim();
        return scope switch
        {
            NoteScope.Personal => trimmed.Length == 0 || string.Equals(trimmed, "General", StringComparison.OrdinalIgnoreCase)
                ? ""
                : trimmed,
            NoteScope.Work => trimmed.Length == 0 ||
                              string.Equals(trimmed, "General", StringComparison.OrdinalIgnoreCase) ||
                              string.Equals(trimmed, WorkRepoPath, StringComparison.OrdinalIgnoreCase) ||
                              string.Equals(trimmed, "work", StringComparison.OrdinalIgnoreCase)
                ? WorkRepoPath
                : (trimmed.StartsWith(WorkTabPrefix, StringComparison.OrdinalIgnoreCase) ? trimmed : WorkTabPrefix + trimmed),
            NoteScope.Projects => trimmed.Length == 0 ||
                                  string.Equals(trimmed, "General", StringComparison.OrdinalIgnoreCase) ||
                                  string.Equals(trimmed, ProjectsRepoPath, StringComparison.OrdinalIgnoreCase)
                ? ProjectsRepoPath
                : trimmed,
            _ => DefaultRepoPathFor(scope)
        };
    }

    public static string EncodeVaultRepoPath(NoteScope vaultScope, string? originalRepoPath)
    {
        var unwrapped = UnwrapRepoPath(originalRepoPath);
        return vaultScope switch
        {
            NoteScope.VaultPersonal => VaultPersonalRepoPath,
            NoteScope.VaultProjects => string.IsNullOrWhiteSpace(unwrapped) || IsSpecialScopeRepoPath(unwrapped)
                ? VaultProjectsRepoPath
                : VaultProjectsPrefix + unwrapped,
            NoteScope.VaultWork => VaultWorkRepoPath,
            NoteScope.VaultLocked => VaultLockedRepoPath,
            _ => DefaultRepoPathFor(vaultScope)
        };
    }

    public static string RestoreRepoPathFromVault(NoteScope targetScope, string? vaultRepoPath)
    {
        var unwrapped = UnwrapRepoPath(vaultRepoPath);
        return targetScope switch
        {
            NoteScope.Work => string.IsNullOrWhiteSpace(unwrapped) ? WorkRepoPath : EncodeRepoPathForScope(NoteScope.Work, unwrapped),
            NoteScope.Projects => string.IsNullOrWhiteSpace(unwrapped) ? ProjectsRepoPath : unwrapped,
            NoteScope.Personal => "",
            _ => DefaultRepoPathFor(targetScope)
        };
    }

    public static string DefaultRepoPathFor(NoteScope scope) => scope switch
    {
        NoteScope.Personal => "",
        NoteScope.Projects => ProjectsRepoPath,
        NoteScope.Work => WorkRepoPath,
        NoteScope.VaultPersonal => VaultPersonalRepoPath,
        NoteScope.VaultProjects => VaultProjectsRepoPath,
        NoteScope.VaultWork => VaultWorkRepoPath,
        NoteScope.VaultLocked => VaultLockedRepoPath,
        _ => ""
    };

    public bool MatchesScope(string? repoPath) => _scope switch
    {
        NoteScope.Personal => IsPersonalRepoPath(repoPath),
        NoteScope.Projects => IsProjectsRepoPath(repoPath),
        NoteScope.Work => IsWorkRepoPath(repoPath),
        NoteScope.VaultPersonal => IsVaultPersonalRepoPath(repoPath),
        NoteScope.VaultProjects => IsVaultProjectsRepoPath(repoPath),
        NoteScope.VaultWork => IsVaultWorkRepoPath(repoPath),
        NoteScope.VaultLocked => IsVaultLockedRepoPath(repoPath),
        _ => false
    };

    public static NoteScope ScopeForRepoPath(string? repoPath)
    {
        if (IsVaultPersonalRepoPath(repoPath)) return NoteScope.VaultPersonal;
        if (IsVaultProjectsRepoPath(repoPath)) return NoteScope.VaultProjects;
        if (IsVaultWorkRepoPath(repoPath)) return NoteScope.VaultWork;
        if (IsVaultLockedRepoPath(repoPath)) return NoteScope.VaultLocked;
        if (IsWorkRepoPath(repoPath)) return NoteScope.Work;
        if (IsProjectsRepoPath(repoPath)) return NoteScope.Projects;
        return NoteScope.Personal;
    }

    private void EnsureScopeRepoPath(NoteVM n)
    {
        switch (_scope)
        {
            case NoteScope.Personal:
                if (IsSpecialScopeRepoPath(n.RepoPath)) n.SetRepoPathSilent("");
                break;
            case NoteScope.Projects:
                if (string.IsNullOrEmpty(n.RepoPath) || IsSpecialScopeRepoPath(n.RepoPath))
                    n.SetRepoPathSilent(ProjectsRepoPath);
                break;
            case NoteScope.Work:
                if (string.IsNullOrEmpty(n.RepoPath) || (IsSpecialScopeRepoPath(n.RepoPath) && !IsWorkRepoPath(n.RepoPath)))
                    n.SetRepoPathSilent(WorkRepoPath);
                break;
            case NoteScope.VaultPersonal:
                if (!IsVaultPersonalRepoPath(n.RepoPath))
                    n.SetRepoPathSilent(VaultPersonalRepoPath);
                break;
            case NoteScope.VaultProjects:
                if (!IsVaultProjectsRepoPath(n.RepoPath))
                    n.SetRepoPathSilent(EncodeVaultRepoPath(NoteScope.VaultProjects, n.RepoPath));
                break;
            case NoteScope.VaultWork:
                if (!IsVaultWorkRepoPath(n.RepoPath))
                    n.SetRepoPathSilent(VaultWorkRepoPath);
                break;
            case NoteScope.VaultLocked:
                if (!IsVaultLockedRepoPath(n.RepoPath))
                    n.SetRepoPathSilent(VaultLockedRepoPath);
                break;
        }
    }

    static Database()
    {
        try
        {
            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var oldDir = Path.Combine(localAppData, "RepoNotes");
            var newDir = Path.Combine(localAppData, "xRepoNotes");

            if (Directory.Exists(oldDir))
            {
                Directory.CreateDirectory(newDir);
                foreach (var file in Directory.GetFiles(oldDir))
                {
                    var dest = Path.Combine(newDir, Path.GetFileName(file));
                    if (!File.Exists(dest)) File.Move(file, dest, true);
                }
                foreach (var dir in Directory.GetDirectories(oldDir))
                {
                    var dest = Path.Combine(newDir, Path.GetFileName(dir));
                    if (!Directory.Exists(dest)) Directory.Move(dir, dest);
                }
                Directory.Delete(oldDir, true);
            }
        }
        catch { }
    }

    public static string DataDir { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "xRepoNotes");

    public static string BackupDir { get; } = Path.Combine(DataDir, "Backups");
    public static string AutoBackupDbPath { get; } = Path.Combine(BackupDir, "xRepoNotes-latest.db");
    public static string AutoBackupImagesDir { get; } = Path.Combine(BackupDir, "images");

    private static readonly string[] ScopeDatabaseFiles =
    [
        "notes.db",
        "projects_notebook.db",
        "work_notebook.db",
        "vault_personal.db",
        "vault_projects.db",
        "vault_work.db"
    ];

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool CreateHardLinkW(string lpFileName, string lpExistingFileName, IntPtr lpSecurityAttributes);

    public string LastRemoteError { get; private set; } = "";
    public bool IsRemoteConfigured => _remoteEnabled && GetConfiguredApiUrl().Length > 0;

    public void ConfigureRemote(string? url, string? apiKey)
    {
        _overrideUrl = (url ?? "").Trim();
        _overrideKey = (apiKey ?? "").Trim();
    }

    private string GetConfiguredApiUrl() => _overrideUrl ?? GetSetting("notes_api_url").Trim();
    private string GetConfiguredApiKey() => _overrideKey ?? GetSecret("notes_api_key");

    public Database(bool remoteEnabled = true, string databaseFileName = "notes.db", bool isWork = false, NoteScope? scope = null)
    {
        _remoteEnabled = remoteEnabled;
        _scope = scope ?? (isWork ? NoteScope.Work : NoteScope.Personal);
        Directory.CreateDirectory(DataDir);
        _c = new SqliteConnection($"Data Source={Path.Combine(DataDir, databaseFileName)};Pooling=False");
        _c.Open();
        Exec("PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL; PRAGMA foreign_keys=ON;");
        Exec("""
            CREATE TABLE IF NOT EXISTS notes(
                id          INTEGER PRIMARY KEY AUTOINCREMENT,
                repo_path   TEXT NULL,
                title       TEXT NOT NULL DEFAULT '',
                body        TEXT NOT NULL DEFAULT '',
                created_utc TEXT NOT NULL,
                updated_utc TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS ix_notes_repo ON notes(repo_path);
            CREATE TABLE IF NOT EXISTS settings(key TEXT PRIMARY KEY, value TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS project_fingerprints(
                repo_path   TEXT PRIMARY KEY,
                fingerprint TEXT NOT NULL,
                updated_utc TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS custom_tabs(
                name        TEXT PRIMARY KEY,
                created_utc TEXT NOT NULL
            );
            """);
    }

    private void Exec(string sql)
    {
        lock (_lock)
        {
            using var cmd = _c.CreateCommand();
            cmd.CommandText = sql;
            cmd.ExecuteNonQuery();
        }
    }

    public List<NoteVM> LoadNotes() => LoadNotesAsync().GetAwaiter().GetResult();

    public async Task<List<NoteVM>> LoadNotesAsync(bool forceFullSync = false)
    {
        var sync = await SyncDeltaAsync(forceFullSync).ConfigureAwait(false);
        return sync.Notes ?? await Task.Run(LoadLocalNotes).ConfigureAwait(false);
    }

    public Task<SyncResult> SyncDeltaAsync(bool forceFullSync = false) =>
        Task.Run(async () =>
        {
            try
            {
                using var remote = CreateRemoteClient();
                if (remote == null)
                {
                    LastRemoteError = "";
                    return new SyncResult(false, null);
                }

                var configuredUrl = GetConfiguredApiUrl();
                var initializedFor = GetSetting("notes_api_initialized_for");
                var firstConnection = !string.Equals(initializedFor, configuredUrl, StringComparison.OrdinalIgnoreCase);

                if (_lastSyncRevision <= 0 && !firstConnection)
                    long.TryParse(GetSetting("sync_revision"), out _lastSyncRevision);

                if (!firstConnection && _lastSyncRevision > 0 && !forceFullSync)
                {
                    var delta = await remote.GetSyncDeltaAsync(_lastSyncRevision).ConfigureAwait(false);
                    if (delta != null)
                    {
                        if (delta.Revision == _lastSyncRevision && delta.Notes.Count == 0 && delta.DeletedIds.Count == 0)
                        {
                            LastRemoteError = "";
                            return new SyncResult(false, null);
                        }

                        if (delta.Revision >= _lastSyncRevision)
                        {
                            bool scopeChanged = ApplySyncDelta(delta);
                            _lastSyncRevision = delta.Revision;
                            LastRemoteError = "";
                            return scopeChanged
                                ? new SyncResult(true, LoadLocalNotes())
                                : new SyncResult(false, null);
                        }
                        // Server revision went backwards (e.g., server backup restored); fall through to full sync.
                    }
                }

                var cached = LoadLocalNotes();
                var fullDelta = await remote.GetSyncDeltaAsync(null).ConfigureAwait(false);
                var allServerNotes = fullDelta?.Notes ?? await remote.GetNotesAsync().ConfigureAwait(false);
                var deletedIds = fullDelta?.DeletedIds.ToHashSet() ?? await remote.GetDeletedNoteIdsAsync().ConfigureAwait(false);
                long serverRevision = fullDelta?.Revision ?? 0L;

                var originalCached = cached;
                cached = cached.Where(n => !deletedIds.Contains(n.Id)).ToList();

                var serverNotes = allServerNotes.Where(n => MatchesScope(n.RepoPath)).ToList();

                if (firstConnection && serverNotes.Count > 0 && cached.Count > 0)
                {
                    var localById = cached.ToDictionary(n => n.Id);
                    bool hasConflictingIds = serverNotes.Any(server =>
                        localById.TryGetValue(server.Id, out var local) &&
                        (local.Title != server.Title ||
                         local.Body != server.Body ||
                         local.RepoPath != (server.RepoPath ?? "")));

                    if (hasConflictingIds)
                        throw new InvalidOperationException(
                            "This PC and the Server contain different notes with overlapping IDs. No data was changed. " +
                            "Back up the local database and resolve the ID conflicts before connecting.");
                }

                bool uploadedAny = false;
                if (firstConnection && cached.Count > 0)
                {
                    var serverIds = serverNotes.Select(n => n.Id).ToHashSet();
                    foreach (var note in cached.Where(n => !serverIds.Contains(n.Id)))
                    {
                        EnsureScopeRepoPath(note);
                        await remote.CreateAsync(ToWrite(note, preserveId: true)).ConfigureAwait(false);
                        uploadedAny = true;
                    }
                }
                else if (!firstConnection)
                {
                    var byId = serverNotes.ToDictionary(n => n.Id);
                    foreach (var local in cached)
                    {
                        if (!byId.TryGetValue(local.Id, out var serverNote))
                            continue;

                        EnsureScopeRepoPath(local);

                        bool contentDiffers = local.Title != serverNote.Title ||
                                              local.Body != serverNote.Body ||
                                              local.RepoPath != serverNote.RepoPath;
                        if (contentDiffers && local.UpdatedUtc > serverNote.UpdatedUtc.UtcDateTime)
                        {
                            await remote.UpdateAsync(local.Id, ToWrite(local, serverNote.UpdatedUtc)).ConfigureAwait(false);
                            uploadedAny = true;
                        }
                    }
                }

                if (uploadedAny)
                {
                    fullDelta = await remote.GetSyncDeltaAsync(null).ConfigureAwait(false);
                    allServerNotes = fullDelta?.Notes ?? await remote.GetNotesAsync().ConfigureAwait(false);
                    serverRevision = fullDelta?.Revision ?? serverRevision;
                    serverNotes = allServerNotes.Where(n => MatchesScope(n.RepoPath)).ToList();
                }

                var result = serverNotes
                    .Select(n => NoteVM.FromDb(
                        n.Id, n.RepoPath ?? "", n.Title ?? "", n.Body ?? "",
                        n.CreatedUtc.UtcDateTime, n.UpdatedUtc.UtcDateTime))
                    .ToList();

                bool notesChanged = !NotesListsMatch(originalCached, result);
                if (notesChanged)
                    ReplaceLocalNotes(result);

                if (firstConnection)
                    SetSetting("notes_api_initialized_for", configuredUrl);

                if (serverRevision > 0 && serverRevision != _lastSyncRevision)
                {
                    SetSetting("sync_revision", serverRevision.ToString());
                    _lastSyncRevision = serverRevision;
                }

                LastRemoteError = "";
                return new SyncResult(notesChanged, notesChanged ? result : null);
            }
            catch (Exception ex)
            {
                LastRemoteError = ex.Message;
                return new SyncResult(false, null);
            }
        });

    private bool ApplySyncDelta(SyncDeltaResponse delta)
    {
        bool scopeChanged = false;
        lock (_lock)
        {
            using var tx = _c.BeginTransaction();

            foreach (var id in delta.DeletedIds)
            {
                using var del = _c.CreateCommand();
                del.Transaction = tx;
                del.CommandText = "DELETE FROM notes WHERE id=$id";
                del.Parameters.AddWithValue("$id", id);
                if (del.ExecuteNonQuery() > 0)
                    scopeChanged = true;
            }

            foreach (var serverNote in delta.Notes)
            {
                if (MatchesScope(serverNote.RepoPath))
                {
                    var repo = serverNote.RepoPath ?? "";
                    var title = serverNote.Title ?? "";
                    var body = serverNote.Body ?? "";
                    var created = serverNote.CreatedUtc.UtcDateTime.ToString("O");
                    var updated = serverNote.UpdatedUtc.UtcDateTime.ToString("O");

                    using var upsert = _c.CreateCommand();
                    upsert.Transaction = tx;
                    upsert.CommandText = """
                        INSERT INTO notes(id, repo_path, title, body, created_utc, updated_utc)
                        VALUES($id, $r, $t, $b, $c, $u)
                        ON CONFLICT(id) DO UPDATE SET
                            repo_path=$r,
                            title=$t,
                            body=$b,
                            created_utc=$c,
                            updated_utc=$u
                        WHERE COALESCE(notes.repo_path, '') IS NOT COALESCE($r, '')
                           OR notes.title IS NOT $t
                           OR notes.body IS NOT $b
                           OR notes.created_utc IS NOT $c
                           OR notes.updated_utc IS NOT $u;
                        """;
                    upsert.Parameters.AddWithValue("$id", serverNote.Id);
                    upsert.Parameters.AddWithValue("$r", string.IsNullOrEmpty(repo) ? DBNull.Value : repo);
                    upsert.Parameters.AddWithValue("$t", title);
                    upsert.Parameters.AddWithValue("$b", body);
                    upsert.Parameters.AddWithValue("$c", created);
                    upsert.Parameters.AddWithValue("$u", updated);
                    if (upsert.ExecuteNonQuery() > 0)
                        scopeChanged = true;
                }
                else
                {
                    using var del = _c.CreateCommand();
                    del.Transaction = tx;
                    del.CommandText = "DELETE FROM notes WHERE id=$id";
                    del.Parameters.AddWithValue("$id", serverNote.Id);
                    if (del.ExecuteNonQuery() > 0)
                        scopeChanged = true;
                }
            }

            using (var revCmd = _c.CreateCommand())
            {
                revCmd.Transaction = tx;
                revCmd.CommandText = "INSERT INTO settings(key,value) VALUES('sync_revision',$v) ON CONFLICT(key) DO UPDATE SET value=$v";
                revCmd.Parameters.AddWithValue("$v", delta.Revision.ToString());
                revCmd.ExecuteNonQuery();
            }

            tx.Commit();
        }
        return scopeChanged;
    }

    private static bool NotesListsMatch(List<NoteVM> a, List<NoteVM> b)
    {
        if (a.Count != b.Count) return false;
        var map = a.ToDictionary(n => n.Id);
        foreach (var item in b)
        {
            if (!map.TryGetValue(item.Id, out var match)) return false;
            if (!string.Equals(match.RepoPath, item.RepoPath, StringComparison.Ordinal) ||
                !string.Equals(match.Title, item.Title, StringComparison.Ordinal) ||
                !string.Equals(match.Body, item.Body, StringComparison.Ordinal) ||
                match.CreatedUtc != item.CreatedUtc ||
                match.UpdatedUtc != item.UpdatedUtc)
                return false;
        }
        return true;
    }

    public long Insert(NoteVM n) => InsertAsync(n).GetAwaiter().GetResult();

    public async Task<long> InsertAsync(NoteVM n)
    {
        EnsureScopeRepoPath(n);

        using var remote = CreateRemoteClient();
        if (remote != null)
        {
            var created = await remote.CreateAsync(ToWrite(n)).ConfigureAwait(false);
            n.Id = created.Id;
            n.CreatedUtc = created.CreatedUtc.UtcDateTime;
            n.MarkServerSaved(created.UpdatedUtc.UtcDateTime);
            await Task.Run(() => InsertLocalWithId(n)).ConfigureAwait(false);
            LastRemoteError = "";
            return n.Id;
        }

        return await Task.Run(() =>
        {
            lock (_lock)
            {
                using var cmd = _c.CreateCommand();
                cmd.CommandText = """
                    INSERT INTO notes(repo_path, title, body, created_utc, updated_utc)
                    VALUES($r, $t, $b, $c, $u); SELECT last_insert_rowid();
                    """;
                Bind(cmd, n);
                return (long)cmd.ExecuteScalar()!;
            }
        }).ConfigureAwait(false);
    }

    public void Update(NoteVM n) => UpdateAsync(n).GetAwaiter().GetResult();

    public async Task UpdateAsync(NoteVM n)
    {
        EnsureScopeRepoPath(n);

        try
        {
            using var remote = CreateRemoteClient();
            if (remote != null)
            {
                var saved = await remote.UpdateAsync(
                    n.Id,
                    ToWrite(n, new DateTimeOffset(DateTime.SpecifyKind(n.ServerUpdatedUtc, DateTimeKind.Utc))))
                    .ConfigureAwait(false);
                n.MarkServerSaved(saved.UpdatedUtc.UtcDateTime);
            }

            await Task.Run(() => UpdateLocalCache(n)).ConfigureAwait(false);
            LastRemoteError = "";
        }
        catch (NoteConflictException)
        {
            throw;
        }
        catch (Exception ex)
        {
            try { await Task.Run(() => UpdateLocalCache(n)).ConfigureAwait(false); } catch { }
            LastRemoteError = ex.Message;
            throw;
        }
    }

    private void UpdateLocalCache(NoteVM n)
    {
        lock (_lock)
        {
            using var cmd = _c.CreateCommand();
            cmd.CommandText = "UPDATE notes SET repo_path=$r, title=$t, body=$b, created_utc=$c, updated_utc=$u WHERE id=$id";
            Bind(cmd, n);
            cmd.Parameters.AddWithValue("$id", n.Id);
            cmd.ExecuteNonQuery();
        }
    }

    public void UpsertLocalCache(NoteVM n)
    {
        lock (_lock)
        {
            using var cmd = _c.CreateCommand();
            cmd.CommandText = """
                INSERT INTO notes(id, repo_path, title, body, created_utc, updated_utc)
                VALUES($id, $r, $t, $b, $c, $u)
                ON CONFLICT(id) DO UPDATE SET repo_path=$r, title=$t, body=$b, created_utc=$c, updated_utc=$u;
                """;
            cmd.Parameters.AddWithValue("$id", n.Id);
            Bind(cmd, n);
            cmd.ExecuteNonQuery();
        }
    }

    public long InsertLocalOnly(NoteVM n)
    {
        EnsureScopeRepoPath(n);
        lock (_lock)
        {
            using var cmd = _c.CreateCommand();
            cmd.CommandText = """
                INSERT INTO notes(repo_path, title, body, created_utc, updated_utc)
                VALUES($r, $t, $b, $c, $u); SELECT last_insert_rowid();
                """;
            Bind(cmd, n);
            return (long)cmd.ExecuteScalar()!;
        }
    }

    public void DeleteLocalOnly(long id)
    {
        lock (_lock)
        {
            using var cmd = _c.CreateCommand();
            cmd.CommandText = "DELETE FROM notes WHERE id=$id";
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
        }
    }

    public void Delete(long id, DateTime? expectedUpdatedUtc = null) =>
        DeleteAsync(id, expectedUpdatedUtc).GetAwaiter().GetResult();

    public async Task DeleteAsync(long id, DateTime? expectedUpdatedUtc = null)
    {
        using var remote = CreateRemoteClient();
        if (remote != null)
        {
            if (expectedUpdatedUtc is null)
                throw new InvalidOperationException("The server version of this note is unknown. Refresh notes before deleting.");
            await remote.DeleteAsync(id, expectedUpdatedUtc.Value).ConfigureAwait(false);
            LastRemoteError = "";
        }

        await Task.Run(() => DeleteLocalOnly(id)).ConfigureAwait(false);
    }

    public List<NoteVM> LoadLocalNotes()
    {
        var list = new List<NoteVM>();
        lock (_lock)
        {
            using var cmd = _c.CreateCommand();
            cmd.CommandText = "SELECT id, repo_path, title, body, created_utc, updated_utc FROM notes ORDER BY created_utc DESC";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                list.Add(NoteVM.FromDb(
                    r.GetInt64(0),
                    r.IsDBNull(1) ? "" : r.GetString(1),
                    r.GetString(2), r.GetString(3),
                    ParseUtc(r.GetString(4)), ParseUtc(r.GetString(5))));
            }
        }
        return list;
    }

    private void ReplaceLocalNotes(List<NoteVM> notes)
    {
        lock (_lock)
        {
            using var tx = _c.BeginTransaction();
            using (var clear = _c.CreateCommand())
            {
                clear.Transaction = tx;
                clear.CommandText = "DELETE FROM notes";
                clear.ExecuteNonQuery();
            }

            foreach (var note in notes)
            {
                using var cmd = _c.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = """
                    INSERT INTO notes(id, repo_path, title, body, created_utc, updated_utc)
                    VALUES($id, $r, $t, $b, $c, $u);
                    """;
                cmd.Parameters.AddWithValue("$id", note.Id);
                Bind(cmd, note);
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
        }
    }

    private void InsertLocalWithId(NoteVM n)
    {
        lock (_lock)
        {
            using var cmd = _c.CreateCommand();
            cmd.CommandText = """
                INSERT INTO notes(id, repo_path, title, body, created_utc, updated_utc)
                VALUES($id, $r, $t, $b, $c, $u);
                """;
            cmd.Parameters.AddWithValue("$id", n.Id);
            Bind(cmd, n);
            cmd.ExecuteNonQuery();
        }
    }

    // ---- custom tabs & default tab ----

    public string GetDefaultTab() => GetSetting("default_tab");

    public void SetDefaultTab(string tabKey) => SetSetting("default_tab", tabKey ?? "");

    public List<string> GetCustomTabs()
    {
        var list = new List<string>();
        lock (_lock)
        {
            using var cmd = _c.CreateCommand();
            cmd.CommandText = "SELECT name FROM custom_tabs ORDER BY name COLLATE NOCASE;";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var name = r.GetString(0);
                if (!string.IsNullOrWhiteSpace(name)) list.Add(name);
            }
        }
        return list;
    }

    public void AddCustomTab(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return;
        lock (_lock)
        {
            using var cmd = _c.CreateCommand();
            cmd.CommandText = "INSERT INTO custom_tabs(name, created_utc) VALUES($n, $c) ON CONFLICT(name) DO NOTHING;";
            cmd.Parameters.AddWithValue("$n", name.Trim());
            cmd.Parameters.AddWithValue("$c", DateTime.UtcNow.ToString("O"));
            cmd.ExecuteNonQuery();
        }
    }

    public void DeleteCustomTab(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return;
        var trimmed = name.Trim();
        var oldEncoded = EncodeRepoPathForScope(_scope, trimmed);
        var generalRepo = EncodeRepoPathForScope(_scope, "");
        lock (_lock)
        {
            using var cmd = _c.CreateCommand();
            cmd.CommandText = "DELETE FROM custom_tabs WHERE LOWER(name)=LOWER($n);";
            cmd.Parameters.AddWithValue("$n", trimmed);
            cmd.ExecuteNonQuery();

            using var updateCmd = _c.CreateCommand();
            updateCmd.CommandText = "UPDATE notes SET repo_path=$gen WHERE LOWER(COALESCE(repo_path,''))=LOWER($oldEncoded) OR LOWER(COALESCE(repo_path,''))=LOWER($old);";
            updateCmd.Parameters.AddWithValue("$gen", string.IsNullOrEmpty(generalRepo) ? DBNull.Value : generalRepo);
            updateCmd.Parameters.AddWithValue("$oldEncoded", oldEncoded);
            updateCmd.Parameters.AddWithValue("$old", trimmed);
            updateCmd.ExecuteNonQuery();
        }
    }

    public void RenameCustomTab(string oldName, string newName)
    {
        if (string.IsNullOrWhiteSpace(oldName) || string.IsNullOrWhiteSpace(newName)) return;
        var trimmedOld = oldName.Trim();
        var trimmedNew = newName.Trim();
        var oldEncoded = EncodeRepoPathForScope(_scope, trimmedOld);
        var newEncoded = EncodeRepoPathForScope(_scope, trimmedNew);
        lock (_lock)
        {
            using var cmd = _c.CreateCommand();
            cmd.CommandText = "UPDATE custom_tabs SET name=$new WHERE LOWER(name)=LOWER($old);";
            cmd.Parameters.AddWithValue("$new", trimmedNew);
            cmd.Parameters.AddWithValue("$old", trimmedOld);
            cmd.ExecuteNonQuery();

            using var updateCmd = _c.CreateCommand();
            updateCmd.CommandText = "UPDATE notes SET repo_path=$newEncoded WHERE LOWER(COALESCE(repo_path,''))=LOWER($oldEncoded) OR LOWER(COALESCE(repo_path,''))=LOWER($old);";
            updateCmd.Parameters.AddWithValue("$newEncoded", newEncoded);
            updateCmd.Parameters.AddWithValue("$oldEncoded", oldEncoded);
            updateCmd.Parameters.AddWithValue("$old", trimmedOld);
            updateCmd.ExecuteNonQuery();
        }
    }

    // ---- local backup export ----

    public static int ExportLocalBackup(string destinationPath)
    {
        if (string.IsNullOrWhiteSpace(destinationPath))
            throw new ArgumentException("Destination backup path cannot be empty.", nameof(destinationPath));

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(destinationPath))!);

        if (destinationPath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            return ExportZipBackup(destinationPath);
        }
        else
        {
            return ExportDatabaseBackupFile(destinationPath);
        }
    }

    private static int ExportZipBackup(string zipPath)
    {
        if (File.Exists(zipPath)) File.Delete(zipPath);

        using var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create);
        int totalNotes = 0;

        var dbFiles = Directory.GetFiles(DataDir, "*.db");
        foreach (var dbFile in dbFiles)
        {
            var fileName = Path.GetFileName(dbFile);
            archive.CreateEntryFromFile(dbFile, fileName);

            try
            {
                using var conn = new SqliteConnection($"Data Source={dbFile};Mode=ReadOnly;Pooling=False");
                conn.Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT COUNT(*) FROM notes;";
                totalNotes += Convert.ToInt32(cmd.ExecuteScalar());
            }
            catch { }
        }

        return totalNotes;
    }

    private static int ExportDatabaseBackupFile(string dbPath)
    {
        var fullDestPath = Path.GetFullPath(dbPath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullDestPath)!);
        var tempPath = fullDestPath + ".tmp";
        if (File.Exists(tempPath)) File.Delete(tempPath);

        var destBuilder = new SqliteConnectionStringBuilder
        {
            DataSource = tempPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false
        };

        int exportedCount = 0;
        using (var destConn = new SqliteConnection(destBuilder.ToString()))
        {
            destConn.Open();
            using (var initCmd = destConn.CreateCommand())
            {
                initCmd.CommandText = """
                    PRAGMA journal_mode=DELETE;
                    CREATE TABLE IF NOT EXISTS notes(
                        id          INTEGER PRIMARY KEY AUTOINCREMENT,
                        repo_path   TEXT NULL,
                        title       TEXT NOT NULL DEFAULT '',
                        body        TEXT NOT NULL DEFAULT '',
                        created_utc TEXT NOT NULL,
                        updated_utc TEXT NOT NULL
                    );
                    """;
                initCmd.ExecuteNonQuery();
            }

            using var tx = destConn.BeginTransaction();

            foreach (var fileName in ScopeDatabaseFiles)
            {
                var dbFile = Path.Combine(DataDir, fileName);
                if (!File.Exists(dbFile) || string.Equals(Path.GetFullPath(dbFile), fullDestPath, StringComparison.OrdinalIgnoreCase))
                    continue;

                try
                {
                    using var srcConn = new SqliteConnection($"Data Source={dbFile};Mode=ReadOnly;Pooling=False");
                    srcConn.Open();
                    using var readCmd = srcConn.CreateCommand();
                    readCmd.CommandText = "SELECT id, repo_path, title, body, created_utc, updated_utc FROM notes;";
                    using var reader = readCmd.ExecuteReader();
                    while (reader.Read())
                    {
                        using var insertCmd = destConn.CreateCommand();
                        insertCmd.Transaction = tx;
                        insertCmd.CommandText = """
                            INSERT INTO notes(id, repo_path, title, body, created_utc, updated_utc)
                            VALUES($id, $repo, $title, $body, $created, $updated)
                            ON CONFLICT(id) DO UPDATE SET
                                repo_path=excluded.repo_path,
                                title=excluded.title,
                                body=excluded.body,
                                created_utc=excluded.created_utc,
                                updated_utc=excluded.updated_utc;
                            """;
                        insertCmd.Parameters.AddWithValue("$id", reader.GetInt64(0));
                        insertCmd.Parameters.AddWithValue("$repo", reader.IsDBNull(1) ? DBNull.Value : reader.GetString(1));
                        insertCmd.Parameters.AddWithValue("$title", reader.GetString(2));
                        insertCmd.Parameters.AddWithValue("$body", reader.GetString(3));
                        insertCmd.Parameters.AddWithValue("$created", reader.GetString(4));
                        insertCmd.Parameters.AddWithValue("$updated", reader.GetString(5));
                        insertCmd.ExecuteNonQuery();
                        exportedCount++;
                    }
                }
                catch { }
            }

            tx.Commit();
        }

        File.Move(tempPath, fullDestPath, overwrite: true);
        return exportedCount;
    }

    public static (string Hash, int NoteCount) ComputeAllNotesFingerprint()
    {
        var merged = new SortedDictionary<long, (string Repo, string Title, string Body, string Created, string Updated)>();
        foreach (var fileName in ScopeDatabaseFiles)
        {
            var dbFile = Path.Combine(DataDir, fileName);
            if (!File.Exists(dbFile)) continue;

            try
            {
                using var srcConn = new SqliteConnection($"Data Source={dbFile};Mode=ReadOnly;Pooling=False");
                srcConn.Open();
                using var cmd = srcConn.CreateCommand();
                cmd.CommandText = "SELECT id, repo_path, title, body, created_utc, updated_utc FROM notes ORDER BY id;";
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    merged[r.GetInt64(0)] = (
                        r.IsDBNull(1) ? "" : r.GetString(1),
                        r.GetString(2),
                        r.GetString(3),
                        r.GetString(4),
                        r.GetString(5));
                }
            }
            catch { }
        }

        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var sep = "|"u8;
        foreach (var kv in merged)
        {
            hasher.AppendData(Encoding.UTF8.GetBytes(kv.Key.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            hasher.AppendData(sep);
            hasher.AppendData(Encoding.UTF8.GetBytes(kv.Value.Repo));
            hasher.AppendData(sep);
            hasher.AppendData(Encoding.UTF8.GetBytes(kv.Value.Title));
            hasher.AppendData(sep);
            hasher.AppendData(Encoding.UTF8.GetBytes(kv.Value.Body));
            hasher.AppendData(sep);
            hasher.AppendData(Encoding.UTF8.GetBytes(kv.Value.Created));
            hasher.AppendData(sep);
            hasher.AppendData(Encoding.UTF8.GetBytes(kv.Value.Updated));
            hasher.AppendData("\n"u8);
        }

        return (Convert.ToHexStringLower(hasher.GetHashAndReset()), merged.Count);
    }

    public static int SyncBackupImages()
    {
        var srcDir = Path.Combine(DataDir, "note_images");
        if (!Directory.Exists(srcDir)) return 0;

        Directory.CreateDirectory(AutoBackupImagesDir);
        int added = 0;

        foreach (var src in Directory.GetFiles(srcDir))
        {
            if (src.EndsWith(".pending", StringComparison.OrdinalIgnoreCase) ||
                src.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
                continue;

            var dest = Path.Combine(AutoBackupImagesDir, Path.GetFileName(src));
            if (File.Exists(dest)) continue;

            try
            {
                if (CreateHardLinkW(dest, src, IntPtr.Zero))
                {
                    added++;
                    continue;
                }

                var tmp = dest + ".tmp";
                File.Copy(src, tmp, overwrite: true);
                File.Move(tmp, dest, overwrite: true);
                added++;
            }
            catch { }
        }

        return added;
    }

    public static (bool DbUpdated, int ImagesAdded, int NoteCount) SyncAutoBackup(Database primaryDb)
    {
        Directory.CreateDirectory(BackupDir);

        var (hash, noteCount) = ComputeAllNotesFingerprint();
        var previousHash = primaryDb.GetSetting("last_auto_backup_hash");
        bool needsDbWrite = !string.Equals(hash, previousHash, StringComparison.Ordinal) ||
                            !File.Exists(AutoBackupDbPath) ||
                            new FileInfo(AutoBackupDbPath).Length == 0;

        bool dbUpdated = false;
        if (needsDbWrite)
        {
            noteCount = ExportDatabaseBackupFile(AutoBackupDbPath);
            primaryDb.SetSetting("last_auto_backup_hash", hash);
            dbUpdated = true;
        }

        int imagesAdded = SyncBackupImages();
        return (dbUpdated, imagesAdded, noteCount);
    }

    // ---- project fingerprint & rename handling ----

    public void SaveFingerprint(string repoPath, string fingerprint)
    {
        if (string.IsNullOrWhiteSpace(repoPath) || string.IsNullOrWhiteSpace(fingerprint)) return;
        lock (_lock)
        {
            using var cmd = _c.CreateCommand();
            cmd.CommandText = """
                INSERT INTO project_fingerprints(repo_path, fingerprint, updated_utc)
                VALUES($p, $f, $u)
                ON CONFLICT(repo_path) DO UPDATE SET fingerprint=$f, updated_utc=$u;
                """;
            cmd.Parameters.AddWithValue("$p", repoPath);
            cmd.Parameters.AddWithValue("$f", fingerprint);
            cmd.Parameters.AddWithValue("$u", DateTime.UtcNow.ToString("O"));
            cmd.ExecuteNonQuery();
        }
    }

    public Dictionary<string, string> GetAllFingerprints()
    {
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        lock (_lock)
        {
            using var cmd = _c.CreateCommand();
            cmd.CommandText = "SELECT repo_path, fingerprint FROM project_fingerprints";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var p = r.GetString(0);
                var f = r.GetString(1);
                if (!string.IsNullOrEmpty(p) && !string.IsNullOrEmpty(f))
                    dict[p] = f;
            }
        }
        return dict;
    }

    public bool MigrateProjectNotes(string oldRepoPath, string newRepoPath)
    {
        if (string.IsNullOrWhiteSpace(oldRepoPath) || string.IsNullOrWhiteSpace(newRepoPath)) return false;
        if (string.Equals(oldRepoPath, newRepoPath, StringComparison.OrdinalIgnoreCase)) return false;

        lock (_lock)
        {
            using var cmd = _c.CreateCommand();
            cmd.CommandText = "UPDATE notes SET repo_path=$new WHERE LOWER(repo_path)=LOWER($old)";
            cmd.Parameters.AddWithValue("$new", newRepoPath);
            cmd.Parameters.AddWithValue("$old", oldRepoPath);
            cmd.ExecuteNonQuery();

            using var delFp = _c.CreateCommand();
            delFp.CommandText = "DELETE FROM project_fingerprints WHERE LOWER(repo_path)=LOWER($old)";
            delFp.Parameters.AddWithValue("$old", oldRepoPath);
            delFp.ExecuteNonQuery();
        }

        // Also update remote server notes if available
        try
        {
            using var remote = CreateRemoteClient();
            if (remote != null)
            {
                var notes = remote.GetNotes();
                foreach (var note in notes.Where(n => string.Equals(n.RepoPath, oldRepoPath, StringComparison.OrdinalIgnoreCase)))
                {
                    remote.Update(note.Id, new ApiNoteWrite(
                        newRepoPath,
                        note.Title,
                        note.Body,
                        note.CreatedUtc,
                        DateTimeOffset.UtcNow,
                        note.UpdatedUtc
                    ));
                }
            }
        }
        catch { }

        return true;
    }

    /// <summary>Imports notes from a selected SQLite backup into the Server, then refreshes this PC's cache.</summary>
    public int ImportDatabaseBackup(string backupPath)
    {
        if (!File.Exists(backupPath))
            throw new FileNotFoundException("The selected backup database could not be found.", backupPath);

        var sourceBuilder = new SqliteConnectionStringBuilder
        {
            DataSource = Path.GetFullPath(backupPath),
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false,
            DefaultTimeout = 10
        };
        var notes = new List<ApiNoteWrite>();
        using (var source = new SqliteConnection(sourceBuilder.ToString()))
        {
            source.Open();
            using (var check = source.CreateCommand())
            {
                check.CommandText = "PRAGMA integrity_check;";
                var integrity = Convert.ToString(check.ExecuteScalar());
                if (!string.Equals(integrity, "ok", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("The selected file is not a healthy SQLite database: " + integrity);
            }

            using var cmd = source.CreateCommand();
            cmd.CommandText = """
                SELECT id, repo_path, title, body, created_utc, updated_utc
                FROM notes ORDER BY id;
                """;
            using var reader = cmd.ExecuteReader();
            var ids = new HashSet<long>();
            while (reader.Read())
            {
                var id = reader.GetInt64(0);
                if (id <= 0 || !ids.Add(id))
                    throw new InvalidDataException("The backup contains an invalid or duplicate note ID.");
                var created = DateTimeOffset.Parse(reader.GetString(4), System.Globalization.CultureInfo.InvariantCulture);
                var updated = DateTimeOffset.Parse(reader.GetString(5), System.Globalization.CultureInfo.InvariantCulture);
                notes.Add(new ApiNoteWrite(
                    reader.IsDBNull(1) ? "" : reader.GetString(1),
                    reader.GetString(2),
                    reader.GetString(3),
                    created,
                    updated,
                    null,
                    id));
            }
        }

        if (notes.Count == 0)
            throw new InvalidDataException("The selected database contains no notes.");

        using var remote = CreateRemoteClient()
            ?? throw new InvalidOperationException("Configure the Server notes API in Settings before importing a backup.");
        var imported = remote.Import(notes);
        var configuredUrl = GetConfiguredApiUrl();
        var serverNotes = remote.GetNotes();
        var refreshed = serverNotes.Select(n => NoteVM.FromDb(
            n.Id, n.RepoPath ?? "", n.Title ?? "", n.Body ?? "",
            n.CreatedUtc.UtcDateTime, n.UpdatedUtc.UtcDateTime)).ToList();
        ReplaceLocalNotes(refreshed);
        SetSetting("notes_api_initialized_for", configuredUrl);
        SetSetting("sync_revision", "0");
        _lastSyncRevision = 0;
        LastRemoteError = "";

        var siblingImagesDir = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(backupPath))!, "images");
        if (Directory.Exists(siblingImagesDir))
        {
            var destImagesDir = Path.Combine(DataDir, "note_images");
            Directory.CreateDirectory(destImagesDir);
            bool restoredAnyImage = false;
            foreach (var src in Directory.GetFiles(siblingImagesDir))
            {
                if (src.EndsWith(".pending", StringComparison.OrdinalIgnoreCase) ||
                    src.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
                    continue;

                var dest = Path.Combine(destImagesDir, Path.GetFileName(src));
                if (File.Exists(dest)) continue;
                try
                {
                    File.Copy(src, dest, overwrite: false);
                    var bytes = File.ReadAllBytes(dest);
                    var mime = NoteImageStore.DetectMimeType(bytes, dest);
                    var id = Path.GetFileNameWithoutExtension(dest);
                    if (!string.IsNullOrWhiteSpace(id))
                    {
                        File.WriteAllText(Path.Combine(destImagesDir, id + ".pending"), mime);
                        restoredAnyImage = true;
                    }
                }
                catch { }
            }
            if (restoredAnyImage)
                NoteImageStore.NotifyPendingImagesChanged();
        }

        return imported;
    }

    public void PublishRepositories(IReadOnlyCollection<string> repositoryPaths) =>
        PublishRepositoriesAsync(repositoryPaths).GetAwaiter().GetResult();

    public async Task PublishRepositoriesAsync(IReadOnlyCollection<string> repositoryPaths)
    {
        using var remote = CreateRemoteClient();
        if (remote is null) return;

        var signature = string.Join("\n", repositoryPaths.Where(p => !string.IsNullOrWhiteSpace(p)));
        var previousSignature = GetSetting("last_published_repos");
        if (string.Equals(signature, previousSignature, StringComparison.Ordinal))
        {
            LastRemoteError = "";
            return;
        }

        await remote.PublishRepositoriesAsync(repositoryPaths).ConfigureAwait(false);
        SetSetting("last_published_repos", signature);
        LastRemoteError = "";
    }

    public int GetCachedRecycleBinRetentionDays()
    {
        var raw = GetSetting(RecycleBinRetentionSettingKey);
        return int.TryParse(raw, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var days)
            ? Math.Max(0, days)
            : DefaultRecycleBinRetentionDays;
    }

    public async Task<int> GetRecycleBinRetentionDaysAsync(CancellationToken ct = default)
    {
        using var remote = CreateRemoteClient();
        if (remote == null) return GetCachedRecycleBinRetentionDays();

        var settings = await remote.GetServerSettingsAsync(ct).ConfigureAwait(false);
        var days = Math.Max(0, settings.RecycleBinRetentionDays);
        SetSetting(RecycleBinRetentionSettingKey, days.ToString(System.Globalization.CultureInfo.InvariantCulture));
        return days;
    }

    public async Task<int> SetRecycleBinRetentionDaysAsync(int days, CancellationToken ct = default)
    {
        if (days < 0 || days > 36500)
            throw new ArgumentOutOfRangeException(nameof(days), "Retention days must be between 0 (indefinite) and 36500.");

        using var remote = CreateRemoteClient();
        if (remote != null)
        {
            var saved = await remote.UpdateServerSettingsAsync(days, ct).ConfigureAwait(false);
            days = Math.Max(0, saved.RecycleBinRetentionDays);
        }

        SetSetting(RecycleBinRetentionSettingKey, days.ToString(System.Globalization.CultureInfo.InvariantCulture));
        return days;
    }

    public async Task<RecycleBinPage> GetRecycleBinPageAsync(
        int windowDays = 30,
        DateTimeOffset? beforeUtc = null,
        long? beforeId = null,
        int limit = 100,
        CancellationToken ct = default)
    {
        using var remote = CreateRemoteClient()
            ?? throw new InvalidOperationException("Configure the Server Notes API URL and key in Settings to view the Recycle Bin.");
        var dto = await remote.GetRecycleBinAsync(windowDays, beforeUtc, beforeId, limit, ct).ConfigureAwait(false);
        var retentionDays = Math.Max(0, dto.RetentionDays);
        SetSetting(RecycleBinRetentionSettingKey, retentionDays.ToString(System.Globalization.CultureInfo.InvariantCulture));
        var notes = dto.Notes.Select(n => new RecycleBinNote
        {
            Id = n.Id,
            RepoPath = n.RepoPath ?? "",
            Title = n.Title ?? "",
            Body = n.Body ?? "",
            CreatedUtc = n.CreatedUtc.UtcDateTime,
            UpdatedUtc = n.UpdatedUtc.UtcDateTime,
            DeletedUtc = n.DeletedUtc.UtcDateTime
        }).ToList();

        return new RecycleBinPage(
            notes,
            dto.TotalCount,
            retentionDays,
            dto.HasMore,
            dto.OlderCount,
            dto.NextBeforeUtc,
            dto.NextBeforeId);
    }

    public async Task<NoteVM> RestoreRecycleBinNoteAsync(long id, CancellationToken ct = default)
    {
        using var remote = CreateRemoteClient()
            ?? throw new InvalidOperationException("Configure the Server Notes API URL and key in Settings first.");
        var restored = await remote.RestoreRecycleBinNoteAsync(id, ct).ConfigureAwait(false);
        return NoteVM.FromDb(
            restored.Id,
            restored.RepoPath ?? "",
            restored.Title ?? "",
            restored.Body ?? "",
            restored.CreatedUtc.UtcDateTime,
            restored.UpdatedUtc.UtcDateTime);
    }

    public async Task PermanentlyDeleteRecycleBinNoteAsync(long id, CancellationToken ct = default)
    {
        using var remote = CreateRemoteClient()
            ?? throw new InvalidOperationException("Configure the Server Notes API URL and key in Settings first.");
        await remote.PermanentlyDeleteRecycleBinNoteAsync(id, ct).ConfigureAwait(false);
    }

    public async Task<int> EmptyRecycleBinAsync(CancellationToken ct = default)
    {
        using var remote = CreateRemoteClient()
            ?? throw new InvalidOperationException("Configure the Server Notes API URL and key in Settings first.");
        return await remote.EmptyRecycleBinAsync(ct).ConfigureAwait(false);
    }

    private NotesApiClient? CreateRemoteClient()
    {
        if (!_remoteEnabled) return null;
        var url = GetConfiguredApiUrl();
        if (url.Length == 0) return null;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            throw new InvalidOperationException("The central notes API URL must be a valid HTTP or HTTPS URL.");

        var key = GetConfiguredApiKey();
        if (key.Length == 0)
            throw new InvalidOperationException("The central notes API key is missing. Open Settings and enter it.");
        return new NotesApiClient(url, key);
    }

    private static ApiNoteWrite ToWrite(NoteVM n, DateTimeOffset? expected = null, bool preserveId = false) =>
        new(n.RepoPath, n.Title, n.Body,
            new DateTimeOffset(DateTime.SpecifyKind(n.CreatedUtc, DateTimeKind.Utc)),
            new DateTimeOffset(DateTime.SpecifyKind(n.UpdatedUtc, DateTimeKind.Utc)),
            expected,
            preserveId ? n.Id : null);

    private static void Bind(SqliteCommand cmd, NoteVM n)
    {
        cmd.Parameters.AddWithValue("$r", string.IsNullOrEmpty(n.RepoPath) ? DBNull.Value : n.RepoPath);
        cmd.Parameters.AddWithValue("$t", n.Title);
        cmd.Parameters.AddWithValue("$b", n.Body);
        cmd.Parameters.AddWithValue("$c", n.CreatedUtc.ToString("O"));
        cmd.Parameters.AddWithValue("$u", n.UpdatedUtc.ToString("O"));
    }

    private static DateTime ParseUtc(string s) =>
        DateTime.TryParse(s, null, System.Globalization.DateTimeStyles.RoundtripKind, out var d) ? d.ToUniversalTime() : DateTime.UtcNow;

    // ---- settings ----
    public string GetSetting(string key)
    {
        lock (_lock)
        {
            using var cmd = _c.CreateCommand();
            cmd.CommandText = "SELECT value FROM settings WHERE key=$k";
            cmd.Parameters.AddWithValue("$k", key);
            return cmd.ExecuteScalar() as string ?? "";
        }
    }

    public void SetSetting(string key, string value)
    {
        lock (_lock)
        {
            using var cmd = _c.CreateCommand();
            cmd.CommandText = "INSERT INTO settings(key,value) VALUES($k,$v) ON CONFLICT(key) DO UPDATE SET value=$v";
            cmd.Parameters.AddWithValue("$k", key);
            cmd.Parameters.AddWithValue("$v", value);
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>Secrets (API key) are encrypted with Windows DPAPI for the current user.</summary>
    public string GetSecret(string key)
    {
        var raw = GetSetting("secret:" + key);
        if (raw.Length == 0) return "";
        try
        {
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(raw), null, DataProtectionScope.CurrentUser));
        }
        catch { return ""; }
    }

    public void SetSecret(string key, string value)
    {
        if (value.Length == 0) { SetSetting("secret:" + key, ""); return; }
        var enc = ProtectedData.Protect(Encoding.UTF8.GetBytes(value), null, DataProtectionScope.CurrentUser);
        SetSetting("secret:" + key, Convert.ToBase64String(enc));
    }
}
