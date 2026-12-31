using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;

namespace xRepoNotes.Services;

/// <summary>
/// One-way offsite backup of %LOCALAPPDATA%\xRepoNotes\Backups to a single PRIVATE GitHub repository.
/// Strictly refuses public repositories and avoids unnecessary GitHub API/push calls by checking
/// local git status before touching the network.
/// </summary>
public static class GitHubBackupService
{
    public const string DefaultRepoName = "xRepoNotes-Backup";
    public const int DefaultIntervalHours = 1;
    public const int MinIntervalHours = 1;
    public const int MaxIntervalHours = 24;

    public const string TokenSecretKey = "github_backup_token";
    public const string EnabledSettingKey = "github_backup_enabled";
    public const string UserSettingKey = "github_backup_user";
    public const string RepoSettingKey = "github_backup_repo";
    public const string IntervalHoursSettingKey = "github_backup_interval_hours";
    public const string LastCheckUtcSettingKey = "github_backup_last_check_utc";
    public const string LastPushUtcSettingKey = "github_backup_last_push_utc";
    public const string LastStatusSettingKey = "github_backup_last_status";

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly HttpClient Http = CreateHttpClient();
    private static readonly Regex ValidRepoNameRegex = new(@"^[A-Za-z0-9._-]{1,100}$", RegexOptions.Compiled);

    private static Database? _db;
    private static Timer? _timer;
    private static string? _verifiedPrivateRepoKey; // "owner/repo" verified private in this session

    public sealed record GitHubAccountInfo(string Login, string DisplayName);
    public sealed record BackupRunResult(bool Success, bool Pushed, string Message);
    public sealed record BackupStatusSnapshot(
        bool IsSignedIn,
        bool IsEnabled,
        string Username,
        string RepoName,
        int IntervalHours,
        DateTimeOffset? LastCheckUtc,
        DateTimeOffset? LastPushUtc,
        string LastStatus);

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("xRepoNotes-Backup/1.0");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        client.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
        return client;
    }

    public static void Initialize(Database db)
    {
        _db = db;
        RescheduleTimer();
    }

    public static void Shutdown()
    {
        _timer?.Dispose();
        _timer = null;
    }

    public static void RescheduleTimer()
    {
        var db = _db;
        if (db == null) return;

        var status = GetStatus(db);
        if (!status.IsEnabled || !status.IsSignedIn)
        {
            _timer?.Change(Timeout.Infinite, Timeout.Infinite);
            return;
        }

        var interval = TimeSpan.FromHours(status.IntervalHours);
        var now = DateTimeOffset.UtcNow;
        TimeSpan dueTime;

        if (status.LastCheckUtc is DateTimeOffset lastCheck)
        {
            var elapsed = now - lastCheck;
            if (elapsed >= interval)
                dueTime = TimeSpan.FromSeconds(60); // Wait 60s after startup/config before first check
            else
                dueTime = interval - elapsed;
        }
        else
        {
            dueTime = TimeSpan.FromSeconds(60);
        }

        if (_timer == null)
        {
            _timer = new Timer(_ => _ = RunScheduledCheckAsync(), null, dueTime, interval);
        }
        else
        {
            _timer.Change(dueTime, interval);
        }
    }

    public static BackupStatusSnapshot GetStatus(Database db)
    {
        var token = db.GetSecret(TokenSecretKey).Trim();
        var user = db.GetSetting(UserSettingKey).Trim();
        var repo = SanitizeRepoName(db.GetSetting(RepoSettingKey));
        var enabled = string.Equals(db.GetSetting(EnabledSettingKey), "true", StringComparison.OrdinalIgnoreCase);
        var hours = ClampIntervalHours(db.GetSetting(IntervalHoursSettingKey));

        DateTimeOffset? lastCheck = DateTimeOffset.TryParse(db.GetSetting(LastCheckUtcSettingKey), out var lc) ? lc : null;
        DateTimeOffset? lastPush = DateTimeOffset.TryParse(db.GetSetting(LastPushUtcSettingKey), out var lp) ? lp : null;
        var lastStatus = db.GetSetting(LastStatusSettingKey).Trim();

        return new BackupStatusSnapshot(
            IsSignedIn: !string.IsNullOrWhiteSpace(token) && !string.IsNullOrWhiteSpace(user),
            IsEnabled: enabled,
            Username: user,
            RepoName: repo,
            IntervalHours: hours,
            LastCheckUtc: lastCheck,
            LastPushUtc: lastPush,
            LastStatus: lastStatus);
    }

    public static int ClampIntervalHours(string? raw)
    {
        if (int.TryParse(raw, out var h))
            return Math.Clamp(h, MinIntervalHours, MaxIntervalHours);
        return DefaultIntervalHours;
    }

    public static string SanitizeRepoName(string? raw)
    {
        var trimmed = (raw ?? "").Trim();
        return string.IsNullOrWhiteSpace(trimmed) ? DefaultRepoName : trimmed;
    }

    public static bool IsValidRepoName(string? repoName) =>
        !string.IsNullOrWhiteSpace(repoName) && ValidRepoNameRegex.IsMatch(repoName.Trim());

    public static void SaveConfiguration(Database db, bool enabled, string repoName, int intervalHours)
    {
        var cleanRepo = SanitizeRepoName(repoName);
        if (!IsValidRepoName(cleanRepo))
            throw new ArgumentException("Repository name may only contain letters, numbers, '.', '-', and '_'.");

        var prevRepo = SanitizeRepoName(db.GetSetting(RepoSettingKey));
        if (!string.Equals(prevRepo, cleanRepo, StringComparison.OrdinalIgnoreCase))
            _verifiedPrivateRepoKey = null;

        db.SetSetting(EnabledSettingKey, enabled ? "true" : "false");
        db.SetSetting(RepoSettingKey, cleanRepo);
        db.SetSetting(IntervalHoursSettingKey, Math.Clamp(intervalHours, MinIntervalHours, MaxIntervalHours).ToString());

        RescheduleTimer();
    }

    public static void SignOut(Database db)
    {
        db.SetSecret(TokenSecretKey, "");
        db.SetSetting(UserSettingKey, "");
        db.SetSetting(EnabledSettingKey, "false");
        db.SetSetting(LastStatusSettingKey, "Signed out");
        _verifiedPrivateRepoKey = null;
        RescheduleTimer();
    }

    /// <summary>
    /// Verifies a GitHub Personal Access Token against GitHub's /user endpoint.
    /// </summary>
    public static async Task<GitHubAccountInfo> VerifyTokenAsync(string token, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(token))
            throw new InvalidOperationException("Please enter a GitHub Personal Access Token.");

        using var req = new HttpRequestMessage(HttpMethod.Get, "https://api.github.com/user");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Trim());

        using var resp = await Http.SendAsync(req, ct).ConfigureAwait(false);
        var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

        if (resp.StatusCode == HttpStatusCode.Unauthorized)
            throw new InvalidOperationException("GitHub rejected this token (401 Unauthorized). Check that the token is valid and has not expired.");

        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException($"GitHub sign-in failed ({(int)resp.StatusCode}): {ExtractGitHubError(body)}");

        using var doc = JsonDocument.Parse(body);
        var login = doc.RootElement.TryGetProperty("login", out var l) ? l.GetString() ?? "" : "";
        var name = doc.RootElement.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";

        if (string.IsNullOrWhiteSpace(login))
            throw new InvalidOperationException("GitHub did not return an account username.");

        return new GitHubAccountInfo(login, string.IsNullOrWhiteSpace(name) ? login : name);
    }

    public static async Task<GitHubAccountInfo> SignInAsync(Database db, string token, CancellationToken ct = default)
    {
        var cleanToken = token.Trim();
        var account = await VerifyTokenAsync(cleanToken, ct).ConfigureAwait(false);

        db.SetSecret(TokenSecretKey, cleanToken);
        db.SetSetting(UserSettingKey, account.Login);
        if (string.IsNullOrWhiteSpace(db.GetSetting(RepoSettingKey)))
            db.SetSetting(RepoSettingKey, DefaultRepoName);
        if (string.IsNullOrWhiteSpace(db.GetSetting(IntervalHoursSettingKey)))
            db.SetSetting(IntervalHoursSettingKey, DefaultIntervalHours.ToString());

        _verifiedPrivateRepoKey = null;
        RescheduleTimer();
        return account;
    }

    private static async Task RunScheduledCheckAsync()
    {
        var db = _db;
        if (db == null) return;

        var status = GetStatus(db);
        if (!status.IsEnabled || !status.IsSignedIn) return;

        await RunBackupAsync(db, manual: false).ConfigureAwait(false);
    }

    /// <summary>
    /// Performs a smart one-way backup of %LOCALAPPDATA%\xRepoNotes\Backups to the configured
    /// PRIVATE GitHub repository. If nothing changed locally since the last push, zero GitHub
    /// API or git push calls are made.
    /// </summary>
    public static async Task<BackupRunResult> RunBackupAsync(Database db, bool manual, CancellationToken ct = default)
    {
        await Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var token = db.GetSecret(TokenSecretKey).Trim();
            var owner = db.GetSetting(UserSettingKey).Trim();
            var repo = SanitizeRepoName(db.GetSetting(RepoSettingKey));

            if (string.IsNullOrWhiteSpace(token) || string.IsNullOrWhiteSpace(owner))
                return new BackupRunResult(false, false, "GitHub account is not signed in.");

            if (!IsValidRepoName(repo))
                return new BackupRunResult(false, false, $"Invalid repository name: '{repo}'.");

            // 1. Ensure local %LOCALAPPDATA%\xRepoNotes\Backups is fresh.
            await AutoBackupService.EnsureUpToDateAsync().ConfigureAwait(false);
            var backupDir = Database.BackupDir;
            Directory.CreateDirectory(backupDir);

            // 2. Ensure git is available and Backups directory is initialized as a git repository.
            await EnsureLocalGitRepoAsync(backupDir, owner, repo, ct).ConfigureAwait(false);

            // 3. Check if anything actually changed locally before touching GitHub.
            var statusOut = await RunGitAsync(backupDir, "status --porcelain", token: null, ct).ConfigureAwait(false);
            var hasWorkingChanges = !string.IsNullOrWhiteSpace(statusOut.Stdout);
            var hasHeadCommit = (await RunGitAsync(backupDir, "rev-parse --verify HEAD", token: null, ct, throwOnError: false).ConfigureAwait(false)).ExitCode == 0;
            var hasNeverPushed = string.IsNullOrWhiteSpace(db.GetSetting(LastPushUtcSettingKey));

            var nowUtc = DateTimeOffset.UtcNow;
            db.SetSetting(LastCheckUtcSettingKey, nowUtc.ToString("O"));

            if (!hasWorkingChanges && hasHeadCommit && !hasNeverPushed)
            {
                var msg = "Up to date (no local changes since last backup)";
                db.SetSetting(LastStatusSettingKey, msg);
                return new BackupRunResult(true, false, msg);
            }

            // 4. Verify (or create) the single PRIVATE GitHub repository.
            //    STRICTLY REFUSES any public repository.
            await EnsurePrivateGitHubRepoAsync(token, owner, repo, ct).ConfigureAwait(false);

            // 5. Stage and commit if there are working tree changes or no commit yet.
            if (hasWorkingChanges || !hasHeadCommit)
            {
                await RunGitAsync(backupDir, "add -A", token: null, ct).ConfigureAwait(false);

                // Re-check staged changes in case only ignored files changed.
                var diffCached = await RunGitAsync(backupDir, "diff --cached --quiet", token: null, ct, throwOnError: false).ConfigureAwait(false);
                if (diffCached.ExitCode != 0 || !hasHeadCommit)
                {
                    var commitMsg = $"xRepoNotes backup {nowUtc:yyyy-MM-dd HH:mm:ss} UTC";
                    await RunGitAsync(backupDir, $"commit -m \"{commitMsg}\"", token: null, ct).ConfigureAwait(false);
                }
                else if (!hasNeverPushed)
                {
                    var msg = "Up to date (no trackable changes)";
                    db.SetSetting(LastStatusSettingKey, msg);
                    return new BackupRunResult(true, false, msg);
                }
            }

            // 6. One-way push to origin main using transient auth header (token is NEVER written to .git/config).
            var pushResult = await RunGitAsync(backupDir, "push -u origin main", token, ct, throwOnError: false).ConfigureAwait(false);
            if (pushResult.ExitCode != 0)
            {
                var err = SanitizeGitOutput(pushResult.Stderr + "\n" + pushResult.Stdout, token);
                if (err.Contains("non-fast-forward", StringComparison.OrdinalIgnoreCase) ||
                    err.Contains("fetch first", StringComparison.OrdinalIgnoreCase))
                {
                    err = $"Remote private repo '{owner}/{repo}' already contains backup history from another machine. " +
                          "To protect your existing offsite backup, xRepoNotes will not overwrite it automatically. " +
                          "Choose a new private repo name in GitHub Backup settings if you want a fresh backup repo.";
                }
                db.SetSetting(LastStatusSettingKey, $"Backup failed: {err}");
                LogError(err);
                return new BackupRunResult(false, false, err);
            }

            db.SetSetting(LastPushUtcSettingKey, DateTimeOffset.UtcNow.ToString("O"));
            var okMsg = $"Backed up to private repo {owner}/{repo}";
            db.SetSetting(LastStatusSettingKey, okMsg);
            return new BackupRunResult(true, true, okMsg);
        }
        catch (Exception ex)
        {
            var msg = ex.Message;
            db.SetSetting(LastCheckUtcSettingKey, DateTimeOffset.UtcNow.ToString("O"));
            db.SetSetting(LastStatusSettingKey, $"Backup failed: {msg}");
            LogError(msg);
            return new BackupRunResult(false, false, msg);
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>
    /// Ensures the target GitHub repository exists and is STRICTLY PRIVATE.
    /// Public repositories are unconditionally rejected; newly created repositories are
    /// hardcoded with private = true.
    /// </summary>
    private static async Task EnsurePrivateGitHubRepoAsync(string token, string owner, string repo, CancellationToken ct)
    {
        var repoKey = $"{owner}/{repo}";
        if (string.Equals(_verifiedPrivateRepoKey, repoKey, StringComparison.OrdinalIgnoreCase))
            return;

        // Check if repository already exists.
        using (var getReq = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{Uri.EscapeDataString(owner)}/{Uri.EscapeDataString(repo)}"))
        {
            getReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var getResp = await Http.SendAsync(getReq, ct).ConfigureAwait(false);
            var getBody = await getResp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

            if (getResp.IsSuccessStatusCode)
            {
                using var doc = JsonDocument.Parse(getBody);
                var isPrivate = doc.RootElement.TryGetProperty("private", out var p) && p.ValueKind == JsonValueKind.True;
                if (!isPrivate)
                {
                    throw new InvalidOperationException(
                        $"Refused: '{owner}/{repo}' is a PUBLIC repository. xRepoNotes ONLY allows PRIVATE repositories for backups.");
                }

                _verifiedPrivateRepoKey = repoKey;
                return;
            }

            if (getResp.StatusCode != HttpStatusCode.NotFound)
            {
                throw new InvalidOperationException(
                    $"Could not verify GitHub repository '{owner}/{repo}' ({(int)getResp.StatusCode}): {ExtractGitHubError(getBody)}");
            }
        }

        // Repository does not exist yet -> create it STRICTLY PRIVATE (hardcoded private: true).
        var payload = JsonSerializer.Serialize(new
        {
            name = repo,
            description = "Private offsite backup for xRepoNotes (automated backup only)",
            @private = true,
            auto_init = false
        });

        using var createReq = new HttpRequestMessage(HttpMethod.Post, "https://api.github.com/user/repos")
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json")
        };
        createReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        using var createResp = await Http.SendAsync(createReq, ct).ConfigureAwait(false);
        var createBody = await createResp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

        if (!createResp.IsSuccessStatusCode)
        {
            throw new InvalidOperationException(
                $"Could not create private repository '{repo}' ({(int)createResp.StatusCode}): {ExtractGitHubError(createBody)}");
        }

        using (var createdDoc = JsonDocument.Parse(createBody))
        {
            var isPrivate = createdDoc.RootElement.TryGetProperty("private", out var p) && p.ValueKind == JsonValueKind.True;
            if (!isPrivate)
            {
                throw new InvalidOperationException(
                    $"Safety check failed: GitHub did not confirm '{owner}/{repo}' as private. Aborting backup.");
            }
        }

        _verifiedPrivateRepoKey = repoKey;
    }

    private static async Task EnsureLocalGitRepoAsync(string backupDir, string owner, string repo, CancellationToken ct)
    {
        var gitDir = Path.Combine(backupDir, ".git");
        if (!Directory.Exists(gitDir))
        {
            await RunGitAsync(backupDir, "init -b main", token: null, ct).ConfigureAwait(false);
        }

        // Ensure we are on branch 'main'.
        await RunGitAsync(backupDir, "branch -M main", token: null, ct, throwOnError: false).ConfigureAwait(false);

        // Local git identity (only affects Backups repo, never touches user's global git config).
        await RunGitAsync(backupDir, $"config user.name \"{owner}\"", token: null, ct).ConfigureAwait(false);
        await RunGitAsync(backupDir, $"config user.email \"{owner}@users.noreply.github.com\"", token: null, ct).ConfigureAwait(false);

        // Ensure a clean .gitignore inside Backups so temp/lock files are never committed.
        var gitignorePath = Path.Combine(backupDir, ".gitignore");
        if (!File.Exists(gitignorePath))
        {
            await File.WriteAllTextAsync(gitignorePath, "*.tmp\n*.bak\n*-wal\n*-shm\n", ct).ConfigureAwait(false);
        }

        // Configure clean origin URL (NO token embedded in .git/config).
        var remoteUrl = $"https://github.com/{owner}/{repo}.git";
        var existingRemote = await RunGitAsync(backupDir, "remote get-url origin", token: null, ct, throwOnError: false).ConfigureAwait(false);
        if (existingRemote.ExitCode != 0)
        {
            await RunGitAsync(backupDir, $"remote add origin \"{remoteUrl}\"", token: null, ct).ConfigureAwait(false);
        }
        else if (!string.Equals(existingRemote.Stdout.Trim(), remoteUrl, StringComparison.OrdinalIgnoreCase))
        {
            await RunGitAsync(backupDir, $"remote set-url origin \"{remoteUrl}\"", token: null, ct).ConfigureAwait(false);
        }
    }

    private sealed record GitCommandResult(int ExitCode, string Stdout, string Stderr);

    private static async Task<GitCommandResult> RunGitAsync(
        string workingDir,
        string arguments,
        string? token,
        CancellationToken ct,
        bool throwOnError = true)
    {
        var fullArgs = arguments;
        if (!string.IsNullOrEmpty(token))
        {
            var basic = Convert.ToBase64String(Encoding.UTF8.GetBytes($"x-access-token:{token}"));
            fullArgs = $"-c credential.helper= -c http.extraHeader=\"AUTHORIZATION: basic {basic}\" {arguments}";
        }

        var psi = new ProcessStartInfo
        {
            FileName = "git",
            Arguments = fullArgs,
            WorkingDirectory = workingDir,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        psi.Environment["GIT_TERMINAL_PROMPT"] = "0";

        using var proc = new Process { StartInfo = psi };
        try
        {
            proc.Start();
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException("Git is not installed or not available on PATH. Please install Git for Windows to use GitHub backups.", ex);
        }

        var stdoutTask = proc.StandardOutput.ReadToEndAsync(ct);
        var stderrTask = proc.StandardError.ReadToEndAsync(ct);
        await proc.WaitForExitAsync(ct).ConfigureAwait(false);

        var stdout = await stdoutTask.ConfigureAwait(false);
        var stderr = await stderrTask.ConfigureAwait(false);

        if (throwOnError && proc.ExitCode != 0)
        {
            var cleaned = SanitizeGitOutput(string.IsNullOrWhiteSpace(stderr) ? stdout : stderr, token);
            throw new InvalidOperationException($"Git error: {cleaned}");
        }

        return new GitCommandResult(proc.ExitCode, stdout, stderr);
    }

    private static string SanitizeGitOutput(string text, string? token)
    {
        var result = (text ?? "").Trim();
        if (!string.IsNullOrEmpty(token))
            result = result.Replace(token, "***", StringComparison.Ordinal);
        return result.Length > 400 ? result[..400] + "…" : result;
    }

    private static string ExtractGitHubError(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("message", out var msg))
                return msg.GetString() ?? body;
        }
        catch { }
        return body.Length > 200 ? body[..200] : body;
    }

    private static void LogError(string message)
    {
        try
        {
            Directory.CreateDirectory(Database.DataDir);
            File.AppendAllText(
                Path.Combine(Database.DataDir, "crash.log"),
                $"[{DateTime.Now:O}] GitHubBackup: {message}\n");
        }
        catch { }
    }
}
