using System.Net;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using server.Common.Api;
using server.Features.Movies;

namespace IntegrationTests;

/// <summary>
/// Behind App Service's front end, every request comes from the proxy, which names the client in
/// <c>X-Forwarded-For</c>. The <c>ASPNETCORE_FORWARDEDHEADERS_ENABLED</c> app setting turns on ASP.NET Core's
/// built-in handling of it; in configuration that is the key <see cref="Setting"/>.
/// </summary>
[Collection(DatabaseCollection.Name)]
public class ForwardedHeadersTests(DatabaseFixture database) : IAsyncLifetime
{
    private const string Setting = "FORWARDEDHEADERS_ENABLED";
    private const int CityId = 900_000_001;

    private static readonly IPAddress Proxy = IPAddress.Parse("172.16.0.5");
    private static readonly IPAddress Client = IPAddress.Parse("203.0.113.10");
    private static readonly IPAddress OtherClient = IPAddress.Parse("203.0.113.20");

    private readonly TelemetryCapture _telemetry = new();
    private ApiFactory _factory = null!;

    public Task InitializeAsync()
    {
        _factory = new ApiFactory(database);
        // An unknown City: a search is counted, but contacts nothing that costs money.
        _factory.Geocoder.GetByIdAsync(default).ReturnsForAnyArgs((CityInfo?)null);
        return Task.CompletedTask;
    }

    public async Task DisposeAsync() => await _factory.DisposeAsync();

    [Theory]
    [InlineData("203.0.113.20")]
    [InlineData("203.0.113.20:51234")] // App Service adds the client's port
    public async Task ClientsBehindTheProxy_HaveSeparateLimits(string otherClient)
    {
        await using var api = Api(forwardedHeaders: true);
        UseAllPermits(api, Client);

        (await SearchAsync(api, Proxy, forwardedFor: Client.ToString())).Should().Be(HttpStatusCode.TooManyRequests);
        (await SearchAsync(api, Proxy, forwardedFor: otherClient)).Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task ForgedForwardedAddress_DoesNotEscapeTheLimit()
    {
        await using var api = Api(forwardedHeaders: true);
        UseAllPermits(api, Client);

        // The client sent "X-Forwarded-For: 203.0.113.20", and the proxy appended the address it really came from.
        var status = await SearchAsync(api, Proxy, forwardedFor: $"{OtherClient}, {Client}");

        status.Should().Be(HttpStatusCode.TooManyRequests);
    }

    [Fact]
    public async Task WithoutTheSetting_ForwardedAddressIsIgnored()
    {
        await using var api = Api(forwardedHeaders: false);
        UseAllPermits(api, Client);

        var status = await SearchAsync(api, Client, forwardedFor: OtherClient.ToString());

        status.Should().Be(HttpStatusCode.TooManyRequests);
    }

    /// <summary>
    /// TLS ends at the proxy, so the request reaches the app over HTTP. Without the forwarded scheme,
    /// <c>UseHttpsRedirection</c> would redirect requests that were already HTTPS.
    /// </summary>
    [Theory]
    [InlineData("https", HttpStatusCode.OK)]
    [InlineData(null, HttpStatusCode.TemporaryRedirect)]
    public async Task ForwardedHttps_IsNotRedirected(string? forwardedProto, HttpStatusCode expected)
    {
        await using var api = Api(forwardedHeaders: true, configure: builder => builder.UseSetting("https_port", "443"));

        var context = await api.Server.SendAsync(context =>
        {
            context.Connection.RemoteIpAddress = Proxy;
            context.Request.Path = "/cities/featured";
            if (forwardedProto is not null) context.Request.Headers["X-Forwarded-Proto"] = forwardedProto;
        });

        ((HttpStatusCode)context.Response.StatusCode).Should().Be(expected);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ForwardedAddress_IsNotRecorded(bool rateLimited)
    {
        await using var api = Api(forwardedHeaders: true, configure: _telemetry.ConfigureApi);
        if (rateLimited) UseAllPermits(api, Client);

        var status = await SearchAsync(api, Proxy, forwardedFor: Client.ToString());

        status.Should().Be(rateLimited ? HttpStatusCode.TooManyRequests : HttpStatusCode.NotFound);
        await _telemetry.WaitForRequestSpanAsync($"/cities/{CityId}/search");
        _telemetry.AllText(api.Services).Should().NotContain(text => text.Contains(Client.ToString()));
    }

    private WebApplicationFactory<Program> Api(bool forwardedHeaders, Action<IWebHostBuilder>? configure = null) =>
        _factory.WithWebHostBuilder(builder =>
        {
            if (forwardedHeaders) builder.UseSetting(Setting, "true");
            configure?.Invoke(builder);
        });

    private static void UseAllPermits(WebApplicationFactory<Program> api, IPAddress address)
    {
        var limiter = api.Services.GetRequiredService<UncachedSearchLimiter>();
        while (limiter.TryAcquire(address, out _)) { }
    }

    /// <summary>
    /// Sets the connection's address before the request reaches the app, as a real connection from the
    /// proxy does, so that the forwarded headers middleware sees it.
    /// </summary>
    private static async Task<HttpStatusCode> SearchAsync(
        WebApplicationFactory<Program> api, IPAddress from, string forwardedFor)
    {
        var context = await api.Server.SendAsync(context =>
        {
            context.Connection.RemoteIpAddress = from;
            context.Request.Method = HttpMethods.Post;
            context.Request.Path = $"/cities/{CityId}/search";
            context.Request.Headers["X-Forwarded-For"] = forwardedFor;
        });
        return (HttpStatusCode)context.Response.StatusCode;
    }
}
