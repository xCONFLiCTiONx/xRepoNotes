using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows.Media;

namespace xRepoNotes.Models;

public enum NoteScope
{
    Personal,
    Projects,
    Work,
    VaultPersonal,
    VaultProjects,
    VaultWork,
    VaultLocked
}

public static class RepoColors
{
    private static readonly Dictionary<string, (Brush accent, Brush chip, Brush card)> Cache = new(StringComparer.OrdinalIgnoreCase);

    public static (Brush accent, Brush chip, Brush card) For(string repoPath)
    {
        var unwrapped = xRepoNotes.Services.Database.UnwrapRepoPath(repoPath).Trim();
        if (Cache.TryGetValue(unwrapped, out var c)) return c;

        Color accent;
        if (unwrapped.Length == 0 ||
            string.Equals(unwrapped, "General", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(unwrapped, xRepoNotes.Services.Database.PersonalRepoPath, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(unwrapped, xRepoNotes.Services.Database.ProjectsRepoPath, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(unwrapped, xRepoNotes.Services.Database.WorkRepoPath, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(unwrapped, "work", StringComparison.OrdinalIgnoreCase))
        {
            accent = Color.FromRgb(0x8A, 0x94, 0xA6);
        }
        else
        {
            var normalized = unwrapped.TrimEnd('\\', '/');
            var name = Path.GetFileName(normalized).Trim().ToLowerInvariant();
            if (name.Length == 0 || name == "general")
            {
                accent = Color.FromRgb(0x8A, 0x94, 0xA6);
            }
            else
            {
                uint h = 2166136261;
                foreach (var ch in name) h = (h ^ ch) * 16777619;
                accent = FromHsl(h % 360, 0.60, 0.64);
            }
        }
        var chip = Color.FromArgb(0x30, accent.R, accent.G, accent.B);
        // card = Bg2 (#1E232B) tinted with the accent
        byte Mix(byte bg, byte a) => (byte)(bg + (a - bg) * 0.10);
        var card = Color.FromRgb(Mix(0x1E, accent.R), Mix(0x23, accent.G), Mix(0x2B, accent.B));

        static Brush F(Color col) { var b = new SolidColorBrush(col); b.Freeze(); return b; }
        return Cache[unwrapped] = (F(accent), F(chip), F(card));
    }

    private static Color FromHsl(double h, double s, double l)
    {
        double c = (1 - Math.Abs(2 * l - 1)) * s, x = c * (1 - Math.Abs(h / 60 % 2 - 1)), m = l - c / 2;
        (double r, double g, double b) = (int)(h / 60) switch
        {
            0 => (c, x, 0d), 1 => (x, c, 0d), 2 => (0d, c, x), 3 => (0d, x, c), 4 => (x, 0d, c), _ => (c, 0d, x)
        };
        return Color.FromRgb((byte)((r + m) * 255), (byte)((g + m) * 255), (byte)((b + m) * 255));
    }
}

public sealed class NoteVM : INotifyPropertyChanged
{
    private string _title = "", _body = "", _repo = "";
    private bool _busy, _canUndo, _isEditingInline;
    private string _busyText = "";
    private DateTime _updated;

    public long Id { get; set; }
    public string ClientId { get; set; } = Guid.NewGuid().ToString("N");
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedUtc { get => _updated; private set { _updated = value; Raise(); Raise(nameof(UpdatedText)); } }
    public DateTime ServerUpdatedUtc { get; private set; }
    public string LastSyncedBody { get; set; } = "";
    public string LastSyncedTitle { get; set; } = "";
    public string LastSyncedRepoPath { get; set; } = "";

    /// <summary>Raised when the user (or AI) changes persisted content.</summary>
    public event Action<NoteVM>? Edited;
    public event PropertyChangedEventHandler? PropertyChanged;

    public CancellationTokenSource? AiCts { get; set; }
    private string _undoBody = "";

    public static NoteVM FromDb(long id, string repo, string title, string body, DateTime created, DateTime updated, string clientId = "", DateTime? serverUpdatedUtc = null, string? lastSyncedBody = null, string? lastSyncedTitle = null, string? lastSyncedRepoPath = null) =>
        new() { Id = id, ClientId = string.IsNullOrWhiteSpace(clientId) ? "legacy:" + id : clientId, _repo = repo, _title = title, _body = body, CreatedUtc = created, _updated = updated, ServerUpdatedUtc = serverUpdatedUtc ?? updated, LastSyncedBody = lastSyncedBody ?? body, LastSyncedTitle = lastSyncedTitle ?? title, LastSyncedRepoPath = lastSyncedRepoPath ?? repo };

    public void MarkServerSaved(DateTime updatedUtc)
    {
        ServerUpdatedUtc = DateTime.SpecifyKind(updatedUtc, DateTimeKind.Utc);
        UpdatedUtc = ServerUpdatedUtc;
    }

    public void ApplyServerState(string repo, string title, string body, DateTime createdUtc, DateTime updatedUtc)
    {
        repo ??= "";
        title ??= "";
        body ??= "";

        if (!string.Equals(_repo, repo, StringComparison.Ordinal))
        {
            _repo = repo;
            Raise(nameof(RepoPath));
            Raise(nameof(RepoLabel));
            Raise(nameof(AccentBrush));
            Raise(nameof(ChipBrush));
            Raise(nameof(CardBrush));
            Raise(nameof(VaultActionText));
            Raise(nameof(VaultActionToolTip));
        }
        if (!string.Equals(_title, title, StringComparison.Ordinal))
        {
            _title = title;
            Raise(nameof(Title));
            Raise(nameof(HasTitle));
        }
        if (!string.Equals(_body, body, StringComparison.Ordinal))
        {
            _body = body;
            Raise(nameof(Body));
            Raise(nameof(EditableBody));
            Raise(nameof(HasBody));
            CanUndo = false;
        }
        CreatedUtc = createdUtc;
        MarkServerSaved(updatedUtc);
        LastSyncedRepoPath = repo;
        LastSyncedTitle = title;
        LastSyncedBody = body;
    }

    public void SetRepoPathSilent(string repo)
    {
        repo ??= "";
        if (string.Equals(_repo, repo, StringComparison.Ordinal)) return;
        _repo = repo;
        UpdatedUtc = DateTime.UtcNow;
        Raise(nameof(RepoPath));
        Raise(nameof(RepoLabel));
        Raise(nameof(AccentBrush));
        Raise(nameof(ChipBrush));
        Raise(nameof(CardBrush));
        Raise(nameof(VaultActionText));
        Raise(nameof(VaultActionToolTip));
    }

    public string Title
    {
        get => _title;
        set
        {
            if (_title != value)
            {
                _title = value;
                Raise();
                Raise(nameof(HasTitle));
                UserEdit();
            }
        }
    }

    public bool HasTitle => !string.IsNullOrWhiteSpace(_title);

    private bool _updatingEditableBody;

    public string Body
    {
        get => _body;
        set
        {
            if (_body != value)
            {
                _body = value;
                Raise();
                if (!_updatingEditableBody)
                    Raise(nameof(EditableBody));
                Raise(nameof(HasBody));
                CanUndo = false;
                UserEdit();
            }
        }
    }

    public string EditableBody
    {
        get => Services.NoteImageStore.StripInternalImageMarkdown(_body);
        set
        {
            var imageIds = Services.NoteImageStore.ExtractImageIds(_body);
            var combined = Services.NoteImageStore.CombineBodyAndImages(value, imageIds);
            if (_body != combined)
            {
                _updatingEditableBody = true;
                try { Body = combined; }
                finally { _updatingEditableBody = false; }
            }
        }
    }

    public bool HasBody => !string.IsNullOrWhiteSpace(_body);

    public bool IsEditingInline
    {
        get => _isEditingInline;
        set
        {
            if (_isEditingInline != value)
            {
                _isEditingInline = value;
                Raise();
                Raise(nameof(QuickEditIcon));
                Raise(nameof(QuickEditToolTip));
            }
        }
    }

    public string QuickEditIcon => IsEditingInline ? "\uE73E" : "\uE70F";
    public string QuickEditToolTip => IsEditingInline ? "Done / Preview" : "Quick edit inline";

    public string RepoPath
    {
        get => _repo;
        set
        {
            value ??= "";
            if (_repo == value) return;
            _repo = value;
            Raise();
            Raise(nameof(RepoLabel)); Raise(nameof(AccentBrush)); Raise(nameof(ChipBrush)); Raise(nameof(CardBrush));
            UserEdit();
        }
    }

    private string EffectiveRepoPath => xRepoNotes.Services.Database.UnwrapRepoPath(_repo);
    public string RepoLabel =>
        EffectiveRepoPath.Length == 0 ||
        string.Equals(EffectiveRepoPath, xRepoNotes.Services.Database.ProjectsRepoPath, StringComparison.OrdinalIgnoreCase)
            ? "General"
            : Path.GetFileName(EffectiveRepoPath.TrimEnd('\\', '/'));
    public bool IsInVault => xRepoNotes.Services.Database.IsVaultPersonalRepoPath(_repo) || xRepoNotes.Services.Database.IsVaultProjectsRepoPath(_repo) || xRepoNotes.Services.Database.IsVaultWorkRepoPath(_repo) || xRepoNotes.Services.Database.IsVaultLockedRepoPath(_repo);
    public string VaultActionText => IsInVault ? "↩ Restore" : "🔒 Vault";
    public string VaultActionToolTip => IsInVault ? "Move note out of Vault" : "Send note to Vault";
    public Brush AccentBrush => RepoColors.For(EffectiveRepoPath).accent;
    public Brush ChipBrush => RepoColors.For(EffectiveRepoPath).chip;
    public Brush CardBrush => RepoColors.For(EffectiveRepoPath).card;
    public string UpdatedText => UpdatedUtc.ToLocalTime().ToString("MMM d, h:mm tt");

    public bool IsBusy { get => _busy; set { _busy = value; Raise(); } }
    public string BusyText { get => _busyText; set { _busyText = value; Raise(); } }
    public bool CanUndo { get => _canUndo; set { _canUndo = value; Raise(); } }

    public void ApplyAi(string markdown)
    {
        _undoBody = _body;
        _body = markdown;
        Raise(nameof(Body));
        Raise(nameof(EditableBody));
        Raise(nameof(HasBody));
        UserEdit();
        CanUndo = true;
    }

    public void UndoAi()
    {
        if (!CanUndo) return;
        _body = _undoBody;
        Raise(nameof(Body));
        Raise(nameof(EditableBody));
        Raise(nameof(HasBody));
        UserEdit();
        CanUndo = false;
    }

    private void UserEdit()
    {
        UpdatedUtc = DateTime.UtcNow;
        Edited?.Invoke(this);
    }

    private void Raise([CallerMemberName] string? n = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
}

public sealed class RepoChoice
{
    public string Path { get; init; } = "";
    public string Name { get; init; } = "";
    public override string ToString() => Name;
}

public sealed class SidebarEntry : INotifyPropertyChanged
{
    private int _count;
    private bool _isDefaultTab;
    public string? Key { get; init; }          // null = all notes, "" = general, otherwise repo path
    public string Display { get; init; } = "";
    public bool IsRepo { get; init; }
    public bool Missing { get; init; }
    public Brush Dot { get; init; } = Brushes.Gray;
    public string Tip => Missing ? "Folder not found under the repos directory" : Key ?? "";
    public int Count { get => _count; set { _count = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Count))); } }
    public bool IsDefaultTab { get => _isDefaultTab; set { _isDefaultTab = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsDefaultTab))); } }
    public event PropertyChangedEventHandler? PropertyChanged;
}

public sealed class RecycleBinNote
{
    public long Id { get; init; }
    public string RepoPath { get; init; } = "";
    public string Title { get; init; } = "";
    public string Body { get; init; } = "";
    public DateTime CreatedUtc { get; init; }
    public DateTime UpdatedUtc { get; init; }
    public DateTime DeletedUtc { get; init; }

    public bool HasBody => !string.IsNullOrWhiteSpace(Body);

    public string DisplayTitle
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(Title)) return Title;
            var firstLine = Body.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0);
            if (!string.IsNullOrEmpty(firstLine))
                return firstLine.Length > 50 ? firstLine[..50] + "…" : firstLine;
            return "Untitled";
        }
    }

    public string SourceLabel
    {
        get
        {
            if (xRepoNotes.Services.Database.IsVaultPersonalRepoPath(RepoPath)) return "Vault · Personal";
            if (xRepoNotes.Services.Database.IsVaultProjectsRepoPath(RepoPath))
            {
                var sub = xRepoNotes.Services.Database.UnwrapRepoPath(RepoPath);
                return string.IsNullOrWhiteSpace(sub) ? "Vault · Projects" : $"Vault · {Path.GetFileName(sub.TrimEnd('\\', '/'))}";
            }
            if (xRepoNotes.Services.Database.IsVaultWorkRepoPath(RepoPath)) return "Vault · Work";
            if (xRepoNotes.Services.Database.IsVaultLockedRepoPath(RepoPath)) return "Vault · Server Vault";
            if (xRepoNotes.Services.Database.IsWorkRepoPath(RepoPath))
            {
                var tab = xRepoNotes.Services.Database.GetTabNameForScope(NoteScope.Work, RepoPath);
                return string.IsNullOrWhiteSpace(tab) ? "Work Notebook" : $"Work · {tab}";
            }
            if (xRepoNotes.Services.Database.IsProjectsRepoPath(RepoPath))
            {
                var unwrapped = xRepoNotes.Services.Database.UnwrapRepoPath(RepoPath);
                var leaf = string.IsNullOrWhiteSpace(unwrapped) || string.Equals(unwrapped, xRepoNotes.Services.Database.ProjectsRepoPath, StringComparison.OrdinalIgnoreCase)
                    ? "General"
                    : Path.GetFileName(unwrapped.TrimEnd('\\', '/'));
                return $"Projects · {leaf}";
            }
            var personalTab = xRepoNotes.Services.Database.GetTabNameForScope(NoteScope.Personal, RepoPath);
            return string.IsNullOrWhiteSpace(personalTab) ? "Personal Notebook" : $"Personal · {personalTab}";
        }
    }

    public string DeletedText => "Deleted " + DeletedUtc.ToLocalTime().ToString("MMM d, yyyy h:mm tt");

    private string EffectiveRepoPath => xRepoNotes.Services.Database.UnwrapRepoPath(RepoPath);
    public Brush AccentBrush => RepoColors.For(EffectiveRepoPath).accent;
    public Brush ChipBrush => RepoColors.For(EffectiveRepoPath).chip;
    public Brush CardBrush => RepoColors.For(EffectiveRepoPath).card;
}

