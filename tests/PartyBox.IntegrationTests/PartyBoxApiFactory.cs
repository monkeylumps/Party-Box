using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PartyBox.Api;

namespace PartyBox.IntegrationTests;

/// <summary>
/// Boots the real PartyBox.Api app via WebApplicationFactory with the two
/// external seams (YouTube search, Kodi player) replaced by in-memory fakes.
/// Tests access the same fake instances the app resolves via <see cref="Kodi"/>
/// and <see cref="Search"/> — configure them before making requests, read their
/// recordings after.
/// </summary>
public sealed class PartyBoxApiFactory : WebApplicationFactory<Program>
{
    public FakeKodiPlayer Kodi { get; } = new();

    public FakeYouTubeSearch Search { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder) =>
        builder.ConfigureTestServices(services =>
        {
            // Drop the no-op registrations from Program.cs, then register the
            // fakes as the single instance for each seam. Explicit type args on
            // AddSingleton<T> matter: AddSingleton(instance) would otherwise
            // register under the fake's concrete type and the app would still
            // resolve the no-op.
            services.RemoveAll<IYouTubeSearch>();
            services.RemoveAll<IKodiPlayer>();
            services.AddSingleton<IYouTubeSearch>(Search);
            services.AddSingleton<IKodiPlayer>(Kodi);
        });
}