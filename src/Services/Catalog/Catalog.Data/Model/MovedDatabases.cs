namespace Catalog.Data;

/// <summary>
/// A database whose rows were brought into this one (<c>moved_databases</c>): Tracking's and Ratings', when those
/// services became part of Catalog. The row is written with the rows it stands for, so its being here says the move
/// is whole and isn't to be done again; the deploy script drops the old database once it sees it.
/// </summary>
public class MovedDatabase
{
    public required string Name { get; set; }

    public DateTime MovedAtUtc { get; set; }

    /// <summary>
    /// How many rows came across, all tables together.
    /// </summary>
    public long Rows { get; set; }
}
