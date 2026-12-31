using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using PartyBox.Api.Services;
using Xunit;

namespace PartyBox.IntegrationTests;

/// <summary>
/// Live hardware test for <see cref="KodiJsonRpcPlayer"/> (added on ticket #53
/// at Dan's request): drives the real Kodi over the LAN, actually plays a
/// YouTube radio URL through the SendToKodi addon, then stops it. Skipped
/// unless LIVE_KODI is set to 1/true/yes, so the default suite stays hermetic
/// (no Kodi reachable required on other machines).
///
/// Settings resolution: KODI__Endpoint / KODI__Username / KODI__Password env
/// overrides win; otherwise .scratch/.env supplies PI_HOST (endpoint host),
/// KODI_WEB_USER and KODI_WEB_PASS.
/// </summary>
[Trait("Category", "Live")]
public class LiveKodiPlayerTests
{
    // YouTube radio URL carrying &list/&start_radio query parameters — this is
    // the end-to-end proof of full URL encoding: an un-encoded '&' would split
    // into spurious SendToKodi plugin parameters and the radio would not play.
    private const string RadioUrl = "https://www.youtube.com/watch?v=rrk8HRglZ8Q&list=RDrrk8HRglZ8Q&start_radio=1";

    [Fact]
    public async Task PlayAsync_On_Real_Kodi_Plays_Radio_Url_And_Stops()
    {
        // Gated so the default suite stays hermetic (xunit 2.x has no runtime
        // skip API; a gated test passes with a console note when not enabled).
        var live = Environment.GetEnvironmentVariable("LIVE_KODI");
        if (live is not ("1" or "true" or "yes"))
        {
            Console.WriteLine("[live] SKIPPED — set LIVE_KODI=1 to run the live Kodi test (requires a Kodi on the LAN).");
            return;
        }

        var (endpoint, username, password) = ResolveKodiSettings();
        if (endpoint is null || endpoint.Length == 0)
        {
            Console.WriteLine("[live] SKIPPED — no Kodi endpoint found: set KODI__Endpoint or PI_HOST in .scratch/.env.");
            return;
        }

        Console.WriteLine($"[live] Kodi endpoint: {endpoint} (user: {username})");

        await using var player = new KodiJsonRpcPlayer(endpoint, username, password,
            NullLogger<KodiJsonRpcPlayer>.Instance, new HttpClientHandler());

        await player.PlayAsync(RadioUrl);

        using var http = CreateAuthedClient(endpoint, username, password);

        // Resolution through the SendToKodi addon is async, and a radio playlist
        // can take a while to reach first audio (observed ~50s for a radio URL) —
        // poll until speed > 0.
        var started = false;
        var last = "";
        var deadline = DateTime.UtcNow.AddSeconds(90);
        while (DateTime.UtcNow < deadline)
        {
            await Task.Delay(TimeSpan.FromSeconds(3));
            last = await RpcAsync(http, endpoint, username, password,
                "Player.GetProperties", """{"playerid":1,"properties":["speed","type"]}""");
            Console.WriteLine($"[live] properties: {last}");
            if (TrySpeed(last, out var speed) && speed > 0)
            {
                started = true;
                break;
            }
        }

        Assert.True(started, $"Kodi never reported speed > 0 within 90s. Last response: {last}");

        // Player.StopAsync is a deliberate no-op in #53 — stop via raw RPC, then
        // wait for the player to actually go quiet so the test never leaves the
        // speakers playing.
        var stop = await RpcAsync(http, endpoint, username, password,
            "Player.Stop", """{"playerid":1}""");
        Assert.Contains("\"OK\"", stop);

        var stopped = false;
        var stopDeadline = DateTime.UtcNow.AddSeconds(15);
        while (DateTime.UtcNow < stopDeadline)
        {
            last = await RpcAsync(http, endpoint, username, password,
                "Player.GetProperties", """{"playerid":1,"properties":["speed"]}""");
            // An error response after Stop means the player tore down — quiet.
            if (last.Contains("\"error\"") || (TrySpeed(last, out var speed) && speed == 0))
            {
                stopped = true;
                break;
            }
            await Task.Delay(TimeSpan.FromSeconds(2));
        }

        Assert.True(stopped, $"Kodi never went quiet after Player.Stop. Last response: {last}");
        Console.WriteLine("[live] playback confirmed and stopped.");
    }

    private static HttpClient CreateAuthedClient(string endpoint, string? username, string? password)
    {
        var http = new HttpClient { BaseAddress = new Uri(endpoint) };
        if (!string.IsNullOrEmpty(username))
        {
            var credentials = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{username}:{password}"));
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", credentials);
        }
        return http;
    }

    private static async Task<string> RpcAsync(HttpClient http, string endpoint, string? username, string? password,
        string method, string parametersJson)
    {
        var envelope = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = Random.Shared.Next(),
            ["method"] = method,
            ["params"] = JsonNode.Parse(parametersJson),
        };
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{endpoint.TrimEnd('/')}/jsonrpc")
        {
            Content = new StringContent(envelope.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        var response = await http.SendAsync(request);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync();
    }

    private static bool TrySpeed(string body, out double speed)
    {
        speed = 0;
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("result", out var result)
                && result.ValueKind == JsonValueKind.Object
                && result.TryGetProperty("speed", out var s)
                && s.ValueKind == JsonValueKind.Number)
            {
                speed = s.GetDouble();
                return true;
            }
        }
        catch (JsonException)
        {
            // Unparseable response — treat as "not playing".
        }
        return false;
    }

    private static (string? Endpoint, string? Username, string? Password) ResolveKodiSettings()
    {
        var endpoint = Environment.GetEnvironmentVariable("KODI__Endpoint");
        var username = Environment.GetEnvironmentVariable("KODI__Username");
        var password = Environment.GetEnvironmentVariable("KODI__Password");

        var envFile = FindEnvFile();
        if (envFile is not null)
        {
            foreach (var (key, value) in ParseDotEnv(envFile))
            {
                switch (key)
                {
                    case "KODI_WEB_USER" when string.IsNullOrEmpty(username):
                        username = value;
                        break;
                    case "KODI_WEB_PASS" when string.IsNullOrEmpty(password):
                        password = value;
                        break;
                    case "PI_HOST" when string.IsNullOrEmpty(endpoint) && value.Length > 0:
                        endpoint = $"http://{value}:8080";
                        break;
                }
            }
        }

        return (endpoint, username, password);
    }

    private static string? FindEnvFile()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, ".scratch", ".env");
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    private static IEnumerable<(string Key, string Value)> ParseDotEnv(string path)
    {
        foreach (var line in File.ReadLines(path))
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('#')) continue;
            var idx = trimmed.IndexOf('=');
            if (idx <= 0) continue;
            var key = trimmed[..idx].Trim();
            var value = trimmed[(idx + 1)..].Trim().Trim('\'', '"');
            yield return (key, value);
        }
    }
}