namespace server.Features.Movies;

/// <summary>
/// Runs <see cref="SiteIdBackfill"/> from the command line, instead of the web server:
/// dotnet run --project src/server.csproj -- backfill-site-ids
/// </summary>
public static class SiteIdBackfillCommand
{
    public const string Name = "backfill-site-ids";

    /// <returns>The exit code: 0 on success, 1 if Wikidata failed.</returns>
    public static async Task<int> RunAsync(IServiceProvider services, TextWriter output)
    {
        // The app's services are normally scoped to a request, so the command makes its own scope.
        await using var scope = services.CreateAsyncScope();
        var report = await scope.ServiceProvider.GetRequiredService<SiteIdBackfill>().RunAsync(output);

        await output.WriteLineAsync(report switch
        {
            { Failed: true } =>
                $"Stopped because Wikidata failed. Checked {report.Checked} Movies and updated {report.Updated} " +
                "before that. Running the command again later is safe.",
            { Checked: 0 } => "No Movies are missing site IDs, so nothing needed checking.",
            _ => $"Done. Checked {report.Checked} Movies and updated {report.Updated}.",
        });
        return report.Failed ? 1 : 0;
    }
}
