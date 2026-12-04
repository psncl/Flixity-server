using System.Diagnostics;
using System.Net;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.AI;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using server;
using server.Common.Api;

namespace IntegrationTests;

/// <summary>
/// What a request's trace contains. The LLM client is the real one, over a fake provider client,
/// so that the LLM middleware runs as in production.
/// </summary>
[Collection(DatabaseCollection.Name)]
public class TelemetryTracingTests(DatabaseFixture database) : IAsyncLifetime
{
    private const int CityId = 900_000_001;
    private const string Blurb = "Filmed beside the old canal lock on Quayside Street.";

    private readonly TelemetryCapture _telemetry = new();
    private readonly FakeChatClient _chat = new($$"""{"movies":[{"title":"A","year":2000,"blurb":"{{Blurb}}"}]}""");
    private readonly IMovieInfoClient _movies = Substitute.For<IMovieInfoClient>();
    private readonly IMovieSiteIdClient _siteIds = Substitute.For<IMovieSiteIdClient>();
    private ApiFactory _factory = null!;
    private WebApplicationFactory<Program> _api = null!;

    public Task InitializeAsync()
    {
        _factory = new ApiFactory(database);
        _api = _factory.WithWebHostBuilder(builder =>
        {
            _telemetry.ConfigureApi(builder);
            builder.ConfigureTestServices(services =>
            {
                services.AddKeyedSingleton<IChatClient>(ConfigureServices.LlmProviderKey, _chat);
                services.AddSingleton(_movies);
                services.AddSingleton(_siteIds);
            });
        });

        _factory.Geocoder.GetByIdAsync(default).ReturnsForAnyArgs(City(CityId));
        _movies.FindMovieAsync(default!, default).ReturnsForAnyArgs(Movie("A"));
        _siteIds.FindSiteIdsAsync(default!, default)
            .ReturnsForAnyArgs(new Dictionary<string, MovieSiteIds>());
        return Task.CompletedTask;
    }

    // Remove what the API saved, because other tests share the database.
    public async Task DisposeAsync()
    {
        await _api.DisposeAsync();
        await _factory.DisposeAsync();
        await using var db = database.CreateDbContext();
        await db.Cities.Where(city => city.GeoNamesId >= CityId).ExecuteDeleteAsync();
        await db.Movies.ExecuteDeleteAsync();
    }

    [Fact]
    public async Task SavedSearch_HasDatabaseSpansUnderTheRequest()
    {
        var client = _api.CreateClient();
        (await client.PostAsync($"/cities/{CityId}/search", null)).StatusCode.Should().Be(HttpStatusCode.OK);
        var firstRequest = await _telemetry.WaitForRequestSpanAsync($"/cities/{CityId}/search");

        var response = await client.PostAsync($"/cities/{CityId}/search", null);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        _chat.Calls.Should().Be(1, "the second search returns the saved result");
        var request = await _telemetry.WaitForSpanAsync(span => span.Kind == ActivityKind.Server &&
            span.GetTagItem("url.path") as string == $"/cities/{CityId}/search" && span != firstRequest);
        _telemetry.Spans.Where(span => span.Source.Name == "Npgsql" && span.TraceId == request.TraceId)
            .Should().NotBeEmpty()
            .And.AllSatisfy(span =>
            {
                span.Kind.Should().Be(ActivityKind.Client);
                span.ParentSpanId.Should().Be(request.SpanId);
            });
    }

    [Fact]
    public async Task LlmCall_IsRecordedWithoutContent()
    {
        var response = await _api.CreateClient().PostAsync($"/cities/{CityId}/search", null);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).Should().Contain(Blurb, "the LLM's response was used");
        var request = await _telemetry.WaitForRequestSpanAsync($"/cities/{CityId}/search");
        var llm = _telemetry.Spans.Should().ContainSingle(span => span.Source.Name == "Flixity.Llm").Subject;
        llm.TraceId.Should().Be(request.TraceId);
        llm.GetTagItem("gen_ai.provider.name").Should().Be("openai");
        llm.GetTagItem("gen_ai.request.model").Should().Be("gpt-6-luna");
        llm.GetTagItem("gen_ai.usage.input_tokens").Should().Be(321);
        llm.GetTagItem("gen_ai.usage.output_tokens").Should().Be(45);
        _chat.Prompt.Should().Contain(PromptText, "the check below would otherwise look for the wrong text");
        _telemetry.AllText(_api.Services).Should()
            .NotContain(text => text.Contains(PromptText) || text.Contains(Blurb));
    }

    /// <summary>A part of the prompt that only the prompt contains.</summary>
    private const string PromptText = "filmed on location in this city";

    private static CityInfo City(int id) => new(id, "Testville", null, "Testland", "TL");

    private static MovieInfo Movie(string title) =>
        new($"tt-{title}", title, 2000, "Director", $"Plot {title}", "https://poster.test/1.jpg");

    /// <summary>Stands in for the LLM provider's client, answering every call with the same response.</summary>
    private class FakeChatClient(string response) : IChatClient
    {
        private int _calls;

        public int Calls => _calls;

        public string Prompt { get; private set; } = "";

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _calls);
            Prompt = string.Join('\n', messages.Select(message => message.Text));
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, response))
            {
                ModelId = "gpt-6-luna",
                Usage = new UsageDetails { InputTokenCount = 321, OutputTokenCount = 45 }
            });
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        /// <summary>The middleware reads the provider and the model from here, as from a real client.</summary>
        public object? GetService(Type serviceType, object? serviceKey = null) =>
            serviceType == typeof(ChatClientMetadata) ? new ChatClientMetadata("openai", null, "gpt-6-luna") : null;

        public void Dispose()
        {
        }
    }
}
