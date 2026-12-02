namespace Catalog.SyncWorker;

public enum ImportOutcome
{
    Imported,
    AlreadyInCatalog,

    /// <summary>
    /// The provider has no show with that id.
    /// </summary>
    NotFound
}
