namespace PackProphet.Services;

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

/// <summary>What is stored remotely, as it comes back.</summary>
public sealed record RemoteDoc(
    string Payload,
    string Nonce,
    string Writer,
    long Version,
    DateTimeOffset UpdatedAt);

/// <summary>Why a push did not happen. Each one needs a different response from the caller.</summary>
public enum PushOutcome
{
    Stored,

    /// <summary>
    /// Another device wrote between our pull and our push. Not an error: the caller pulls again,
    /// merges what it now knows, and retries. Sync would lose data without this.
    /// </summary>
    Superseded,

    /// <summary>The document was swept away as abandoned. The pairing has to be remade.</summary>
    Gone,

    /// <summary>Right id, wrong code. Should be unreachable, since both derive from the same code.</summary>
    Refused,

    /// <summary>No network, or the host is down. The local collection is unaffected.</summary>
    Unreachable,

    /// <summary>Bigger than the host will accept.</summary>
    TooLarge,

    /// <summary>
    /// Written to too recently. The host enforces a floor between writes to one document, because
    /// every other throttle in this app is in the browser and therefore advisory. Like
    /// <see cref="Superseded"/> it is not a lost edit -- the caller waits and comes back with the
    /// same state -- but it needs a longer wait and no second merge.
    /// </summary>
    TooFast,

    /// <summary>
    /// We pushed believing nothing was stored, and something is. Not a race -- no other device has
    /// to have written for this to happen -- so it is told apart from <see cref="Superseded"/>:
    /// the pull that came back empty is the thing that was wrong, and a retry only helps if the
    /// document really did appear between the two calls.
    /// </summary>
    AlreadyThere,

    /// <summary>
    /// The host answered no on its own account: a proxy rate limit, an origin it does not serve,
    /// an outage. <see cref="PushResult.Reason"/> says which. Not <see cref="Unreachable"/>, which
    /// would tell someone with working internet to check it.
    /// </summary>
    Rejected,
}

public sealed record PushResult(PushOutcome Outcome, long Version = 0, string? Reason = null);

/// <summary>
/// The host answered, and the answer was no.
///
/// Its own type because a pull had no way to say this. EnsureSuccessStatusCode throws
/// HttpRequestException, which is the same exception a browser raises when it cannot reach
/// anything at all -- so every deliberate refusal on the way in arrived at the user as "Offline.
/// Nothing was synced", including a rate limit, a blocked origin and an oversized body. A person
/// with working internet was told their connection was the problem, and the one thing that would
/// have identified the real cause was the status code being thrown away.
/// </summary>
public sealed class SyncRefusedException(string reason) : Exception(reason);

/// <summary>
/// The three calls this app makes to Supabase, and nothing else.
///
/// Only stored procedures, never the table: the published anon key can reach the functions in
/// db/sync.sql and cannot reach a row directly, so the worst an attacker with the key and no
/// pairing code can do is ask about documents they cannot name.
/// </summary>
public sealed class SyncTransport
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly SyncOptions _options;
    private readonly HttpClient _http;

    /// <summary>
    /// Its own HttpClient rather than the app's: the app's carries a BaseAddress of the site and no
    /// headers, and every request here needs the project key on it.
    /// </summary>
    /// <param name="handler">
    /// Substituted by tests. The outcome mapping below is the part of sync most worth covering and
    /// the part hardest to reach through a real server, since it is entirely about what a Postgres
    /// error means.
    /// </param>
    public SyncTransport(SyncOptions options, HttpMessageHandler? handler = null)
    {
        _options = options;
        _http = (handler is null ? new HttpClient() : new HttpClient(handler));
        _http.Timeout = TimeSpan.FromSeconds(20);

        if (!options.Configured) return;

        // Behind a proxy there is no key to send, and that is the whole reason for the proxy: a
        // credential the page does not hold is one nobody can lift out of it. The call names stay
        // the same, so the worker's paths and Supabase's line up and only the host differs.
        if (options.Proxied)
        {
            _http.BaseAddress = new Uri(options.ProxyUrl.TrimEnd('/') + "/");
            return;
        }

        _http.BaseAddress = new Uri(options.Url.TrimEnd('/') + "/rest/v1/rpc/");
        _http.DefaultRequestHeaders.Add("apikey", options.AnonKey);
        _http.DefaultRequestHeaders.Add("Authorization", $"Bearer {options.AnonKey}");
    }

    /// <summary>
    /// Null when there is nothing stored under this id, which is the ordinary first pull.
    ///
    /// Throws on a network failure rather than returning null, because those two have to be told
    /// apart: "no document" means push this device's collection up, and "unreachable" must leave
    /// everything alone. Callers catch it.
    /// </summary>
    public async Task<RemoteDoc?> PullAsync(SyncKeys keys, CancellationToken ct = default)
    {
        var response = await _http.PostAsJsonAsync(
            "sync_pull", new { doc_id = keys.Id, doc_auth = keys.Auth }, Json, ct);

        if (!response.IsSuccessStatusCode)
            throw new SyncRefusedException(
                Refusal(response.StatusCode, await response.Content.ReadAsStringAsync(ct)));

        // A table-returning function answers with an array; no document is an empty one rather
        // than a 404.
        var rows = await response.Content.ReadFromJsonAsync<List<RemoteDoc>>(Json, ct);
        return rows is { Count: > 0 } ? rows[0] : null;
    }

    /// <summary>
    /// Store a blob, but only if the document is still on the version we based it on. Pass null for
    /// <paramref name="expectedVersion"/> to mean "I believe nothing is stored here yet".
    /// </summary>
    public async Task<PushResult> PushAsync(
        SyncKeys keys,
        SealedState sealedState,
        string writer,
        long? expectedVersion,
        CancellationToken ct = default)
    {
        HttpResponseMessage response;
        try
        {
            response = await _http.PostAsJsonAsync("sync_push", new
            {
                doc_id = keys.Id,
                doc_auth = keys.Auth,
                doc_payload = sealedState.Payload,
                doc_nonce = sealedState.Nonce,
                doc_writer = writer,
                expected_version = expectedVersion,
            }, Json, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return new PushResult(PushOutcome.Unreachable);
        }

        if (response.IsSuccessStatusCode)
        {
            var version = await response.Content.ReadFromJsonAsync<long>(Json, ct);
            return new PushResult(PushOutcome.Stored, version);
        }

        // The functions raise with deliberate SQLSTATEs so the client can tell a race from a
        // refusal without matching on message text, which would break the day the wording changes.
        var body = await response.Content.ReadAsStringAsync(ct);
        var code = CodeOf(body);

        return code switch
        {
            "40001" => new PushResult(PushOutcome.Superseded),
            "P0002" => new PushResult(PushOutcome.Gone),
            "42501" => new PushResult(PushOutcome.Refused),
            "22001" => new PushResult(PushOutcome.TooLarge),
            "53400" => new PushResult(PushOutcome.TooFast),
            // 23505 is two devices creating one document at once: the loser finds it there.
            "55000" or "23505" => new PushResult(PushOutcome.AlreadyThere),
            _ => new PushResult(PushOutcome.Rejected, Reason: Refusal(response.StatusCode, body)),
        };
    }

    /// <summary>
    /// Delete the remote copy. True when it is gone, including when there was nothing to delete;
    /// false when the request did not land, so the caller must not say it was deleted.
    /// </summary>
    public async Task<bool> ForgetAsync(SyncKeys keys, CancellationToken ct = default)
    {
        try
        {
            var response = await _http.PostAsJsonAsync(
                "sync_forget", new { doc_id = keys.Id, doc_auth = keys.Auth }, Json, ct);

            return response.IsSuccessStatusCode;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return false;
        }
    }

    /// <summary>
    /// What to tell someone whose sync was turned away, in the terms that decide what they do next.
    ///
    /// The status is the host's, not Postgres's: a proxy in front of the database refuses on its
    /// own account -- too many requests, an origin it does not serve, a body over its cap -- and
    /// those never reach a SQLSTATE. Where one is present it is more specific, so it wins.
    /// </summary>
    private static string Refusal(HttpStatusCode status, string body) => CodeOf(body) switch
    {
        "42501" => "The stored copy did not accept that pairing code.",
        "22001" => "That collection is larger than the host will accept.",
        _ => (int)status switch
        {
            429 => "Too many requests. Nothing was synced; try again in a minute.",
            403 => "The host refused this app. Check the origin the sync proxy allows.",
            413 => "That collection is larger than the host will accept.",
            >= 500 => "The sync host is having trouble. Nothing was synced; your collection here is unaffected.",
            _ => $"The sync host refused the request ({(int)status}). Your collection here is unaffected.",
        },
    };

    private static string? CodeOf(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            return doc.RootElement.TryGetProperty("code", out var code) ? code.GetString() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
