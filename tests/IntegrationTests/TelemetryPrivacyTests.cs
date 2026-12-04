using System.Diagnostics;
using System.Net;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using server.Common.Api;
using server.Features.Movies;

namespace IntegrationTests;

/// <summary>What must never appear in logs, traces or metrics.</summary>
[Collection(DatabaseCollection.Name)]
public class TelemetryPrivacyTests(DatabaseFixture database) : IAsyncLifetime
{
    private const int CityId = 900_000_001;
    private const string OmdbKey = "omdb-key-7f3a9c";

    private readonly TelemetryCapture _telemetry = new();
    private readonly FakeOmdbServer _omdb = new();
    private ApiFactory _factory = null!;
    private WebApplicationFactory<Program> _api = null!;

    public async Task InitializeAsync()
    {
        await _omdb.StartAsync();
        _factory = new ApiFactory(database);
        _api = _factory.WithWebHostBuilder(builder =>
        {
            _telemetry.ConfigureApi(builder);
            builder.UseSetting("OMDB_API_KEY", OmdbKey);
            // HttpClient's most detailed logs, so that the test sees every URL it would log.
            builder.UseSetting("Logging:LogLevel:System.Net.Http", "Trace");
            builder.ConfigureTestServices(services =>
            {
                // Only the address changes. A fake handler would replace the one that records HttpClient spans.
                services.AddHttpClient<IMovieInfoClient, MovieInfoOmdbApiClient>(client =>
                    client.BaseAddress = _omdb.Address);
                services.Configure<OmdbOptions>(options => options.RetryDelays = [TimeSpan.Zero]);
            });
        });
    }

    public async Task DisposeAsync()
    {
        await _api.DisposeAsync();
        await _factory.DisposeAsync();
        await _omdb.DisposeAsync();
    }

    /// <summary>
    /// OpenTelemetry's ASP.NET Core instrumentation leaves out <c>client.address</c> by default, and the
    /// Azure Monitor exporter only sends an IP taken from that tag, so the app needs no code for this.
    /// This test catches a library update that starts recording it.
    /// </summary>
    [Theory]
    [InlineData("203.0.113.77", false)]
    [InlineData("203.0.113.77", true)]
    [InlineData("2001:db8:77::1", true)]
    public async Task ClientIp_IsNotRecorded(string ip, bool rateLimited)
    {
        var address = IPAddress.Parse(ip);
        _factory.Geocoder.GetByIdAsync(default).ReturnsForAnyArgs((CityInfo?)null);
        if (rateLimited) UseAllPermits(address);

        var status = await SearchFromAsync(address);

        status.Should().Be(rateLimited ? HttpStatusCode.TooManyRequests : HttpStatusCode.NotFound);
        await _telemetry.WaitForRequestSpanAsync($"/cities/{CityId}/search");
        _telemetry.AllText(_api.Services).Should().NotContain(text => text.Contains(ip));
    }

    [Theory]
    [InlineData(HttpStatusCode.OK)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task OmdbApiKey_IsNotRecorded(HttpStatusCode omdbStatus)
    {
        _omdb.Status = omdbStatus;
        using var scope = _api.Services.CreateScope();
        var client = scope.ServiceProvider.GetRequiredService<IMovieInfoClient>();

        var lookup = () => client.FindMovieAsync("Amelie", 2001);

        if (omdbStatus == HttpStatusCode.OK) await lookup.Should().NotThrowAsync();
        else await lookup.Should().ThrowAsync<MovieInfoUnavailableException>();
        _omdb.Queries.Should().NotBeEmpty().And.AllSatisfy(query => query.Should().Contain(OmdbKey));
        // Something was recorded about the calls, so that finding no key means something.
        await _telemetry.WaitForSpanAsync(span =>
            span.Kind == ActivityKind.Client && span.GetTagItem("server.port") as int? == _omdb.Address.Port);
        _telemetry.Logs.GetSnapshot().Should().Contain(log => log.Category!.StartsWith("System.Net.Http.HttpClient"));
        _telemetry.AllText(_api.Services).Should().NotContain(text => text.Contains(OmdbKey));
    }

    private void UseAllPermits(IPAddress address)
    {
        var limiter = _api.Services.GetRequiredService<UncachedSearchLimiter>();
        while (limiter.TryAcquire(address, out _)) { }
    }

    /// <summary>
    /// Sets the IP address before the request reaches the app, as a real connection does, so that it is
    /// already there when the request's span starts.
    /// </summary>
    private async Task<HttpStatusCode> SearchFromAsync(IPAddress address)
    {
        var context = await _api.Server.SendAsync(context =>
        {
            context.Connection.RemoteIpAddress = address;
            context.Request.Method = HttpMethods.Post;
            context.Request.Path = $"/cities/{CityId}/search";
        });
        return (HttpStatusCode)context.Response.StatusCode;
    }

    /// <summary>
    /// A local server in place of OMDb, which answers every request with <see cref="Status"/>,
    /// and with a movie when that is OK.
    /// </summary>
    private sealed class FakeOmdbServer : IAsyncDisposable
    {
        private const string Amelie =
            """{"Title":"Amelie","Year":"2001","Type":"movie","imdbID":"tt0211915","imdbVotes":"800,000","Response":"True"}""";

        private readonly List<string> _queries = [];
        private WebApplication? _app;

        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;

        public Uri Address { get; private set; } = null!;

        public IReadOnlyList<string> Queries
        {
            get
            {
                lock (_queries) return _queries.ToList();
            }
        }

        public async Task StartAsync()
        {
            var builder = WebApplication.CreateSlimBuilder();
            builder.WebHost.UseUrls("http://127.0.0.1:0"); // Any free port
            _app = builder.Build();
            _app.MapGet("/", (HttpRequest request) =>
            {
                lock (_queries) _queries.Add(request.QueryString.Value ?? "");
                return Status == HttpStatusCode.OK
                    ? Results.Text(Amelie, "application/json")
                    : Results.StatusCode((int)Status);
            });
            await _app.StartAsync();
            Address = new Uri(_app.Urls.Single() + "/");
        }

        public async ValueTask DisposeAsync()
        {
            if (_app is not null) await _app.DisposeAsync();
        }
    }
}
