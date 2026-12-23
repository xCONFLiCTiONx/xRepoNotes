using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace xRepoNotes.Services;

internal sealed class NotesApiClient : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly HttpClient SharedHttp = new(new SocketsHttpHandler
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        AutomaticDecompression = DecompressionMethods.All
    })
    {
        Timeout = TimeSpan.FromSeconds(20)
    };

    private readonly Uri _baseUri;
    private readonly string _apiKey;

    public NotesApiClient(string baseUrl, string apiKey)
    {
        _baseUri = new Uri(baseUrl.TrimEnd('/') + "/");
        _apiKey = apiKey;
    }

    private HttpRequestMessage CreateRequest(HttpMethod method, string relativeUrl, HttpContent? content = null)
    {
        var req = new HttpRequestMessage(method, new Uri(_baseUri, relativeUrl));
        req.Headers.Add("X-RepoNotes-Key", _apiKey);
        req.Headers.Accept.ParseAdd("application/json");
        if (content != null) req.Content = content;
        return req;
    }

    private async Task<T?> GetJsonAsync<T>(string relativeUrl, CancellationToken ct)
    {
        using var req = CreateRequest(HttpMethod.Get, relativeUrl);
        using var response = await SharedHttp.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        await EnsureSuccessAsync(response).ConfigureAwait(false);
        return await response.Content.ReadFromJsonAsync<T>(JsonOptions, ct).ConfigureAwait(false);
    }

    public List<ApiNote> GetNotes(DateTimeOffset? since = null) =>
        GetNotesAsync(since).GetAwaiter().GetResult();

    public async Task<List<ApiNote>> GetNotesAsync(DateTimeOffset? since = null, CancellationToken ct = default)
    {
        var url = since.HasValue
            ? $"api/notes?since={Uri.EscapeDataString(since.Value.ToUniversalTime().ToString("O"))}"
            : "api/notes";
        return await GetJsonAsync<List<ApiNote>>(url, ct).ConfigureAwait(false) ?? [];
    }

    public async Task<SyncDeltaResponse?> GetSyncDeltaAsync(long? sinceRevision, CancellationToken ct = default)
    {
        var url = sinceRevision.HasValue && sinceRevision.Value > 0
            ? $"api/sync?sinceRevision={sinceRevision.Value}"
            : "api/sync";
        using var req = CreateRequest(HttpMethod.Get, url);
        using var response = await SharedHttp.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        await EnsureSuccessAsync(response).ConfigureAwait(false);
        return await response.Content.ReadFromJsonAsync<SyncDeltaResponse>(JsonOptions, ct).ConfigureAwait(false);
    }

    public HashSet<long> GetDeletedNoteIds(DateTimeOffset? since = null) =>
        GetDeletedNoteIdsAsync(since).GetAwaiter().GetResult();

    public async Task<HashSet<long>> GetDeletedNoteIdsAsync(DateTimeOffset? since = null, CancellationToken ct = default)
    {
        var url = since.HasValue
            ? $"api/notes/deletions?since={Uri.EscapeDataString(since.Value.ToUniversalTime().ToString("O"))}"
            : "api/notes/deletions";
        var list = await GetJsonAsync<List<DeletedApiNote>>(url, ct).ConfigureAwait(false) ?? [];
        return list.Select(n => n.Id).ToHashSet();
    }

    public ApiNote Create(ApiNoteWrite note) => CreateAsync(note).GetAwaiter().GetResult();

    public async Task<ApiNote> CreateAsync(ApiNoteWrite note, CancellationToken ct = default)
    {
        using var req = CreateRequest(HttpMethod.Post, "api/notes", JsonContent.Create(note, options: JsonOptions));
        using var response = await SharedHttp.SendAsync(req, ct).ConfigureAwait(false);
        await EnsureSuccessAsync(response).ConfigureAwait(false);
        return await response.Content.ReadFromJsonAsync<ApiNote>(JsonOptions, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException("The notes API returned an empty create response.");
    }

    public ApiNote Update(long id, ApiNoteWrite note) => UpdateAsync(id, note).GetAwaiter().GetResult();

    public async Task<ApiNote> UpdateAsync(long id, ApiNoteWrite note, CancellationToken ct = default)
    {
        using var req = CreateRequest(HttpMethod.Put, $"api/notes/{id}", JsonContent.Create(note, options: JsonOptions));
        using var response = await SharedHttp.SendAsync(req, ct).ConfigureAwait(false);
        await EnsureSuccessAsync(response).ConfigureAwait(false);
        return await response.Content.ReadFromJsonAsync<ApiNote>(JsonOptions, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException("The notes API returned an empty update response.");
    }

    public void PublishRepositories(IReadOnlyCollection<string> paths) => PublishRepositoriesAsync(paths).GetAwaiter().GetResult();

    public async Task PublishRepositoriesAsync(IReadOnlyCollection<string> paths, CancellationToken ct = default)
    {
        var repositories = paths
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(path => new
            {
                Path = path,
                Name = System.IO.Path.GetFileName(path.TrimEnd('\\', '/'))
            })
            .ToList();
        using var req = CreateRequest(HttpMethod.Put, "api/repositories", JsonContent.Create(new { Repositories = repositories }, options: JsonOptions));
        using var response = await SharedHttp.SendAsync(req, ct).ConfigureAwait(false);
        await EnsureSuccessAsync(response).ConfigureAwait(false);
    }

    public int Import(IReadOnlyCollection<ApiNoteWrite> notes) => ImportAsync(notes).GetAwaiter().GetResult();

    public async Task<int> ImportAsync(IReadOnlyCollection<ApiNoteWrite> notes, CancellationToken ct = default)
    {
        using var req = CreateRequest(HttpMethod.Post, "api/notes/import", JsonContent.Create(new { Notes = notes }, options: JsonOptions));
        using var response = await SharedHttp.SendAsync(req, ct).ConfigureAwait(false);
        await EnsureSuccessAsync(response).ConfigureAwait(false);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        return document.RootElement.GetProperty("imported").GetInt32();
    }

    public void Delete(long id, DateTime expectedUpdatedUtc) => DeleteAsync(id, expectedUpdatedUtc).GetAwaiter().GetResult();

    public async Task DeleteAsync(long id, DateTime expectedUpdatedUtc, CancellationToken ct = default)
    {
        var expected = Uri.EscapeDataString(new DateTimeOffset(DateTime.SpecifyKind(expectedUpdatedUtc, DateTimeKind.Utc)).ToString("O"));
        using var req = CreateRequest(HttpMethod.Delete, $"api/notes/{id}?expectedUpdatedUtc={expected}");
        using var response = await SharedHttp.SendAsync(req, ct).ConfigureAwait(false);
        await EnsureSuccessAsync(response).ConfigureAwait(false);
    }

    public void UploadImage(string id, string mimeType, byte[] data) => UploadImageAsync(id, mimeType, data).GetAwaiter().GetResult();

    public async Task UploadImageAsync(string id, string mimeType, byte[] data, CancellationToken ct = default)
    {
        var payload = new
        {
            Id = id,
            MimeType = mimeType,
            DataBase64 = Convert.ToBase64String(data)
        };
        using var req = CreateRequest(HttpMethod.Post, "api/images", JsonContent.Create(payload, options: JsonOptions));
        using var response = await SharedHttp.SendAsync(req, ct).ConfigureAwait(false);
        await EnsureSuccessAsync(response).ConfigureAwait(false);
    }

    public byte[]? DownloadImage(string id) => DownloadImageAsync(id).GetAwaiter().GetResult();

    public async Task<byte[]?> DownloadImageAsync(string id, CancellationToken ct = default)
    {
        using var req = CreateRequest(HttpMethod.Get, $"api/images/{Uri.EscapeDataString(id)}");
        using var response = await SharedHttp.SendAsync(req, ct).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        await EnsureSuccessAsync(response).ConfigureAwait(false);
        return await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
    }

    public async Task<bool> DeleteImageAsync(string id, CancellationToken ct = default)
    {
        using var req = CreateRequest(HttpMethod.Delete, $"api/images/{Uri.EscapeDataString(id)}");
        using var response = await SharedHttp.SendAsync(req, ct).ConfigureAwait(false);
        return response.IsSuccessStatusCode || response.StatusCode == HttpStatusCode.NotFound;
    }

    public void TestConnection() => TestConnectionAsync().GetAwaiter().GetResult();

    public async Task TestConnectionAsync(CancellationToken ct = default)
    {
        var delta = await GetSyncDeltaAsync(long.MaxValue, ct).ConfigureAwait(false);
        if (delta == null)
            _ = await GetNotesAsync(null, ct).ConfigureAwait(false);
    }

    public async Task<ServerSettingsDto> GetServerSettingsAsync(CancellationToken ct = default)
    {
        return await GetJsonAsync<ServerSettingsDto>("api/settings", ct).ConfigureAwait(false)
            ?? new ServerSettingsDto(365);
    }

    public async Task<ServerSettingsDto> UpdateServerSettingsAsync(int recycleBinRetentionDays, CancellationToken ct = default)
    {
        using var req = CreateRequest(
            HttpMethod.Put,
            "api/settings",
            JsonContent.Create(new ServerSettingsDto(recycleBinRetentionDays), options: JsonOptions));
        using var response = await SharedHttp.SendAsync(req, ct).ConfigureAwait(false);
        await EnsureSuccessAsync(response).ConfigureAwait(false);
        return await response.Content.ReadFromJsonAsync<ServerSettingsDto>(JsonOptions, ct).ConfigureAwait(false)
            ?? new ServerSettingsDto(recycleBinRetentionDays);
    }

    public async Task<RecycleBinPageDto> GetRecycleBinAsync(
        int windowDays = 30,
        DateTimeOffset? beforeUtc = null,
        long? beforeId = null,
        int limit = 100,
        CancellationToken ct = default)
    {
        var query = new List<string>
        {
            $"windowDays={Math.Clamp(windowDays, 1, 3650)}",
            $"limit={Math.Clamp(limit, 1, 500)}"
        };
        if (beforeUtc.HasValue)
            query.Add($"beforeUtc={Uri.EscapeDataString(beforeUtc.Value.ToUniversalTime().ToString("O"))}");
        if (beforeId.HasValue)
            query.Add($"beforeId={beforeId.Value}");
        var url = "api/recycle-bin?" + string.Join("&", query);
        return await GetJsonAsync<RecycleBinPageDto>(url, ct).ConfigureAwait(false)
            ?? new RecycleBinPageDto([], 0, 365, false, 0, null, null);
    }

    public async Task<ApiNote> RestoreRecycleBinNoteAsync(long id, CancellationToken ct = default)
    {
        using var req = CreateRequest(HttpMethod.Post, $"api/recycle-bin/{id}/restore");
        using var response = await SharedHttp.SendAsync(req, ct).ConfigureAwait(false);
        await EnsureSuccessAsync(response).ConfigureAwait(false);
        return await response.Content.ReadFromJsonAsync<ApiNote>(JsonOptions, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException("The notes API returned an empty restore response.");
    }

    public async Task PermanentlyDeleteRecycleBinNoteAsync(long id, CancellationToken ct = default)
    {
        using var req = CreateRequest(HttpMethod.Delete, $"api/recycle-bin/{id}");
        using var response = await SharedHttp.SendAsync(req, ct).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound) return;
        await EnsureSuccessAsync(response).ConfigureAwait(false);
    }

    public async Task<int> EmptyRecycleBinAsync(CancellationToken ct = default)
    {
        using var req = CreateRequest(HttpMethod.Delete, "api/recycle-bin");
        using var response = await SharedHttp.SendAsync(req, ct).ConfigureAwait(false);
        await EnsureSuccessAsync(response).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        return doc.RootElement.TryGetProperty("purged", out var purged) ? purged.GetInt32() : 0;
    }

    public void Dispose() { }

    private static async Task EnsureSuccessAsync(HttpResponseMessage response)
    {
        if (response.IsSuccessStatusCode) return;
        var detail = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.Conflict)
            throw new NoteConflictException("This note was changed on another device. Reload the server version before saving again.");
        throw new InvalidOperationException($"Notes API returned HTTP {(int)response.StatusCode}: {detail}");
    }
}

internal sealed record SyncDeltaResponse(
    long Revision,
    List<ApiNote> Notes,
    List<long> DeletedIds);

internal sealed record ApiNote(
    long Id,
    string RepoPath,
    string Title,
    string Body,
    DateTimeOffset CreatedUtc,
    DateTimeOffset UpdatedUtc);

internal sealed record DeletedApiNote(long Id, DateTimeOffset DeletedUtc);

internal sealed record ApiNoteWrite(
    string RepoPath,
    string Title,
    string Body,
    DateTimeOffset? CreatedUtc = null,
    DateTimeOffset? UpdatedUtc = null,
    DateTimeOffset? ExpectedUpdatedUtc = null,
    long? Id = null);

internal sealed class NoteConflictException : Exception
{
    public NoteConflictException(string message) : base(message) { }
}

internal sealed record ServerSettingsDto(int RecycleBinRetentionDays);

internal sealed record RecycleBinNoteDto(
    long Id,
    string RepoPath,
    string Title,
    string Body,
    DateTimeOffset CreatedUtc,
    DateTimeOffset UpdatedUtc,
    DateTimeOffset DeletedUtc);

internal sealed record RecycleBinPageDto(
    List<RecycleBinNoteDto> Notes,
    int TotalCount,
    int RetentionDays,
    bool HasMore,
    int OlderCount,
    DateTimeOffset? NextBeforeUtc,
    long? NextBeforeId);
