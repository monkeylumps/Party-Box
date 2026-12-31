using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PartyBox.Api.Services;

/// <summary>
/// Ticket #53: the first working piece of the production <see cref="IKodiPlayer"/> —
/// authenticates to Kodi's JSON-RPC endpoint over HTTP and sends a play command
/// carrying a YouTube URL through the SendToKodi addon. Configured from app
/// settings (<c>Kodi:Endpoint</c>, <c>Kodi:Username</c>, <c>Kodi:Password</c>;
/// env overrides <c>Kodi__Endpoint</c>/<c>Kodi__Username</c>/<c>Kodi__Password</c>).
/// Keeps the app running silently when no Kodi endpoint is configured.
/// Not registered in Program.cs yet (that is part 4 of the #49 chain) — the
/// NoOpKodiPlayer seam stays registered until then.
/// </summary>
public sealed class KodiJsonRpcPlayer : IKodiPlayer, IAsyncDisposable
{
    private readonly string? _endpoint; // null when blank/missing — playback disabled
    private readonly string? _username;
    private readonly string? _password;
    private readonly ILogger<KodiJsonRpcPlayer> _logger;
    private readonly HttpClient _http;
    private int _nextId;

    // Accepted and stored per the ticket; consumed by the end-of-track polling
    // ticket (#54). Assigned but not read yet — the suppression is deliberate.
#pragma warning disable CS0414
    private readonly TimeSpan? _pollInterval;
    private readonly TimeSpan? _startTimeout;
#pragma warning restore CS0414

    // Never raised by this ticket (end-of-track detection is #54); the CS0067
    // suppression is deliberate — the event exists to satisfy IKodiPlayer.
    // Same pattern as NoOpKodiPlayer.
#pragma warning disable CS0067
    public event EventHandler<PlaybackStoppedEventArgs>? PlaybackStopped;
#pragma warning restore CS0067

    /// <summary>Production constructor — binds the Kodi:* configuration section.</summary>
    public KodiJsonRpcPlayer(IConfiguration configuration, ILogger<KodiJsonRpcPlayer> logger)
        : this(
            configuration["Kodi:Endpoint"],
            configuration["Kodi:Username"],
            configuration["Kodi:Password"],
            logger,
            new HttpClientHandler())
    {
    }

    /// <summary>
    /// Test constructor — explicit values, stubbed transport, polling knobs.
    /// The player disposes the transport it is given (HttpClient ownership).
    /// </summary>
    public KodiJsonRpcPlayer(
        string? endpoint,
        string? username,
        string? password,
        ILogger<KodiJsonRpcPlayer> logger,
        HttpMessageHandler transport,
        TimeSpan? pollInterval = null,
        TimeSpan? startTimeout = null)
    {
        _endpoint = Normalize(endpoint);
        _username = Normalize(username);
        // Credentials are used as given — never trimmed: a password with
        // meaningful leading/trailing whitespace must not be silently altered
        // (review finding, #53). Only the blank→null mapping applies.
        _password = string.IsNullOrWhiteSpace(password) ? null : password;
        _logger = logger;
        _pollInterval = pollInterval;
        _startTimeout = startTimeout;
        _http = new HttpClient(transport);

        if (_endpoint is null)
        {
            logger.LogWarning("Kodi endpoint not configured; playback disabled");
        }
    }

    public async Task PlayAsync(string videoUrl, CancellationToken ct = default)
    {
        if (_endpoint is null)
        {
            // Degradation contract (ticket #53): log per call, complete without
            // calling Kodi — the app must still run when playback is disabled.
            _logger.LogError("Kodi endpoint not configured; cannot play {VideoUrl}", videoUrl);
            return;
        }

        // SendToKodi parses its own `url` query parameter, so the YouTube URL is
        // fully encoded (https:// -> https%3A%2F%2F, & -> %26); an un-encoded '&'
        // would split into a spurious plugin parameter. Prototype decision carried
        // forward from #49; verify on hardware in the final ticket of the chain.
        var pluginUrl = "plugin://plugin.video.sendtokodi/?url=" + Uri.EscapeDataString(videoUrl);
        await SendRpcAsync("Player.Open", new { item = new { file = pluginUrl } }, ct).ConfigureAwait(false);
    }

    // Ticket #53: guard-clause only — the actual Player.PlayPause/Player.Stop RPCs
    // arrive in the end-of-track ticket (#54). Until then these complete silently,
    // whether or not an endpoint is configured (honest no-ops, not stubs that throw).
    public Task PauseAsync(CancellationToken ct = default) => Task.CompletedTask;

    public Task ResumeAsync(CancellationToken ct = default) => Task.CompletedTask;

    public Task StopAsync(CancellationToken ct = default) => Task.CompletedTask;

    /// <summary>
    /// The single HTTP chokepoint (ticket #53): POST the JSON-RPC 2.0 envelope to
    /// {endpoint}/jsonrpc with Basic auth only when a username is configured, then
    /// parse the result member. A JSON-RPC error object becomes an
    /// <see cref="InvalidOperationException"/> carrying error.message.
    /// </summary>
    private async Task<JsonNode?> SendRpcAsync(string method, object? parameters, CancellationToken ct)
    {
        if (_endpoint is null)
        {
            throw new InvalidOperationException("Kodi endpoint not configured; playback disabled.");
        }

        var id = Interlocked.Increment(ref _nextId);
        var envelope = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id,
            ["method"] = method,
        };
        // JSON-RPC 2.0: params MAY be omitted — emit the member only when there
        // are parameters, never "params": null (review finding, #53).
        if (parameters is not null)
        {
            envelope["params"] = JsonSerializer.SerializeToNode(parameters);
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, $"{_endpoint.TrimEnd('/')}/jsonrpc")
        {
            Content = new StringContent(envelope.ToJsonString(), Encoding.UTF8, "application/json"),
        };

        // Basic auth only when the username is non-blank; no header when blank.
        if (!string.IsNullOrEmpty(_username))
        {
            var credentials = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{_username}:{_password}"));
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic", credentials);
        }

        using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        var root = JsonNode.Parse(body)
            ?? throw new InvalidOperationException($"Kodi returned a non-JSON response for {method}: {body}");

        if (root["error"] is { } error)
        {
            var message = error["message"]?.GetValue<string>() ?? error.ToJsonString();
            throw new InvalidOperationException($"Kodi JSON-RPC error calling {method}: {message}");
        }

        return root["result"];
    }

    private static string? Normalize(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    public ValueTask DisposeAsync()
    {
        _http.Dispose();
        return ValueTask.CompletedTask;
    }
}