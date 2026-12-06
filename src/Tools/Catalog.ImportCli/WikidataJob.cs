namespace Catalog.ImportCli;

/// <summary>
/// The jobs `tvtracker-import wikidata` runs, both in the sync worker. The names are the service's own.
/// </summary>
public static class WikidataJob
{
    public const string Atlas = "atlas";
    public const string Fill = "fill";

    public static readonly string[] Names = [Atlas, Fill];

    public const string SyncJobsPath = "api/v1/wikidata/jobs";

    public static string RunPath(string name) => $"{SyncJobsPath}/{name}/run";
}
