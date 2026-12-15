using System.IO;
using System.Threading;

namespace xRepoNotes.Services;

/// <summary>
/// Maintains a clean, self-contained automatic backup in %LOCALAPPDATA%\xRepoNotes\Backups
/// (xRepoNotes-latest.db + hardlinked images) so cloud backup tools like xBackup never touch
/// live SQLite -wal/-shm files.
/// </summary>
public static class AutoBackupService
{
    private const int DebounceMs = 15_000;
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static Database? _primaryDb;
    private static Timer? _debounceTimer;
    private static volatile bool _pending;

    public static void Initialize(Database primaryDb)
    {
        _primaryDb = primaryDb;
        _debounceTimer ??= new Timer(_ => _ = RunBackupAsync(), null, Timeout.Infinite, Timeout.Infinite);
    }

    public static Task EnsureUpToDateAsync() => RunBackupAsync();

    public static void ScheduleBackup()
    {
        if (_primaryDb == null) return;
        _pending = true;
        _debounceTimer?.Change(DebounceMs, Timeout.Infinite);
    }

    public static void ScheduleImageMirror()
    {
        _ = Task.Run(() =>
        {
            try
            {
                Database.SyncBackupImages();
            }
            catch (Exception ex)
            {
                LogError(ex);
            }
        });
    }

    public static void FlushIfPending()
    {
        if (!_pending || _primaryDb == null) return;
        _debounceTimer?.Change(Timeout.Infinite, Timeout.Infinite);

        Gate.Wait();
        try
        {
            _pending = false;
            Database.SyncAutoBackup(_primaryDb);
        }
        catch (Exception ex)
        {
            LogError(ex);
        }
        finally
        {
            Gate.Release();
        }
    }

    private static async Task RunBackupAsync()
    {
        var db = _primaryDb;
        if (db == null) return;

        await Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            _pending = false;
            await Task.Run(() => Database.SyncAutoBackup(db)).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            LogError(ex);
        }
        finally
        {
            Gate.Release();
        }
    }

    private static void LogError(Exception ex)
    {
        try
        {
            Directory.CreateDirectory(Database.DataDir);
            File.AppendAllText(
                Path.Combine(Database.DataDir, "crash.log"),
                $"[{DateTime.Now:O}] AutoBackup: {ex.Message}\n");
        }
        catch { }
    }
}
