using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

var builder = WebApplication.CreateBuilder(args);

var databasePath = builder.Configuration["RepoNotes:DatabasePath"]
    ?? Environment.GetEnvironmentVariable("REPONOTES_DATABASE")
    ?? "/var/lib/xreponotes/notes.db";
var apiKey = builder.Configuration["RepoNotes:ApiKey"]
    ?? Environment.GetEnvironmentVariable("REPONOTES_API_KEY");

if (string.IsNullOrWhiteSpace(apiKey))
    throw new InvalidOperationException("Set REPONOTES_API_KEY before starting the xRepoNotes server.");

Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(databasePath))!);
var connectionString = new SqliteConnectionStringBuilder
{
    DataSource = databasePath,
    Mode = SqliteOpenMode.ReadWriteCreate,
    Pooling = true,
    DefaultTimeout = 10
}.ToString();

await InitializeDatabase(connectionString);
await PurgeExpiredRecycleBinAsync(connectionString, CancellationToken.None);

var app = builder.Build();

var cleanupTask = Task.Run(async () =>
{
    using var timer = new PeriodicTimer(TimeSpan.FromHours(6));
    try
    {
        while (await timer.WaitForNextTickAsync(app.Lifetime.ApplicationStopping))
        {
            try
            {
                await PurgeExpiredRecycleBinAsync(connectionString, app.Lifetime.ApplicationStopping);
            }
            catch (OperationCanceledException) when (app.Lifetime.ApplicationStopping.IsCancellationRequested)
            {
                break;
            }
            catch
            {
                // Ignore transient errors during periodic cleanup so the server stays up.
            }
        }
    }
    catch (OperationCanceledException)
    {
        // Shutdown requested.
    }
});
app.Lifetime.ApplicationStopped.Register(() => _ = cleanupTask);
var verifyHttp = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
var verifyEndpoint = builder.Configuration["RepoNotes:VerifyUrl"]
    ?? Environment.GetEnvironmentVariable("REPONOTES_VERIFY_URL");

// /healthz deliberately reveals no database path, key state, or application data.
app.MapGet("/healthz", () => Results.Ok(new { status = "ok" }));

app.Use(async (context, next) =>
{
    if (context.Request.Path == "/healthz")
    {
        await next();
        return;
    }

    var isVaultPath = context.Request.Path.StartsWithSegments("/vault", StringComparison.OrdinalIgnoreCase);
    if (isVaultPath &&
        context.Request.Headers.TryGetValue("Remote-User", out var remoteUser) &&
        !string.IsNullOrWhiteSpace(remoteUser.ToString()))
    {
        context.Response.Headers["Cache-Control"] = "no-store";
        context.Response.Headers["X-Content-Type-Options"] = "nosniff";
        await next();
        return;
    }

    string? suppliedKey = null;
    if (context.Request.Headers.TryGetValue("X-RepoNotes-Key", out var headerKey))
        suppliedKey = headerKey.ToString().Trim();
    else if (context.Request.Headers.TryGetValue("X-API-Key", out var xApiKey))
        suppliedKey = xApiKey.ToString().Trim();
    else if (context.Request.Headers.TryGetValue("Authorization", out var authHeader) &&
             authHeader.ToString().StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        suppliedKey = authHeader.ToString()[7..].Trim();

    if (string.IsNullOrEmpty(suppliedKey))
    {
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        return;
    }

    var expectedBytes = Encoding.UTF8.GetBytes(apiKey);
    var suppliedBytes = Encoding.UTF8.GetBytes(suppliedKey);
    var authorized = expectedBytes.Length == suppliedBytes.Length &&
                     CryptographicOperations.FixedTimeEquals(expectedBytes, suppliedBytes);

    if (!authorized && !string.IsNullOrWhiteSpace(verifyEndpoint) && suppliedKey.StartsWith("xsk_", StringComparison.Ordinal))
    {
        try
        {
            var verifyJson = JsonSerializer.Serialize(new { key = suppliedKey, scope = "notes" });
            using var verifyContent = new StringContent(verifyJson, Encoding.UTF8, "application/json");
            using var resp = await verifyHttp.PostAsync(
                verifyEndpoint,
                verifyContent,
                context.RequestAborted);
            if (resp.IsSuccessStatusCode)
            {
                using var doc = await JsonDocument.ParseAsync(
                    await resp.Content.ReadAsStreamAsync(context.RequestAborted),
                    cancellationToken: context.RequestAborted);
                if (doc.RootElement.TryGetProperty("valid", out var validProp) && validProp.GetBoolean())
                    authorized = true;
            }
        }
        catch
        {
            // Fall through to 401 if key verification service is unreachable.
        }
    }

    if (!authorized)
    {
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        return;
    }

    context.Response.Headers["Cache-Control"] = "no-store";
    context.Response.Headers["X-Content-Type-Options"] = "nosniff";
    await next();
});

app.MapGet("/vault", (IWebHostEnvironment env) =>
{
    var filePath = Path.Combine(env.ContentRootPath, "wwwroot", "vault", "index.html");
    if (!File.Exists(filePath))
        filePath = Path.Combine(AppContext.BaseDirectory, "wwwroot", "vault", "index.html");
    if (!File.Exists(filePath))
        return Results.NotFound("Vault UI not found.");
    return Results.File(filePath, "text/html; charset=utf-8");
});

const string LockedVaultRepoPath = "Vault - Server Vault";

app.MapGet("/vault/api/notes", async (CancellationToken ct) =>
{
    var notes = new List<NoteDto>();
    await using var db = new SqliteConnection(connectionString);
    await db.OpenAsync(ct);
    await using var cmd = db.CreateCommand();
    cmd.CommandText = """
        SELECT id, repo_path, title, body, created_utc, updated_utc
        FROM notes
        WHERE repo_path = $repo
        ORDER BY updated_utc DESC, id DESC
        """;
    cmd.Parameters.AddWithValue("$repo", LockedVaultRepoPath);
    await using var reader = await cmd.ExecuteReaderAsync(ct);
    while (await reader.ReadAsync(ct))
    {
        notes.Add(new NoteDto(
            reader.GetInt64(0),
            reader.IsDBNull(1) ? LockedVaultRepoPath : reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            DateTimeOffset.Parse(reader.GetString(4)),
            DateTimeOffset.Parse(reader.GetString(5))));
    }
    return Results.Ok(notes);
});

app.MapPost("/vault/api/notes", async (SaveNoteRequest request, CancellationToken ct) =>
{
    var now = DateTimeOffset.UtcNow;
    var repoPath = LockedVaultRepoPath;
    var title = (request.Title ?? "").Trim();
    if (string.IsNullOrWhiteSpace(title)) title = "Untitled";
    var body = request.Body ?? "";

    await using var db = new SqliteConnection(connectionString);
    await db.OpenAsync(ct);
    await using var tx = (SqliteTransaction)await db.BeginTransactionAsync(ct);
    var rev = await NextRevisionAsync(db, tx, ct);
    await using var cmd = db.CreateCommand();
    cmd.Transaction = tx;
    cmd.CommandText = """
        INSERT INTO notes(repo_path, title, body, created_utc, updated_utc, revision)
        VALUES($repo, $title, $body, $created, $updated, $rev);
        SELECT last_insert_rowid();
        """;
    cmd.Parameters.AddWithValue("$repo", repoPath);
    cmd.Parameters.AddWithValue("$title", title);
    cmd.Parameters.AddWithValue("$body", body);
    cmd.Parameters.AddWithValue("$created", now.ToString("O"));
    cmd.Parameters.AddWithValue("$updated", now.ToString("O"));
    cmd.Parameters.AddWithValue("$rev", rev);
    var id = (long)(await cmd.ExecuteScalarAsync(ct))!;
    await tx.CommitAsync(ct);
    return Results.Created($"/vault/api/notes/{id}", new NoteDto(id, repoPath, title, body, now, now));
});

app.MapPut("/vault/api/notes/{id:long}", async (long id, SaveNoteRequest request, CancellationToken ct) =>
{
    var updated = DateTimeOffset.UtcNow;
    var repoPath = LockedVaultRepoPath;
    var title = (request.Title ?? "").Trim();
    if (string.IsNullOrWhiteSpace(title)) title = "Untitled";
    var body = request.Body ?? "";

    await using var db = new SqliteConnection(connectionString);
    await db.OpenAsync(ct);
    await using var tx = (SqliteTransaction)await db.BeginTransactionAsync(ct);
    var rev = await NextRevisionAsync(db, tx, ct);
    await using var cmd = db.CreateCommand();
    cmd.Transaction = tx;
    cmd.CommandText = """
        UPDATE notes
        SET repo_path=$repo, title=$title, body=$body, updated_utc=$updated, revision=$rev
        WHERE id=$id AND repo_path=$repo;
        """;
    cmd.Parameters.AddWithValue("$repo", repoPath);
    cmd.Parameters.AddWithValue("$title", title);
    cmd.Parameters.AddWithValue("$body", body);
    cmd.Parameters.AddWithValue("$updated", updated.ToString("O"));
    cmd.Parameters.AddWithValue("$rev", rev);
    cmd.Parameters.AddWithValue("$id", id);
    var changed = await cmd.ExecuteNonQueryAsync(ct);
    if (changed == 0)
    {
        await tx.RollbackAsync(ct);
        return Results.NotFound();
    }

    await using var createdCmd = db.CreateCommand();
    createdCmd.Transaction = tx;
    createdCmd.CommandText = "SELECT created_utc FROM notes WHERE id=$id";
    createdCmd.Parameters.AddWithValue("$id", id);
    var createdUtc = DateTimeOffset.Parse((string)(await createdCmd.ExecuteScalarAsync(ct))!);
    await tx.CommitAsync(ct);
    return Results.Ok(new NoteDto(id, repoPath, title, body, createdUtc, updated));
});

app.MapDelete("/vault/api/notes/{id:long}", async (long id, CancellationToken ct) =>
{
    await using var db = new SqliteConnection(connectionString);
    await db.OpenAsync(ct);
    await using var tx = (SqliteTransaction)await db.BeginTransactionAsync(ct);

    string? repoPath = null;
    string title = "";
    string body = "";
    string createdUtc = "";
    string updatedUtc = "";
    bool found = false;

    await using (var selectCmd = db.CreateCommand())
    {
        selectCmd.Transaction = tx;
        selectCmd.CommandText = """
            SELECT repo_path, title, body, created_utc, updated_utc
            FROM notes
            WHERE id=$id AND repo_path=$repo;
            """;
        selectCmd.Parameters.AddWithValue("$id", id);
        selectCmd.Parameters.AddWithValue("$repo", LockedVaultRepoPath);
        await using var reader = await selectCmd.ExecuteReaderAsync(ct);
        if (await reader.ReadAsync(ct))
        {
            found = true;
            repoPath = reader.IsDBNull(0) ? null : reader.GetString(0);
            title = reader.GetString(1);
            body = reader.GetString(2);
            createdUtc = reader.GetString(3);
            updatedUtc = reader.GetString(4);
        }
    }

    if (!found)
    {
        await tx.RollbackAsync(ct);
        return Results.NotFound();
    }

    var deletedUtc = DateTimeOffset.UtcNow.ToString("O");
    var rev = await NextRevisionAsync(db, tx, ct);

    await using (var binCmd = db.CreateCommand())
    {
        binCmd.Transaction = tx;
        binCmd.CommandText = """
            INSERT INTO recycle_bin(original_note_id, repo_path, title, body, created_utc, updated_utc, deleted_utc)
            VALUES($origId, $repo, $title, $body, $created, $updated, $deleted);
            """;
        binCmd.Parameters.AddWithValue("$origId", id);
        binCmd.Parameters.AddWithValue("$repo", (object?)repoPath ?? DBNull.Value);
        binCmd.Parameters.AddWithValue("$title", title);
        binCmd.Parameters.AddWithValue("$body", body);
        binCmd.Parameters.AddWithValue("$created", createdUtc);
        binCmd.Parameters.AddWithValue("$updated", updatedUtc);
        binCmd.Parameters.AddWithValue("$deleted", deletedUtc);
        await binCmd.ExecuteNonQueryAsync(ct);
    }

    await using (var delCmd = db.CreateCommand())
    {
        delCmd.Transaction = tx;
        delCmd.CommandText = "DELETE FROM notes WHERE id=$id;";
        delCmd.Parameters.AddWithValue("$id", id);
        await delCmd.ExecuteNonQueryAsync(ct);
    }

    await using (var tombCmd = db.CreateCommand())
    {
        tombCmd.Transaction = tx;
        tombCmd.CommandText = """
            INSERT OR REPLACE INTO deleted_notes(id, deleted_utc, revision)
            VALUES($id, $deleted, $rev);
            """;
        tombCmd.Parameters.AddWithValue("$id", id);
        tombCmd.Parameters.AddWithValue("$deleted", deletedUtc);
        tombCmd.Parameters.AddWithValue("$rev", rev);
        await tombCmd.ExecuteNonQueryAsync(ct);
    }

    await tx.CommitAsync(ct);
    return Results.NoContent();
});

app.MapGet("/api/notes/deletions", async (string? since, CancellationToken ct) =>
{
    var list = new List<DeletedNoteDto>();
    DateTimeOffset sinceDto = default;
    var hasSince = !string.IsNullOrWhiteSpace(since) && DateTimeOffset.TryParse(since, out sinceDto);
    var sinceTicks = hasSince ? sinceDto.ToUniversalTime().UtcTicks : 0L;

    await using var db = new SqliteConnection(connectionString);
    await db.OpenAsync(ct);
    await using var cmd = db.CreateCommand();
    cmd.CommandText = "SELECT id, deleted_utc FROM deleted_notes";
    await using var reader = await cmd.ExecuteReaderAsync(ct);
    while (await reader.ReadAsync(ct))
    {
        var deletedUtc = DateTimeOffset.Parse(reader.GetString(1));
        if (!hasSince || deletedUtc.ToUniversalTime().UtcTicks > sinceTicks)
            list.Add(new DeletedNoteDto(reader.GetInt64(0), deletedUtc));
    }
    return Results.Ok(list);
});

app.MapGet("/api/notes", async (string? since, CancellationToken ct) =>
{
    var notes = new List<NoteDto>();
    DateTimeOffset sinceDto = default;
    var hasSince = !string.IsNullOrWhiteSpace(since) && DateTimeOffset.TryParse(since, out sinceDto);
    var sinceTicks = hasSince ? sinceDto.ToUniversalTime().UtcTicks : 0L;

    await using var db = new SqliteConnection(connectionString);
    await db.OpenAsync(ct);
    await using var cmd = db.CreateCommand();
    cmd.CommandText = """
        SELECT id, repo_path, title, body, created_utc, updated_utc
        FROM notes
        ORDER BY updated_utc DESC, id DESC
        """;
    await using var reader = await cmd.ExecuteReaderAsync(ct);
    while (await reader.ReadAsync(ct))
    {
        var updatedUtc = DateTimeOffset.Parse(reader.GetString(5));
        if (hasSince && updatedUtc.ToUniversalTime().UtcTicks <= sinceTicks)
            continue;

        notes.Add(new NoteDto(
            reader.GetInt64(0),
            reader.IsDBNull(1) ? "" : reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            DateTimeOffset.Parse(reader.GetString(4)),
            updatedUtc));
    }
    return Results.Ok(notes);
});

app.MapGet("/api/sync", async (long? sinceRevision, CancellationToken ct) =>
{
    await using var db = new SqliteConnection(connectionString);
    await db.OpenAsync(ct);

    long currentRevision;
    await using (var revCmd = db.CreateCommand())
    {
        revCmd.CommandText = "SELECT CAST(value AS INTEGER) FROM sync_meta WHERE key='revision'";
        var raw = await revCmd.ExecuteScalarAsync(ct);
        currentRevision = raw is null or DBNull ? 1L : Convert.ToInt64(raw);
    }

    if (sinceRevision.HasValue && sinceRevision.Value >= currentRevision)
        return Results.Ok(new SyncDeltaDto(currentRevision, [], []));

    var hasSinceRev = sinceRevision.HasValue && sinceRevision.Value > 0;
    var notes = new List<NoteDto>();
    await using (var cmd = db.CreateCommand())
    {
        if (hasSinceRev)
        {
            cmd.CommandText = """
                SELECT id, repo_path, title, body, created_utc, updated_utc
                FROM notes
                WHERE revision > $sinceRev
                ORDER BY updated_utc DESC, id DESC
                """;
            cmd.Parameters.AddWithValue("$sinceRev", sinceRevision!.Value);
        }
        else
        {
            cmd.CommandText = """
                SELECT id, repo_path, title, body, created_utc, updated_utc
                FROM notes
                ORDER BY updated_utc DESC, id DESC
                """;
        }
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            notes.Add(new NoteDto(
                reader.GetInt64(0),
                reader.IsDBNull(1) ? "" : reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3),
                DateTimeOffset.Parse(reader.GetString(4)),
                DateTimeOffset.Parse(reader.GetString(5))));
        }
    }

    var deletedIds = new List<long>();
    await using (var delCmd = db.CreateCommand())
    {
        if (hasSinceRev)
        {
            delCmd.CommandText = "SELECT id FROM deleted_notes WHERE revision > $sinceRev";
            delCmd.Parameters.AddWithValue("$sinceRev", sinceRevision!.Value);
        }
        else
        {
            delCmd.CommandText = "SELECT id FROM deleted_notes";
        }
        await using var reader = await delCmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            deletedIds.Add(reader.GetInt64(0));
    }

    return Results.Ok(new SyncDeltaDto(currentRevision, notes, deletedIds));
});


app.MapPost("/api/notes/import", async (ImportNotesRequest request, CancellationToken ct) =>
{
    if (request.Notes is null || request.Notes.Count == 0)
        return Results.BadRequest(new { error = "The selected database contains no notes to import." });
    if (request.Notes.Count > 50000)
        return Results.BadRequest(new { error = "The selected database contains too many notes for one import." });
    if (request.Notes.Any(n => n.Id is null or <= 0) ||
        request.Notes.Select(n => n.Id).Distinct().Count() != request.Notes.Count)
        return Results.BadRequest(new { error = "The backup contains invalid or duplicate note IDs." });

    await using var db = new SqliteConnection(connectionString);
    await db.OpenAsync(ct);
    await using var tx = (SqliteTransaction)await db.BeginTransactionAsync(ct);
    var rev = await NextRevisionAsync(db, tx, ct);
    foreach (var note in request.Notes)
    {
        var created = note.CreatedUtc?.ToUniversalTime() ?? DateTimeOffset.UtcNow;
        var updated = note.UpdatedUtc?.ToUniversalTime() ?? created;
        await using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO notes(id, repo_path, title, body, created_utc, updated_utc, revision)
            VALUES($id, $repo, $title, $body, $created, $updated, $rev)
            ON CONFLICT(id) DO UPDATE SET
                repo_path=excluded.repo_path,
                title=excluded.title,
                body=excluded.body,
                created_utc=excluded.created_utc,
                updated_utc=excluded.updated_utc,
                revision=excluded.revision;
            """;
        cmd.Parameters.AddWithValue("$id", note.Id!.Value);
        cmd.Parameters.AddWithValue("$repo", string.IsNullOrWhiteSpace(note.RepoPath) ? DBNull.Value : note.RepoPath);
        cmd.Parameters.AddWithValue("$title", note.Title ?? "");
        cmd.Parameters.AddWithValue("$body", note.Body ?? "");
        cmd.Parameters.AddWithValue("$created", created.ToString("O"));
        cmd.Parameters.AddWithValue("$updated", updated.ToString("O"));
        cmd.Parameters.AddWithValue("$rev", rev);
        await cmd.ExecuteNonQueryAsync(ct);
    }
    await tx.CommitAsync(ct);
    return Results.Ok(new { imported = request.Notes.Count });
});

app.MapGet("/api/notes/{id:long}", async (long id, CancellationToken ct) =>
{
    await using var db = new SqliteConnection(connectionString);
    await db.OpenAsync(ct);
    await using var cmd = db.CreateCommand();
    cmd.CommandText = "SELECT id, repo_path, title, body, created_utc, updated_utc FROM notes WHERE id=$id";
    cmd.Parameters.AddWithValue("$id", id);
    await using var reader = await cmd.ExecuteReaderAsync(ct);
    if (!await reader.ReadAsync(ct)) return (IResult)Results.NotFound();
    return (IResult)Results.Ok(new NoteDto(
        reader.GetInt64(0),
        reader.IsDBNull(1) ? "" : reader.GetString(1),
        reader.GetString(2),
        reader.GetString(3),
        DateTimeOffset.Parse(reader.GetString(4)),
        DateTimeOffset.Parse(reader.GetString(5))));
});

app.MapPost("/api/notes", async (SaveNoteRequest request, CancellationToken ct) =>
{
    var trimmedTitle = (request.Title ?? "").Trim();
    if ((string.Equals(trimmedTitle, "New page", StringComparison.OrdinalIgnoreCase) ||
         string.Equals(trimmedTitle, "New note", StringComparison.OrdinalIgnoreCase)) &&
        string.IsNullOrWhiteSpace(request.Body))
    {
        return (IResult)Results.BadRequest(new { error = "Empty placeholder notes cannot be saved." });
    }

    var now = DateTimeOffset.UtcNow;
    var created = request.CreatedUtc?.ToUniversalTime() ?? now;
    var updated = request.UpdatedUtc?.ToUniversalTime() ?? now;
    await using var db = new SqliteConnection(connectionString);
    await db.OpenAsync(ct);
    await using var tx = (SqliteTransaction)await db.BeginTransactionAsync(ct);
    var rev = await NextRevisionAsync(db, tx, ct);
    await using var cmd = db.CreateCommand();
    cmd.Transaction = tx;
    cmd.CommandText = """
        INSERT INTO notes(id, repo_path, title, body, created_utc, updated_utc, revision)
        VALUES($id, $repo, $title, $body, $created, $updated, $rev);
        SELECT last_insert_rowid();
        """;
    cmd.Parameters.AddWithValue("$id", request.Id is > 0 ? (object)request.Id.Value : DBNull.Value);
    cmd.Parameters.AddWithValue("$repo", string.IsNullOrWhiteSpace(request.RepoPath) ? DBNull.Value : request.RepoPath);
    cmd.Parameters.AddWithValue("$title", request.Title ?? "");
    cmd.Parameters.AddWithValue("$body", request.Body ?? "");
    cmd.Parameters.AddWithValue("$created", created.ToString("O"));
    cmd.Parameters.AddWithValue("$updated", updated.ToString("O"));
    cmd.Parameters.AddWithValue("$rev", rev);
    var id = (long)(await cmd.ExecuteScalarAsync(ct))!;
    await tx.CommitAsync(ct);
    return Results.Created($"/api/notes/{id}", new NoteDto(
        id, request.RepoPath ?? "", request.Title ?? "", request.Body ?? "", created, updated));
});

app.MapPut("/api/notes/{id:long}", async (long id, SaveNoteRequest request, CancellationToken ct) =>
{
    if (request.ExpectedUpdatedUtc is null)
        return (IResult)Results.BadRequest(new { error = "expectedUpdatedUtc is required to prevent overwriting a newer edit." });

    var updated = DateTimeOffset.UtcNow;
    await using var db = new SqliteConnection(connectionString);
    await db.OpenAsync(ct);
    await using var tx = (SqliteTransaction)await db.BeginTransactionAsync(ct);
    var rev = await NextRevisionAsync(db, tx, ct);
    await using var cmd = db.CreateCommand();
    cmd.Transaction = tx;
    cmd.CommandText = """
        UPDATE notes
        SET repo_path=$repo, title=$title, body=$body, updated_utc=$updated, revision=$rev
        WHERE id=$id AND julianday(updated_utc)=julianday($expected);
        """;
    cmd.Parameters.AddWithValue("$repo", string.IsNullOrWhiteSpace(request.RepoPath) ? DBNull.Value : request.RepoPath);
    cmd.Parameters.AddWithValue("$title", request.Title ?? "");
    cmd.Parameters.AddWithValue("$body", request.Body ?? "");
    cmd.Parameters.AddWithValue("$updated", updated.ToString("O"));
    cmd.Parameters.AddWithValue("$rev", rev);
    cmd.Parameters.AddWithValue("$id", id);
    cmd.Parameters.AddWithValue("$expected", request.ExpectedUpdatedUtc.Value.ToUniversalTime().ToString("O"));
    var changed = await cmd.ExecuteNonQueryAsync(ct);
    if (changed == 0)
    {
        await tx.RollbackAsync(ct);
        await using var exists = db.CreateCommand();
        exists.CommandText = "SELECT 1 FROM notes WHERE id=$id";
        exists.Parameters.AddWithValue("$id", id);
        return await exists.ExecuteScalarAsync(ct) is null
            ? (IResult)Results.NotFound()
            : (IResult)Results.Conflict(new { error = "This note was changed by another client. Reload it before saving." });
    }

    await using var createdCmd = db.CreateCommand();
    createdCmd.Transaction = tx;
    createdCmd.CommandText = "SELECT created_utc FROM notes WHERE id=$id";
    createdCmd.Parameters.AddWithValue("$id", id);
    var createdUtc = DateTimeOffset.Parse((string)(await createdCmd.ExecuteScalarAsync(ct))!);
    await tx.CommitAsync(ct);
    return (IResult)Results.Ok(new NoteDto(
        id, request.RepoPath ?? "", request.Title ?? "", request.Body ?? "", createdUtc, updated));
});

app.MapDelete("/api/notes/{id:long}", async (long id, DateTimeOffset expectedUpdatedUtc, CancellationToken ct) =>
{
    await using var db = new SqliteConnection(connectionString);
    await db.OpenAsync(ct);
    await using var tx = (SqliteTransaction)await db.BeginTransactionAsync(ct);

    string? repoPath = null;
    string title = "";
    string body = "";
    string createdUtc = "";
    string updatedUtc = "";
    bool found = false;

    await using (var selectCmd = db.CreateCommand())
    {
        selectCmd.Transaction = tx;
        selectCmd.CommandText = """
            SELECT repo_path, title, body, created_utc, updated_utc
            FROM notes
            WHERE id=$id AND julianday(updated_utc)=julianday($expected);
            """;
        selectCmd.Parameters.AddWithValue("$id", id);
        selectCmd.Parameters.AddWithValue("$expected", expectedUpdatedUtc.ToUniversalTime().ToString("O"));
        await using var reader = await selectCmd.ExecuteReaderAsync(ct);
        if (await reader.ReadAsync(ct))
        {
            found = true;
            repoPath = reader.IsDBNull(0) ? null : reader.GetString(0);
            title = reader.GetString(1);
            body = reader.GetString(2);
            createdUtc = reader.GetString(3);
            updatedUtc = reader.GetString(4);
        }
    }

    if (found)
    {
        var now = DateTimeOffset.UtcNow.ToString("O");
        var rev = await NextRevisionAsync(db, tx, ct);

        await using (var recycleCmd = db.CreateCommand())
        {
            recycleCmd.Transaction = tx;
            recycleCmd.CommandText = """
                INSERT INTO recycle_bin(id, repo_path, title, body, created_utc, updated_utc, deleted_utc)
                VALUES($id, $repo, $title, $body, $created, $updated, $deleted)
                ON CONFLICT(id) DO UPDATE SET
                    repo_path=excluded.repo_path,
                    title=excluded.title,
                    body=excluded.body,
                    created_utc=excluded.created_utc,
                    updated_utc=excluded.updated_utc,
                    deleted_utc=excluded.deleted_utc;
                """;
            recycleCmd.Parameters.AddWithValue("$id", id);
            recycleCmd.Parameters.AddWithValue("$repo", string.IsNullOrWhiteSpace(repoPath) ? DBNull.Value : repoPath);
            recycleCmd.Parameters.AddWithValue("$title", title);
            recycleCmd.Parameters.AddWithValue("$body", body);
            recycleCmd.Parameters.AddWithValue("$created", createdUtc);
            recycleCmd.Parameters.AddWithValue("$updated", updatedUtc);
            recycleCmd.Parameters.AddWithValue("$deleted", now);
            await recycleCmd.ExecuteNonQueryAsync(ct);
        }

        await using (var cmd = db.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = "DELETE FROM notes WHERE id=$id";
            cmd.Parameters.AddWithValue("$id", id);
            await cmd.ExecuteNonQueryAsync(ct);
        }

        await using (var delLogCmd = db.CreateCommand())
        {
            delLogCmd.Transaction = tx;
            delLogCmd.CommandText = """
                INSERT INTO deleted_notes(id, deleted_utc, revision)
                VALUES($id, $del, $rev)
                ON CONFLICT(id) DO UPDATE SET deleted_utc=excluded.deleted_utc, revision=excluded.revision;
                """;
            delLogCmd.Parameters.AddWithValue("$id", id);
            delLogCmd.Parameters.AddWithValue("$del", now);
            delLogCmd.Parameters.AddWithValue("$rev", rev);
            await delLogCmd.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
        return (IResult)Results.NoContent();
    }

    await tx.RollbackAsync(ct);
    await using var exists = db.CreateCommand();
    exists.CommandText = "SELECT 1 FROM notes WHERE id=$id";
    exists.Parameters.AddWithValue("$id", id);
    return await exists.ExecuteScalarAsync(ct) is null
        ? (IResult)Results.NotFound()
        : (IResult)Results.Conflict(new { error = "This note changed after it was loaded. Reload before deleting." });
});

app.MapGet("/api/settings", async (CancellationToken ct) =>
{
    await using var db = new SqliteConnection(connectionString);
    await db.OpenAsync(ct);
    var retentionDays = await GetRecycleBinRetentionDaysAsync(db, ct);
    return Results.Ok(new ServerSettingsDto(retentionDays));
});

app.MapPut("/api/settings", async (ServerSettingsDto request, CancellationToken ct) =>
{
    if (request.RecycleBinRetentionDays < 0 || request.RecycleBinRetentionDays > 36500)
        return Results.BadRequest(new { error = "Recycle bin retention days must be between 0 (indefinite) and 36500." });

    await using var db = new SqliteConnection(connectionString);
    await db.OpenAsync(ct);
    await using (var cmd = db.CreateCommand())
    {
        cmd.CommandText = """
            INSERT INTO app_settings(key, value, updated_utc)
            VALUES('recycle_bin_retention_days', $val, $now)
            ON CONFLICT(key) DO UPDATE SET value=excluded.value, updated_utc=excluded.updated_utc;
            """;
        cmd.Parameters.AddWithValue("$val", request.RecycleBinRetentionDays.ToString(System.Globalization.CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O"));
        await cmd.ExecuteNonQueryAsync(ct);
    }

    if (request.RecycleBinRetentionDays > 0)
        await PurgeExpiredRecycleBinAsync(connectionString, ct);

    return Results.Ok(new ServerSettingsDto(request.RecycleBinRetentionDays));
});

app.MapGet("/api/recycle-bin", async (int? windowDays, string? beforeUtc, long? beforeId, int? limit, CancellationToken ct) =>
{
    await PurgeExpiredRecycleBinAsync(connectionString, ct);

    var effWindowDays = Math.Clamp(windowDays ?? 30, 1, 3650);
    var effLimit = Math.Clamp(limit ?? 100, 1, 500);

    await using var db = new SqliteConnection(connectionString);
    await db.OpenAsync(ct);

    var retentionDays = await GetRecycleBinRetentionDaysAsync(db, ct);

    int totalCount;
    await using (var countCmd = db.CreateCommand())
    {
        countCmd.CommandText = "SELECT COUNT(*) FROM recycle_bin;";
        totalCount = Convert.ToInt32(await countCmd.ExecuteScalarAsync(ct));
    }

    DateTimeOffset parsedBefore = default;
    bool hasBefore = !string.IsNullOrWhiteSpace(beforeUtc) && DateTimeOffset.TryParse(beforeUtc, out parsedBefore);
    if (hasBefore) parsedBefore = parsedBefore.ToUniversalTime();

    DateTimeOffset lowerBound = (hasBefore ? parsedBefore : DateTimeOffset.UtcNow).AddDays(-effWindowDays);

    static async Task<List<RecycleBinNoteDto>> QueryWindowAsync(
        SqliteConnection conn,
        bool useCursor,
        DateTimeOffset cursorUtc,
        long? cursorId,
        DateTimeOffset windowStart,
        int maxRowsPlusOne,
        CancellationToken token)
    {
        var list = new List<RecycleBinNoteDto>();
        await using var cmd = conn.CreateCommand();
        var cursorSql = "";
        if (useCursor)
        {
            cursorSql = cursorId.HasValue
                ? " AND (julianday(deleted_utc) < julianday($beforeUtc) OR (julianday(deleted_utc) = julianday($beforeUtc) AND id < $beforeId))"
                : " AND julianday(deleted_utc) < julianday($beforeUtc)";
            cmd.Parameters.AddWithValue("$beforeUtc", cursorUtc.ToString("O"));
            if (cursorId.HasValue) cmd.Parameters.AddWithValue("$beforeId", cursorId.Value);
        }

        cmd.CommandText = $"""
            SELECT id, repo_path, title, body, created_utc, updated_utc, deleted_utc
            FROM recycle_bin
            WHERE julianday(deleted_utc) >= julianday($lowerBound){cursorSql}
            ORDER BY julianday(deleted_utc) DESC, id DESC
            LIMIT $limitPlusOne;
            """;
        cmd.Parameters.AddWithValue("$lowerBound", windowStart.ToString("O"));
        cmd.Parameters.AddWithValue("$limitPlusOne", maxRowsPlusOne);

        await using var reader = await cmd.ExecuteReaderAsync(token);
        while (await reader.ReadAsync(token))
        {
            list.Add(new RecycleBinNoteDto(
                reader.GetInt64(0),
                reader.IsDBNull(1) ? "" : reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3),
                DateTimeOffset.Parse(reader.GetString(4)),
                DateTimeOffset.Parse(reader.GetString(5)),
                DateTimeOffset.Parse(reader.GetString(6))));
        }
        return list;
    }

    var rows = await QueryWindowAsync(db, hasBefore, parsedBefore, beforeId, lowerBound, effLimit + 1, ct);

    if (hasBefore && rows.Count == 0)
    {
        await using var nextOlderCmd = db.CreateCommand();
        var cursorSql = beforeId.HasValue
            ? "(julianday(deleted_utc) < julianday($beforeUtc) OR (julianday(deleted_utc) = julianday($beforeUtc) AND id < $beforeId))"
            : "julianday(deleted_utc) < julianday($beforeUtc)";
        nextOlderCmd.CommandText = $"""
            SELECT deleted_utc
            FROM recycle_bin
            WHERE {cursorSql}
            ORDER BY julianday(deleted_utc) DESC, id DESC
            LIMIT 1;
            """;
        nextOlderCmd.Parameters.AddWithValue("$beforeUtc", parsedBefore.ToString("O"));
        if (beforeId.HasValue) nextOlderCmd.Parameters.AddWithValue("$beforeId", beforeId.Value);

        var newestRemaining = await nextOlderCmd.ExecuteScalarAsync(ct) as string;
        if (!string.IsNullOrWhiteSpace(newestRemaining) && DateTimeOffset.TryParse(newestRemaining, out var newestDto))
        {
            lowerBound = newestDto.ToUniversalTime().AddDays(-effWindowDays);
            rows = await QueryWindowAsync(db, true, parsedBefore, beforeId, lowerBound, effLimit + 1, ct);
        }
    }

    DateTimeOffset? nextBeforeUtc;
    long? nextBeforeId;
    int olderCount;

    if (rows.Count > effLimit)
    {
        rows = rows.Take(effLimit).ToList();
        var last = rows[^1];
        nextBeforeUtc = last.DeletedUtc.ToUniversalTime();
        nextBeforeId = last.Id;

        await using var olderCmd = db.CreateCommand();
        olderCmd.CommandText = """
            SELECT COUNT(*)
            FROM recycle_bin
            WHERE julianday(deleted_utc) < julianday($cursorUtc)
               OR (julianday(deleted_utc) = julianday($cursorUtc) AND id < $cursorId);
            """;
        olderCmd.Parameters.AddWithValue("$cursorUtc", nextBeforeUtc.Value.ToString("O"));
        olderCmd.Parameters.AddWithValue("$cursorId", nextBeforeId.Value);
        olderCount = Convert.ToInt32(await olderCmd.ExecuteScalarAsync(ct));
    }
    else
    {
        nextBeforeUtc = lowerBound;
        nextBeforeId = null;

        await using var olderCmd = db.CreateCommand();
        olderCmd.CommandText = "SELECT COUNT(*) FROM recycle_bin WHERE julianday(deleted_utc) < julianday($lowerBound);";
        olderCmd.Parameters.AddWithValue("$lowerBound", lowerBound.ToString("O"));
        olderCount = Convert.ToInt32(await olderCmd.ExecuteScalarAsync(ct));
    }

    var hasMore = olderCount > 0;
    return Results.Ok(new RecycleBinPageDto(
        rows,
        totalCount,
        retentionDays,
        hasMore,
        olderCount,
        hasMore ? nextBeforeUtc : null,
        hasMore ? nextBeforeId : null));
});

app.MapPost("/api/recycle-bin/{id:long}/restore", async (long id, CancellationToken ct) =>
{
    await using var db = new SqliteConnection(connectionString);
    await db.OpenAsync(ct);
    await using var tx = (SqliteTransaction)await db.BeginTransactionAsync(ct);

    string repoPath = "";
    string title = "";
    string body = "";
    DateTimeOffset createdUtc = default;
    bool found = false;

    await using (var selectCmd = db.CreateCommand())
    {
        selectCmd.Transaction = tx;
        selectCmd.CommandText = "SELECT repo_path, title, body, created_utc FROM recycle_bin WHERE id=$id;";
        selectCmd.Parameters.AddWithValue("$id", id);
        await using var reader = await selectCmd.ExecuteReaderAsync(ct);
        if (await reader.ReadAsync(ct))
        {
            found = true;
            repoPath = reader.IsDBNull(0) ? "" : reader.GetString(0);
            title = reader.GetString(1);
            body = reader.GetString(2);
            createdUtc = DateTimeOffset.Parse(reader.GetString(3));
        }
    }

    if (!found)
    {
        await tx.RollbackAsync(ct);
        return (IResult)Results.NotFound();
    }

    var rev = await NextRevisionAsync(db, tx, ct);
    var now = DateTimeOffset.UtcNow;

    bool idOccupied;
    await using (var checkCmd = db.CreateCommand())
    {
        checkCmd.Transaction = tx;
        checkCmd.CommandText = "SELECT 1 FROM notes WHERE id=$id;";
        checkCmd.Parameters.AddWithValue("$id", id);
        idOccupied = await checkCmd.ExecuteScalarAsync(ct) is not null;
    }

    long restoredId;
    await using (var insertCmd = db.CreateCommand())
    {
        insertCmd.Transaction = tx;
        insertCmd.CommandText = """
            INSERT INTO notes(id, repo_path, title, body, created_utc, updated_utc, revision)
            VALUES($id, $repo, $title, $body, $created, $updated, $rev);
            SELECT last_insert_rowid();
            """;
        insertCmd.Parameters.AddWithValue("$id", idOccupied ? DBNull.Value : id);
        insertCmd.Parameters.AddWithValue("$repo", string.IsNullOrWhiteSpace(repoPath) ? DBNull.Value : repoPath);
        insertCmd.Parameters.AddWithValue("$title", title);
        insertCmd.Parameters.AddWithValue("$body", body);
        insertCmd.Parameters.AddWithValue("$created", createdUtc.ToUniversalTime().ToString("O"));
        insertCmd.Parameters.AddWithValue("$updated", now.ToString("O"));
        insertCmd.Parameters.AddWithValue("$rev", rev);
        restoredId = (long)(await insertCmd.ExecuteScalarAsync(ct))!;
    }

    await using (var delLogCmd = db.CreateCommand())
    {
        delLogCmd.Transaction = tx;
        delLogCmd.CommandText = "DELETE FROM deleted_notes WHERE id=$id;";
        delLogCmd.Parameters.AddWithValue("$id", restoredId);
        await delLogCmd.ExecuteNonQueryAsync(ct);
    }

    await using (var delBinCmd = db.CreateCommand())
    {
        delBinCmd.Transaction = tx;
        delBinCmd.CommandText = "DELETE FROM recycle_bin WHERE id=$id;";
        delBinCmd.Parameters.AddWithValue("$id", id);
        await delBinCmd.ExecuteNonQueryAsync(ct);
    }

    await tx.CommitAsync(ct);
    return (IResult)Results.Ok(new NoteDto(restoredId, repoPath, title, body, createdUtc, now));
});

app.MapDelete("/api/recycle-bin/{id:long}", async (long id, CancellationToken ct) =>
{
    await using var db = new SqliteConnection(connectionString);
    await db.OpenAsync(ct);
    await using var cmd = db.CreateCommand();
    cmd.CommandText = "DELETE FROM recycle_bin WHERE id=$id;";
    cmd.Parameters.AddWithValue("$id", id);
    var deleted = await cmd.ExecuteNonQueryAsync(ct);
    return deleted > 0 ? (IResult)Results.NoContent() : (IResult)Results.NotFound();
});

app.MapDelete("/api/recycle-bin", async (CancellationToken ct) =>
{
    await using var db = new SqliteConnection(connectionString);
    await db.OpenAsync(ct);
    await using var cmd = db.CreateCommand();
    cmd.CommandText = "DELETE FROM recycle_bin;";
    var purged = await cmd.ExecuteNonQueryAsync(ct);
    return Results.Ok(new { purged });
});

app.MapGet("/api/repositories", async (CancellationToken ct) =>
{
    var repositories = new List<RepositoryDto>();
    await using var db = new SqliteConnection(connectionString);
    await db.OpenAsync(ct);
    await using var cmd = db.CreateCommand();
    cmd.CommandText = "SELECT path, name FROM repositories ORDER BY name COLLATE NOCASE, path COLLATE NOCASE;";
    await using var reader = await cmd.ExecuteReaderAsync(ct);
    while (await reader.ReadAsync(ct))
        repositories.Add(new RepositoryDto(reader.GetString(0), reader.GetString(1)));
    return Results.Ok(repositories);
});

app.MapPut("/api/repositories", async (RepositoryCatalogRequest request, CancellationToken ct) =>
{
    if (request.Repositories is null || request.Repositories.Count > 10000)
        return Results.BadRequest(new { error = "Invalid repository catalog." });

    var normalized = request.Repositories
        .Where(r => !string.IsNullOrWhiteSpace(r.Path))
        .Select(r => new RepositoryDto(r.Path.Trim(), string.IsNullOrWhiteSpace(r.Name)
            ? Path.GetFileName(r.Path.Trim().TrimEnd('/', '\\'))
            : r.Name.Trim()))
        .GroupBy(r => r.Path, StringComparer.OrdinalIgnoreCase)
        .Select(g => g.First())
        .ToList();

    await using var db = new SqliteConnection(connectionString);
    await db.OpenAsync(ct);
    await using var tx = await db.BeginTransactionAsync(ct);
    await using (var clear = db.CreateCommand())
    {
        clear.Transaction = (SqliteTransaction)tx;
        clear.CommandText = "DELETE FROM repositories;";
        await clear.ExecuteNonQueryAsync(ct);
    }
    foreach (var repo in normalized)
    {
        await using var cmd = db.CreateCommand();
        cmd.Transaction = (SqliteTransaction)tx;
        cmd.CommandText = "INSERT INTO repositories(path, name, updated_utc) VALUES($path, $name, $updated);";
        cmd.Parameters.AddWithValue("$path", repo.Path);
        cmd.Parameters.AddWithValue("$name", repo.Name);
        cmd.Parameters.AddWithValue("$updated", DateTimeOffset.UtcNow.ToString("O"));
        await cmd.ExecuteNonQueryAsync(ct);
    }
    await tx.CommitAsync(ct);
    return Results.Ok(new { count = normalized.Count });
});

app.MapPost("/api/images", async (UploadImageRequest request, CancellationToken ct) =>
{
    if (string.IsNullOrWhiteSpace(request.DataBase64))
        return Results.BadRequest(new { error = "Image data is required." });

    byte[] data;
    try
    {
        data = Convert.FromBase64String(request.DataBase64);
    }
    catch (FormatException)
    {
        return Results.BadRequest(new { error = "Invalid base64 image data." });
    }

    if (data.Length == 0 || data.Length > 15 * 1024 * 1024)
        return Results.BadRequest(new { error = "Image must be between 1 byte and 15 MB." });

    var mimeType = string.IsNullOrWhiteSpace(request.MimeType) ? "image/png" : request.MimeType.Trim();
    if (!mimeType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
        return Results.BadRequest(new { error = "Only image MIME types are allowed." });

    var id = string.IsNullOrWhiteSpace(request.Id) ? Guid.NewGuid().ToString("N") : request.Id.Trim();
    await using var db = new SqliteConnection(connectionString);
    await db.OpenAsync(ct);
    await using var cmd = db.CreateCommand();
    cmd.CommandText = """
        INSERT INTO images(id, mime_type, data, created_utc)
        VALUES($id, $mime, $data, $created)
        ON CONFLICT(id) DO NOTHING;
        """;
    cmd.Parameters.AddWithValue("$id", id);
    cmd.Parameters.AddWithValue("$mime", mimeType);
    cmd.Parameters.AddWithValue("$data", data);
    cmd.Parameters.AddWithValue("$created", DateTimeOffset.UtcNow.ToString("O"));
    await cmd.ExecuteNonQueryAsync(ct);
    return Results.Ok(new { id, mimeType });
});

app.MapGet("/api/images/{id}", async (string id, CancellationToken ct) =>
{
    await using var db = new SqliteConnection(connectionString);
    await db.OpenAsync(ct);
    await using var cmd = db.CreateCommand();
    cmd.CommandText = "SELECT mime_type, data FROM images WHERE id=$id";
    cmd.Parameters.AddWithValue("$id", id);
    await using var reader = await cmd.ExecuteReaderAsync(ct);
    if (!await reader.ReadAsync(ct)) return Results.NotFound();
    var mimeType = reader.GetString(0);
    var data = (byte[])reader[1];
    return Results.Bytes(data, mimeType);
});

app.MapDelete("/api/images/{id}", async (string id, CancellationToken ct) =>
{
    await using var db = new SqliteConnection(connectionString);
    await db.OpenAsync(ct);
    await using var cmd = db.CreateCommand();
    cmd.CommandText = "DELETE FROM images WHERE id=$id";
    cmd.Parameters.AddWithValue("$id", id);
    await cmd.ExecuteNonQueryAsync(ct);
    return Results.Ok(new { deleted = true, id });
});

app.Run();

static async Task<int> GetRecycleBinRetentionDaysAsync(SqliteConnection db, CancellationToken ct)
{
    await using var cmd = db.CreateCommand();
    cmd.CommandText = "SELECT value FROM app_settings WHERE key='recycle_bin_retention_days';";
    var raw = await cmd.ExecuteScalarAsync(ct) as string;
    return int.TryParse(raw, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var days)
        ? Math.Max(0, days)
        : 365;
}

static async Task<int> PurgeExpiredRecycleBinAsync(string connectionString, CancellationToken ct)
{
    await using var db = new SqliteConnection(connectionString);
    await db.OpenAsync(ct);
    var retentionDays = await GetRecycleBinRetentionDaysAsync(db, ct);
    if (retentionDays <= 0) return 0;

    var cutoff = DateTimeOffset.UtcNow.AddDays(-retentionDays).ToString("O");
    await using var cmd = db.CreateCommand();
    cmd.CommandText = "DELETE FROM recycle_bin WHERE julianday(deleted_utc) <= julianday($cutoff);";
    cmd.Parameters.AddWithValue("$cutoff", cutoff);
    return await cmd.ExecuteNonQueryAsync(ct);
}

static async Task<long> NextRevisionAsync(SqliteConnection db, SqliteTransaction tx, CancellationToken ct)
{
    await using var cmd = db.CreateCommand();
    cmd.Transaction = tx;
    cmd.CommandText = """
        INSERT INTO sync_meta(key, value) VALUES('revision', '1')
        ON CONFLICT(key) DO UPDATE SET value = CAST(CAST(value AS INTEGER) + 1 AS TEXT);
        SELECT CAST(value AS INTEGER) FROM sync_meta WHERE key = 'revision';
        """;
    return Convert.ToInt64(await cmd.ExecuteScalarAsync(ct));
}

static async Task EnsureColumnAsync(SqliteConnection db, string table, string column, string definition)
{
    await using var check = db.CreateCommand();
    check.CommandText = $"PRAGMA table_info({table});";
    await using var reader = await check.ExecuteReaderAsync();
    while (await reader.ReadAsync())
    {
        if (string.Equals(reader.GetString(1), column, StringComparison.OrdinalIgnoreCase))
            return;
    }

    await using var alter = db.CreateCommand();
    alter.CommandText = $"ALTER TABLE {table} ADD COLUMN {column} {definition};";
    await alter.ExecuteNonQueryAsync();
}

static async Task InitializeDatabase(string connectionString)
{
    await using var db = new SqliteConnection(connectionString);
    await db.OpenAsync();
    await using (var cmd = db.CreateCommand())
    {
        cmd.CommandText = """
            PRAGMA journal_mode=WAL;
            PRAGMA synchronous=NORMAL;
            PRAGMA foreign_keys=ON;
            CREATE TABLE IF NOT EXISTS notes(
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                repo_path TEXT NULL,
                title TEXT NOT NULL DEFAULT '',
                body TEXT NOT NULL DEFAULT '',
                created_utc TEXT NOT NULL,
                updated_utc TEXT NOT NULL,
                revision INTEGER NOT NULL DEFAULT 1
            );
            CREATE INDEX IF NOT EXISTS ix_notes_repo ON notes(repo_path);
            CREATE INDEX IF NOT EXISTS ix_notes_updated ON notes(updated_utc);
            CREATE TABLE IF NOT EXISTS deleted_notes(
                id INTEGER PRIMARY KEY,
                deleted_utc TEXT NOT NULL,
                revision INTEGER NOT NULL DEFAULT 1
            );
            CREATE TABLE IF NOT EXISTS sync_meta(
                key TEXT PRIMARY KEY,
                value TEXT NOT NULL
            );
            INSERT OR IGNORE INTO sync_meta(key, value) VALUES('revision', '1');
            CREATE TABLE IF NOT EXISTS repositories(
                path TEXT PRIMARY KEY,
                name TEXT NOT NULL,
                updated_utc TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS images(
                id TEXT PRIMARY KEY,
                mime_type TEXT NOT NULL,
                data BLOB NOT NULL,
                created_utc TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS recycle_bin(
                id          INTEGER PRIMARY KEY,
                repo_path   TEXT NULL,
                title       TEXT NOT NULL DEFAULT '',
                body        TEXT NOT NULL DEFAULT '',
                created_utc TEXT NOT NULL,
                updated_utc TEXT NOT NULL,
                deleted_utc TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS ix_recycle_bin_deleted ON recycle_bin(deleted_utc);
            CREATE TABLE IF NOT EXISTS app_settings(
                key         TEXT PRIMARY KEY,
                value       TEXT NOT NULL,
                updated_utc TEXT NOT NULL
            );
            """;
        await cmd.ExecuteNonQueryAsync();
    }

    await using (var seedCmd = db.CreateCommand())
    {
        seedCmd.CommandText = "INSERT OR IGNORE INTO app_settings(key, value, updated_utc) VALUES('recycle_bin_retention_days', '365', $now);";
        seedCmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O"));
        await seedCmd.ExecuteNonQueryAsync();
    }

    await EnsureColumnAsync(db, "notes", "revision", "INTEGER NOT NULL DEFAULT 1");
    await EnsureColumnAsync(db, "deleted_notes", "revision", "INTEGER NOT NULL DEFAULT 1");

    await using (var idxCmd = db.CreateCommand())
    {
        idxCmd.CommandText = """
            CREATE INDEX IF NOT EXISTS ix_notes_revision ON notes(revision);
            CREATE INDEX IF NOT EXISTS ix_deleted_notes_revision ON deleted_notes(revision);
            """;
        await idxCmd.ExecuteNonQueryAsync();
    }
}

record SyncDeltaDto(long Revision, List<NoteDto> Notes, List<long> DeletedIds);
record ImportNotesRequest(List<SaveNoteRequest> Notes);
record DeletedNoteDto(long Id, DateTimeOffset DeletedUtc);

record NoteDto(
    long Id,
    string RepoPath,
    string Title,
    string Body,
    DateTimeOffset CreatedUtc,
    DateTimeOffset UpdatedUtc);

record SaveNoteRequest(
    string? RepoPath,
    string? Title,
    string? Body,
    DateTimeOffset? CreatedUtc,
    DateTimeOffset? UpdatedUtc,
    DateTimeOffset? ExpectedUpdatedUtc,
    long? Id);

record RepositoryCatalogRequest(List<RepositoryDto> Repositories);
record RepositoryDto(string Path, string Name);
record UploadImageRequest(string? Id, string? MimeType, string? DataBase64);
record ServerSettingsDto(int RecycleBinRetentionDays);
record RecycleBinNoteDto(
    long Id,
    string RepoPath,
    string Title,
    string Body,
    DateTimeOffset CreatedUtc,
    DateTimeOffset UpdatedUtc,
    DateTimeOffset DeletedUtc);
record RecycleBinPageDto(
    List<RecycleBinNoteDto> Notes,
    int TotalCount,
    int RetentionDays,
    bool HasMore,
    int OlderCount,
    DateTimeOffset? NextBeforeUtc,
    long? NextBeforeId);
