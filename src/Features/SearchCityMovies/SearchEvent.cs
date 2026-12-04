namespace server.Features.Movies;

/// <summary>
/// The search event: what one City search request came to, recorded once when it ends.
/// Its placeholders become fields that can be queried in the telemetry viewer.
/// </summary>
public partial class SearchEvent(int geoNamesId)
{
    public const string Saved = "saved";
    public const string Cached = "cached";
    public const string Partial = "partial";
    public const string Empty = "empty";
    public const string CityNotFound = "city-not-found";
    public const string RateLimited = "rate-limited";
    public const string Unavailable = "unavailable";
    public const string Error = "error";
    public const string Cancelled = "cancelled";

    /// <summary>Set by each way a search can end. Left unset, an exception ended the search.</summary>
    public string Outcome { get; set; } = Error;

    /// <summary>True once this search asked the LLM, even if the LLM then failed.</summary>
    public bool LlmAsked { get; set; }

    /// <summary>Null until the LLM answers, so that an LLM failure isn't mistaken for "no Movies".</summary>
    public int? MoviesSuggested { get; set; }

    public int MoviesSaved { get; set; }

    public void Log(ILogger logger, LlmOptions llm, TimeSpan duration)
    {
        var durationMs = (long)duration.TotalMilliseconds;
        if (MoviesSuggested is { } suggested)
            LogWithLlm(logger, geoNamesId, Outcome, durationMs, llm.Provider, llm.Model, suggested, MoviesSaved);
        else if (LlmAsked)
            LogWithoutLlmAnswer(logger, geoNamesId, Outcome, durationMs, llm.Provider, llm.Model);
        else
            LogWithoutLlm(logger, geoNamesId, Outcome, durationMs);
    }

    /// <summary>The outcome of a search that saved nothing.</summary>
    public static string OutcomeOf(UnsavedOutcome outcome) => outcome switch
    {
        { Partial: not null } => Partial,
        { StatusCode: StatusCodes.Status404NotFound } => CityNotFound,
        { StatusCode: StatusCodes.Status503ServiceUnavailable } => Unavailable,
        _ => Error
    };

    // Three templates, so that a search has only the fields that apply to it, rather than empty ones: none for the
    // LLM if it wasn't asked, and no counts if it didn't answer.
    // They share one event name on purpose: all are the search event, so filtering by the name finds every one.
    // SYSLIB1025 warns about a shared name because it is usually a copy-paste mistake.
#pragma warning disable SYSLIB1025

    [LoggerMessage(EventName = "CitySearch", Level = LogLevel.Information,
        Message = "City search for {GeoNamesId} ended {Outcome} in {DurationMs} ms")]
    private static partial void LogWithoutLlm(ILogger logger, int geoNamesId, string outcome, long durationMs);

    [LoggerMessage(EventName = "CitySearch", Level = LogLevel.Information,
        Message = "City search for {GeoNamesId} ended {Outcome} in {DurationMs} ms. " +
                  "{LlmProvider} {LlmModel} did not answer")]
    private static partial void LogWithoutLlmAnswer(ILogger logger, int geoNamesId, string outcome, long durationMs,
        string llmProvider, string llmModel);

    [LoggerMessage(EventName = "CitySearch", Level = LogLevel.Information,
        Message = "City search for {GeoNamesId} ended {Outcome} in {DurationMs} ms. " +
                  "{LlmProvider} {LlmModel} suggested {MoviesSuggested} Movies, {MoviesSaved} saved")]
    private static partial void LogWithLlm(ILogger logger, int geoNamesId, string outcome, long durationMs,
        string llmProvider, string llmModel, int moviesSuggested, int moviesSaved);

#pragma warning restore SYSLIB1025
}
