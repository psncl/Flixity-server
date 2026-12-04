using System.ClientModel;
using System.ClientModel.Primitives;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using Microsoft.OpenTelemetry;
using OpenAI;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using server.Common.Database;
using server.Common.Telemetry;
using server.Features.Cities;
using server.Features.Movies;

namespace server;

public static class ConfigureServices
{
    /// <summary>The name of Npgsql's trace source and of its meter.</summary>
    private const string NpgsqlTelemetry = "Npgsql";

    /// <summary>The name of the trace source and meter that record LLM calls.</summary>
    private const string LlmTelemetry = "Flixity.Llm";

    /// <summary>
    /// The key of the LLM provider's own <see cref="IChatClient"/>. The app uses the unkeyed one,
    /// which wraps it in middleware. Tests can replace this one and keep the middleware.
    /// </summary>
    public const string LlmProviderKey = "LlmProvider";

    extension(WebApplicationBuilder builder)
    {
        public void AddServices()
        {
            builder.AddTelemetry();
            builder.AddDatabase();
            builder.AddGeocoder();
            builder.AddOmdbClient();
            builder.AddWikidataClient();
            builder.AddLlmClient();
            builder.AddCityMovieSearch();
            builder.Services.AddScoped<SiteIdBackfill>();
        }

        private void AddCityMovieSearch()
        {
            builder.Services.AddScoped<CityMovieStore>();
            builder.Services.AddScoped<CityMovieFinder>();
            // Shared by all requests
            builder.Services.AddSingleton<CitySearchLocks>();
            builder.Services.AddSingleton(TimeProvider.System);
            builder.Services.AddSingleton<UncachedSearchLimiter>();
        }

        /// <summary>
        /// Traces incoming requests, outbound HTTP calls, database calls and LLM calls, and exports them
        /// with the logs.
        /// </summary>
        private void AddTelemetry()
        {
            var exporters = TelemetryExporters.Select(builder.Configuration);
            builder.UseMicrosoftOpenTelemetry(options => options.Exporters = exporters);

            // Npgsql reports database calls, including EF Core's, only to listeners that ask for its source.
            builder.Services.ConfigureOpenTelemetryTracerProvider(tracing =>
                tracing.AddSource(NpgsqlTelemetry, LlmTelemetry));
            builder.Services.ConfigureOpenTelemetryMeterProvider(metrics =>
                metrics.AddMeter(NpgsqlTelemetry, LlmTelemetry));
        }

        private void AddGeocoder()
        {
            builder.Services.AddHttpClient<ICityGeocoder, CityGeocoderOpenMeteo>(client =>
            {
                client.BaseAddress = new Uri("https://geocoding-api.open-meteo.com/");
                client.Timeout = TimeSpan.FromSeconds(5);
            });
        }

        private void AddDatabase()
        {
            builder.Services.AddDbContext<AppDbContext>((services, options) =>
            {
                var connectionString = services.GetRequiredService<IConfiguration>().GetConnectionString("Database")
                                       ?? throw new InvalidOperationException(
                                           "Connection string 'Database' is missing. See README.md.");

                // The production database allows few connections, so keep the pool small by default.
                // The last value wins, so the connection string can still override it.
                options.UseNpgsql($"Maximum Pool Size=10;{connectionString}");
            });
        }

        private void AddOmdbClient()
        {
            builder.Services.AddOptions<OmdbOptions>().Configure<IConfiguration>((options, configuration) =>
                options.ApiKey = configuration["OMDB_API_KEY"] ?? "");

            builder.Services.AddHttpClient<IMovieInfoClient, MovieInfoOmdbApiClient>(client =>
            {
                client.BaseAddress = new Uri("https://www.omdbapi.com/");
                client.Timeout = TimeSpan.FromSeconds(5);
            });
        }

        private void AddWikidataClient()
        {
            builder.Services.AddOptions<WikidataOptions>()
                .BindConfiguration("Wikidata")
                // Wikidata blocks requests without a descriptive User-Agent.
                .Validate(options => !string.IsNullOrWhiteSpace(options.UserAgent), "Wikidata:UserAgent is missing.")
                .ValidateOnStart();

            builder.Services.AddHttpClient<IMovieSiteIdClient, MovieSiteIdWikidataClient>(client =>
            {
                client.BaseAddress = new Uri("https://query.wikidata.org/");
                // MovieSiteIdWikidataClient does the retry and the timeout for each attempt.
                client.Timeout = Timeout.InfiniteTimeSpan;
            });
        }

        private void AddLlmClient()
        {
            builder.Services.AddOptions<LlmOptions>()
                .BindConfiguration("Llm")
                .Validate(options => options.Provider == LlmOptions.OpenAi,
                    $"Llm:Provider is not supported. Supported providers: {LlmOptions.OpenAi}.")
                .Validate(options => options.Model != "", "Llm:Model is missing.")
                .ValidateOnStart();

            // To add a provider, choose its IChatClient here by options.Provider.
            // One client is shared, because each one can own network connections.
            builder.Services.AddKeyedSingleton<IChatClient>(LlmProviderKey, (services, _) =>
            {
                var options = services.GetRequiredService<IOptions<LlmOptions>>().Value;
                var apiKey = services.GetRequiredService<IConfiguration>()["OPENAI_API_KEY"];
                if (string.IsNullOrEmpty(apiKey))
                    throw new InvalidOperationException("OPENAI_API_KEY is missing. See README.md.");

                var clientOptions = new OpenAIClientOptions
                {
                    // MovieInfoLlmClient does the retries and the timeout.
                    RetryPolicy = new ClientRetryPolicy(maxRetries: 0),
                    NetworkTimeout = Timeout.InfiniteTimeSpan
                };
                return new OpenAIClient(new ApiKeyCredential(apiKey), clientOptions)
                    .GetChatClient(options.Model)
                    .AsIChatClient();
            });

            // Records the provider, the model and the token counts of each call. Sensitive data, the prompt
            // and the response, stays off: set here, because an environment variable can change the default.
            builder.Services.AddChatClient(services => services.GetRequiredKeyedService<IChatClient>(LlmProviderKey))
                .UseOpenTelemetry(sourceName: LlmTelemetry, configure: telemetry => telemetry.EnableSensitiveData = false);

            // Created when first used, so that cached searches work without an API key.
            builder.Services.AddSingleton(services =>
                new Lazy<IChatClient>(services.GetRequiredService<IChatClient>));
            builder.Services.AddSingleton<IMovieInfoLlmClient, MovieInfoLlmClient>();
        }
    }
}
