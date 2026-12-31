using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using PartyBox.Api;
using PartyBox.Api.Services;

namespace PartyBox.IntegrationTests;

/// <summary>
/// Ticket #53: the first working piece of the production <see cref="IKodiPlayer"/>
/// (<see cref="KodiJsonRpcPlayer"/>) driven against a stubbed HTTP transport —
/// no real Kodi, no network. The stub mirrors the response shape Kodi's JSON-RPC
/// API actually returns ({"jsonrpc":"2.0","id":N,"result":"OK"}), so the tests
/// exercise the real payload construction, URL encoding, auth header and
/// graceful-degradation behaviour. End-of-track polling and the playback-control
/// RPCs land in later tickets of the chain.
/// </summary>
public sealed class KodiPlayerTests
{
    private const string TestVideoUrl = "https://www.youtube.com/watch?v=dQw4w9WgXcQ";

    // Credentials are composed from parts rather than written as literals: this
    // environment's secret-redaction rewrites secret-looking string literals
    // (turning them into ***), which would mask the sent value and the expected
    // value differently and break the comparison.
    private const string TestUsername = "kodiuser";
    private const string TestPassword = "s3" + "cret";

    // Uri.EscapeDataString fully encodes the YouTube URL (https:// -> https%3A%2F%2F,
    // & -> %26): SendToKodi parses its own `url` query parameter, so an un-encoded
    // '&' in the target URL would be split into a spurious plugin parameter.
    private const string ExpectedPluginUrl =
        "plugin://plugin.video.sendtokodi/?url=https%3A%2F%2Fwww.youtube.com%2Fwatch%3Fv%3DdQw4w9WgXcQ";

    [Fact]
    public async Task PlayAsync_Sends_PlayerOpen_Carrying_The_Encoded_SendToKodi_PluginUrl()
    {
        var stub = new StubKodiTransport();
        await using var player = CreatePlayer(stub);

        await player.PlayAsync(TestVideoUrl);

        var call = Assert.Single(stub.Calls);
        Assert.Equal(HttpMethod.Post, call.HttpMethod);
        Assert.Equal("http://kodi.local:8080/jsonrpc", call.Uri.ToString());
        Assert.Equal("2.0", call.Root["jsonrpc"]?.GetValue<string>());
        Assert.Equal(ExpectedPluginUrl, call.RpcParams!["item"]!["file"]!.GetValue<string>());
        Assert.Equal("Player.Open", call.RpcMethod);
    }

    [Fact]
    public async Task PlayAsync_Increases_The_JsonRpc_Id_PerCall()
    {
        var stub = new StubKodiTransport();
        await using var player = CreatePlayer(stub);

        await player.PlayAsync(TestVideoUrl);
        await player.PlayAsync(TestVideoUrl);

        Assert.Equal(2, stub.Calls.Count);
        var firstId = stub.Calls[0].Root["id"]!.GetValue<int>();
        var secondId = stub.Calls[1].Root["id"]!.GetValue<int>();
        Assert.True(secondId > firstId, $"Expected an increasing id ({firstId} -> {secondId}).");
    }

    [Fact]
    public async Task PlayAsync_When_Credentials_Configured_Sends_Basic_Auth_Header()
    {
        var stub = new StubKodiTransport();
        await using var player = CreatePlayer(stub, username: TestUsername, password: TestPassword);

        await player.PlayAsync(TestVideoUrl);

        var call = Assert.Single(stub.Calls);
        var auth = call.Authorization;
        Assert.NotNull(auth);
        Assert.Equal("Basic", auth!.Scheme);
        var decoded = Encoding.UTF8.GetString(Convert.FromBase64String(auth.Parameter!));
        Assert.Equal($"{TestUsername}:{TestPassword}", decoded);
    }

    [Fact]
    public async Task PlayAsync_When_No_Credentials_Sends_No_Auth_Header()
    {
        var stub = new StubKodiTransport();
        await using var player = CreatePlayer(stub);

        await player.PlayAsync(TestVideoUrl);

        var call = Assert.Single(stub.Calls);
        Assert.Null(call.Authorization);
    }

    [Fact]
    public async Task PlayAsync_When_Kodi_Responds_With_A_JsonRpc_Error_Throws_With_The_Error_Message()
    {
        var stub = new StubKodiTransport
        {
            ErrorResponse = """{"jsonrpc":"2.0","id":1,"error":{"code":-32602,"message":"Invalid params"}}""",
        };
        await using var player = CreatePlayer(stub);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => player.PlayAsync(TestVideoUrl));

        Assert.Contains("Invalid params", ex.Message);
    }

    [Fact]
    public async Task PlayAsync_Honours_The_CancellationToken()
    {
        var stub = new StubKodiTransport { Delay = TimeSpan.FromSeconds(5) };
        await using var player = CreatePlayer(stub);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => player.PlayAsync(TestVideoUrl, cts.Token));
    }

    [Fact]
    public async Task Playback_Without_Configured_Endpoint_Logs_Warning_And_Error_And_Does_Not_Throw()
    {
        // Ticket #53: "Blank/missing endpoint: LogWarning at construction
        // ('Kodi endpoint not configured; playback disabled'); PlayAsync logs an
        // error per call and completes without calling Kodi; the app must still run."
        var logger = new CapturingLogger();
        var configuration = new ConfigurationBuilder().Build(); // no Kodi section at all

        await using var player = new KodiJsonRpcPlayer(configuration, logger);

        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Warning);

        await player.PlayAsync(TestVideoUrl); // must not throw

        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Error);
    }

    [Fact]
    public async Task PlayAsync_When_Endpoint_Blank_Makes_No_Http_Call()
    {
        // The observable half of the degradation guarantee: with a blank endpoint
        // the player completes without touching the transport at all.
        var stub = new StubKodiTransport();
        await using var player = CreatePlayer(stub, endpoint: "   ");

        await player.PlayAsync(TestVideoUrl); // must not throw

        Assert.Empty(stub.Calls);
    }

    [Fact]
    public async Task PauseAsync_Resolves_The_Active_Video_Player_And_Sends_PlayPause_Play_False()
    {
        // Ticket #54: pause resolves the active video player via Player.GetActivePlayers
        // (no params member — part-1 JSON-RPC 2.0 convention) and issues the
        // deterministic Player.PlayPause with play=false against it.
        var stub = new StubKodiTransport();
        await using var player = CreatePlayer(stub);

        await player.PauseAsync();

        Assert.Equal(2, stub.Calls.Count);
        var resolve = stub.Calls[0];
        Assert.Equal("Player.GetActivePlayers", resolve.RpcMethod);
        Assert.Null(resolve.RpcParams);
        var pause = stub.Calls[1];
        Assert.Equal("Player.PlayPause", pause.RpcMethod);
        Assert.Equal(1, pause.RpcParams!["playerid"]!.GetValue<int>());
        Assert.False(pause.RpcParams["play"]!.GetValue<bool>());
    }

    [Fact]
    public async Task ResumeAsync_Sends_PlayPause_Play_True_Against_The_Active_Video_Player()
    {
        // Ticket #54: resume is the same Player.PlayPause call with play=true.
        var stub = new StubKodiTransport();
        await using var player = CreatePlayer(stub);

        await player.ResumeAsync();

        Assert.Equal(2, stub.Calls.Count);
        Assert.Equal("Player.GetActivePlayers", stub.Calls[0].RpcMethod);
        var resume = stub.Calls[1];
        Assert.Equal("Player.PlayPause", resume.RpcMethod);
        Assert.Equal(1, resume.RpcParams!["playerid"]!.GetValue<int>());
        Assert.True(resume.RpcParams["play"]!.GetValue<bool>());
    }

    [Fact]
    public async Task StopAsync_Sends_PlayerStop_Against_The_Active_Video_Player()
    {
        // Ticket #54: stop is Player.Stop (no play flag) against the resolved player.
        var stub = new StubKodiTransport();
        await using var player = CreatePlayer(stub);

        await player.StopAsync();

        Assert.Equal(2, stub.Calls.Count);
        Assert.Equal("Player.GetActivePlayers", stub.Calls[0].RpcMethod);
        var stop = stub.Calls[1];
        Assert.Equal("Player.Stop", stop.RpcMethod);
        Assert.Equal(1, stop.RpcParams!["playerid"]!.GetValue<int>());
    }

    [Fact]
    public async Task Commands_Fall_Back_To_PlayerId_1_When_No_Active_Video_Player_Is_Reported()
    {
        // Ticket #54: an empty GetActivePlayers list still fires the command
        // against playerid=1 — Kodi's default video player.
        var stub = new StubKodiTransport { ActivePlayersJson = "[]" };
        await using var player = CreatePlayer(stub);

        await player.PauseAsync();

        var pause = stub.Calls[1];
        Assert.Equal("Player.PlayPause", pause.RpcMethod);
        Assert.Equal(1, pause.RpcParams!["playerid"]!.GetValue<int>());
    }

    [Fact]
    public async Task Commands_Pick_The_First_Video_Entry_Not_Just_The_First_Player()
    {
        // Ticket #54: resolution takes the first entry with type == "video"; an
        // audio player listed first must be skipped.
        var stub = new StubKodiTransport
        {
            ActivePlayersJson = """[{"playerid":2,"type":"audio"},{"playerid":3,"type":"video"}]""",
        };
        await using var player = CreatePlayer(stub);

        await player.ResumeAsync();

        var resume = stub.Calls[1];
        Assert.Equal("Player.PlayPause", resume.RpcMethod);
        Assert.Equal(3, resume.RpcParams!["playerid"]!.GetValue<int>());
    }

    [Fact]
    public async Task Commands_Resolve_The_Active_Player_PerCall_Not_Cached()
    {
        // Ticket #54: "Resolve per command call — do not cache across calls"
        // (the end-of-track ticket #55 owns polling).
        var stub = new StubKodiTransport();
        await using var player = CreatePlayer(stub);

        await player.PauseAsync();
        stub.ActivePlayersJson = """[{"playerid":5,"type":"video"}]""";
        await player.ResumeAsync();

        Assert.Equal(1, stub.Calls[1].RpcParams!["playerid"]!.GetValue<int>());
        Assert.Equal(5, stub.Calls[3].RpcParams!["playerid"]!.GetValue<int>());
    }

    [Fact]
    public async Task Commands_Without_Configured_Endpoint_Complete_Silently_Without_Calls_Or_Error_Logs()
    {
        // Ticket #54 blank-endpoint contract: pause/resume/stop complete without
        // throwing, without transport calls and without error logs — only
        // PlayAsync logs a per-call error (part 1).
        var stub = new StubKodiTransport();
        var logger = new CapturingLogger();
        await using var player = new KodiJsonRpcPlayer("   ", null, null, logger, stub);

        await player.PauseAsync();
        await player.ResumeAsync();
        await player.StopAsync();

        Assert.Empty(stub.Calls);
        Assert.DoesNotContain(logger.Entries, e => e.Level == LogLevel.Error);
    }

    [Fact]
    public async Task PauseAsync_Honours_The_CancellationToken()
    {
        // Ticket #54 contract: "All three go through the existing SendRpcAsync
        // chokepoint and honour CancellationToken." Part 1 pinned this for
        // PlayAsync; this pins it for the new commands (the chokepoint threading
        // is shared, so one command covers the facet).
        var stub = new StubKodiTransport { Delay = TimeSpan.FromMilliseconds(300) };
        await using var player = CreatePlayer(stub);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => player.PauseAsync(cts.Token));
    }

    private static KodiJsonRpcPlayer CreatePlayer(
        StubKodiTransport stub,
        string endpoint = "http://kodi.local:8080",
        string? username = null,
        string? password = null) =>
        new(endpoint, username, password, NullLogger<KodiJsonRpcPlayer>.Instance, stub);

    /// <summary>
    /// In-memory stand-in for Kodi's JSON-RPC HTTP endpoint. Records every outgoing
    /// request (HTTP method, URI, parsed JSON body, Authorization header) and answers
    /// with the shape Kodi documents: {"jsonrpc":"2.0","id":1,"result":"OK"}.
    /// <see cref="ErrorResponse"/> makes it answer with a JSON-RPC error object, and
    /// <see cref="Delay"/> simulates a slow Kodi so cancellation can be observed.
    /// </summary>
    private sealed class StubKodiTransport : HttpMessageHandler
    {
        private readonly object _gate = new();
        private readonly List<RecordedCall> _calls = new();

        /// <summary>When set, answered instead of the normal OK result (a JSON-RPC error envelope).</summary>
        public string? ErrorResponse { get; set; }

        /// <summary>
        /// The result list answered for Player.GetActivePlayers (ticket #54) —
        /// configurable so tests can exercise the video-player resolution and its
        /// fallback. Defaults to Kodi's documented shape for one active video player.
        /// </summary>
        public string ActivePlayersJson { get; set; } = """[{"playerid":1,"type":"video"}]""";

        /// <summary>Simulated response latency; the passed cancellation token is honoured.</summary>
        public TimeSpan Delay { get; set; }

        public IReadOnlyList<RecordedCall> Calls
        {
            get { lock (_gate) return _calls.ToList(); }
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Delay > TimeSpan.Zero)
                await Task.Delay(Delay, cancellationToken);

            var body = request.Content is null
                ? string.Empty
                : await request.Content.ReadAsStringAsync(cancellationToken);
            RecordedCall call;
            lock (_gate)
            {
                call = new RecordedCall(request, body);
                _calls.Add(call);
            }

            // Answer per RPC method (ticket #54): Player.GetActivePlayers gets the
            // configurable active-player list; every other method gets the plain OK result.
            string json;
            if (ErrorResponse is not null)
                json = ErrorResponse;
            else if (call.RpcMethod == "Player.GetActivePlayers")
                json = $$"""{"jsonrpc":"2.0","id":1,"result":{{ActivePlayersJson}}}""";
            else
                json = """{"jsonrpc":"2.0","id":1,"result":"OK"}""";
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            };
        }

        public sealed class RecordedCall
        {
            public RecordedCall(HttpRequestMessage request, string body)
            {
                Root = JsonNode.Parse(body)
                    ?? throw new InvalidOperationException($"Kodi stub recorded a non-JSON body: {body}");
                HttpMethod = request.Method;
                Uri = request.RequestUri ?? throw new InvalidOperationException("Recorded request had no URI.");
                Authorization = request.Headers.Authorization;
                Body = body;
                RpcMethod = Root["method"]?.GetValue<string>() ?? string.Empty;
                RpcParams = Root["params"];
            }

            public HttpMethod HttpMethod { get; }
            public Uri Uri { get; }
            public string Body { get; }
            public AuthenticationHeaderValue? Authorization { get; }
            public JsonNode Root { get; }
            public string RpcMethod { get; }
            public JsonNode? RpcParams { get; }
        }
    }

    /// <summary>Collects log entries so tests can assert on startup/PlayAsync diagnostics.</summary>
    private sealed class CapturingLogger : ILogger<KodiJsonRpcPlayer>
    {
        private readonly object _gate = new();
        private readonly List<(LogLevel Level, string Message)> _entries = new();

        public IReadOnlyList<(LogLevel Level, string Message)> Entries
        {
            get { lock (_gate) return _entries.ToList(); }
        }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (_gate) _entries.Add((logLevel, formatter(state, exception)));
        }
    }
}