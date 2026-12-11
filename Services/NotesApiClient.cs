using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RepoNotes.Services;

internal sealed class NotesApiClient : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly HttpClient _http;

    public NotesApiClient(string baseUrl, string apiKey)
    {
        _http = new HttpClient { BaseAddress = new Uri(baseUrl.TrimEnd('/') + "/"), Timeout = TimeSpan.FromSeconds(20) };
        _http.DefaultRequestHeaders.Add("X-RepoNotes-Key", apiKey);
        _http.DefaultRequestHeaders.Accept.ParseAdd("application/json");
    }

    public List<ApiNote> GetNotes(DateTimeOffset? since = null) =>
        GetNotesAsync(since).GetAwaiter().GetResult();

    public async Task<List<ApiNote>> GetNotesAsync(DateTimeOffset? since = null, CancellationToken ct = default)
    {
        var url = since.HasValue
            ? $"api/notes?since={Uri.EscapeDataString(since.Value.ToUniversalTime().ToString("O"))}"
            : "api/notes";
        return await _http.GetFromJsonAsync<List<ApiNote>>(url, JsonOptions, ct).ConfigureAwait(false) ?? [];
    }

    public HashSet<long> GetDeletedNoteIds(DateTimeOffset? since = null) =>
        GetDeletedNoteIdsAsync(since).GetAwaiter().GetResult();

    public async Task<HashSet<long>> GetDeletedNoteIdsAsync(DateTimeOffset? since = null, CancellationToken ct = default)
    {
        var url = since.HasValue
            ? $"api/notes/deletions?since={Uri.EscapeDataString(since.Value.ToUniversalTime().ToString("O"))}"
            : "api/notes/deletions";
        var list = await _http.GetFromJsonAsync<List<DeletedApiNote>>(url, JsonOptions, ct).ConfigureAwait(false) ?? [];
        return list.Select(n => n.Id).ToHashSet();
    }

    public ApiNote Create(ApiNoteWrite note) => CreateAsync(note).GetAwaiter().GetResult();

    public async Task<ApiNote> CreateAsync(ApiNoteWrite note, CancellationToken ct = default)
    {
        using var response = await _http.PostAsJsonAsync("api/notes", note, JsonOptions, ct).ConfigureAwait(false);
        await EnsureSuccessAsync(response).ConfigureAwait(false);
        return await response.Content.ReadFromJsonAsync<ApiNote>(JsonOptions, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException("The notes API returned an empty create response.");
    }

    public ApiNote Update(long id, ApiNoteWrite note) => UpdateAsync(id, note).GetAwaiter().GetResult();

    public async Task<ApiNote> UpdateAsync(long id, ApiNoteWrite note, CancellationToken ct = default)
    {
        using var response = await _http.PutAsJsonAsync($"api/notes/{id}", note, JsonOptions, ct).ConfigureAwait(false);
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
        using var response = await _http.PutAsJsonAsync("api/repositories", new { Repositories = repositories }, JsonOptions, ct).ConfigureAwait(false);
        await EnsureSuccessAsync(response).ConfigureAwait(false);
    }

    public int Import(IReadOnlyCollection<ApiNoteWrite> notes) => ImportAsync(notes).GetAwaiter().GetResult();

    public async Task<int> ImportAsync(IReadOnlyCollection<ApiNoteWrite> notes, CancellationToken ct = default)
    {
        using var response = await _http.PostAsJsonAsync("api/notes/import", new { Notes = notes }, JsonOptions, ct).ConfigureAwait(false);
        await EnsureSuccessAsync(response).ConfigureAwait(false);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        return document.RootElement.GetProperty("imported").GetInt32();
    }

    public void Delete(long id, DateTime expectedUpdatedUtc) => DeleteAsync(id, expectedUpdatedUtc).GetAwaiter().GetResult();

    public async Task DeleteAsync(long id, DateTime expectedUpdatedUtc, CancellationToken ct = default)
    {
        var expected = Uri.EscapeDataString(new DateTimeOffset(DateTime.SpecifyKind(expectedUpdatedUtc, DateTimeKind.Utc)).ToString("O"));
        using var response = await _http.DeleteAsync($"api/notes/{id}?expectedUpdatedUtc={expected}", ct).ConfigureAwait(false);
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
        using var response = await _http.PostAsJsonAsync("api/images", payload, JsonOptions, ct).ConfigureAwait(false);
        await EnsureSuccessAsync(response).ConfigureAwait(false);
    }

    public byte[]? DownloadImage(string id) => DownloadImageAsync(id).GetAwaiter().GetResult();

    public async Task<byte[]?> DownloadImageAsync(string id, CancellationToken ct = default)
    {
        using var response = await _http.GetAsync($"api/images/{Uri.EscapeDataString(id)}", ct).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        await EnsureSuccessAsync(response).ConfigureAwait(false);
        return await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
    }

    public void TestConnection() => TestConnectionAsync().GetAwaiter().GetResult();

    public async Task TestConnectionAsync(CancellationToken ct = default) => _ = await GetNotesAsync(null, ct).ConfigureAwait(false);

    public void Dispose() => _http.Dispose();

    private static async Task EnsureSuccessAsync(HttpResponseMessage response)
    {
        if (response.IsSuccessStatusCode) return;
        var detail = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.Conflict)
            throw new NoteConflictException("This note was changed on another device. Reload the server version before saving again.");
        throw new InvalidOperationException($"Notes API returned HTTP {(int)response.StatusCode}: {detail}");
    }
}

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
