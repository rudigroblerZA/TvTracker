using TvTracker.UI.Models;

namespace TvTracker.UI.Services;

/// <summary>
/// What a moderator has chosen for one fact: one of the values on offer, a value typed, or nothing.
/// </summary>
public sealed class ResearchChoice
{
    /// <summary>
    /// "option", "custom" or "none".
    /// </summary>
    public string Mode { get; set; } = "none";

    public int Option { get; set; }

    /// <summary>
    /// The picked option's value, to find it again when the options change.
    /// </summary>
    public string? Value { get; set; }

    public string Custom { get; set; } = "";

    /// <summary>
    /// Picked by the moderator rather than defaulted; only these survive a reload.
    /// </summary>
    public bool Chosen { get; set; }
}

/// <summary>
/// The choice for each fact of a show being researched: what each starts as, what the moderator picks, what of it
/// survives the facts being read again, and what is sent when the research is saved.
/// </summary>
public sealed class ResearchChoices
{
    private Dictionary<string, ResearchChoice> choices = [];

    public ResearchChoice this[string key] => choices[key];

    /// <summary>
    /// Takes the facts as just read. With <paramref name="reset"/> every fact starts from its default; without, a
    /// fact the moderator chose for keeps their choice (<see cref="Keep"/>).
    /// </summary>
    public void Take(IReadOnlyList<ResearchFact> facts, bool reset)
    {
        var previous = choices;
        choices = facts.ToDictionary(f => f.Key, f => !reset && previous.TryGetValue(f.Key, out var kept) && kept.Chosen
            ? Keep(f, kept)
            : Default(f));
    }

    /// <summary>
    /// A moderator's pick after a reload (a gather or added page changes the options): the same value if it's still
    /// offered, else the default. Typed values and "leave out" stay as they were.
    /// </summary>
    private static ResearchChoice Keep(ResearchFact fact, ResearchChoice kept)
    {
        if (kept.Mode != "option")
        {
            return kept;
        }
        var index = fact.Options.Select((o, i) => (o, i)).Where(x => x.o.Value == kept.Value).Select(x => x.i).Cast<int?>().FirstOrDefault();
        return index is { } i ? new ResearchChoice { Mode = "option", Option = i, Value = kept.Value, Chosen = true } : Default(fact);
    }

    /// <summary>
    /// The saved value when there is one. Else a catalog field follows TVmaze: saving a value for one overrides TVmaze
    /// for good, so that's the moderator's choice, not a default. Else the first source's.
    /// </summary>
    private static ResearchChoice Default(ResearchFact fact)
    {
        var preferred = fact.Options.Select((o, i) => (o, i))
            .Where(x => fact.CatalogField is null || x.o.Origin == "saved")
            .OrderBy(x => x.o.Origin switch { "saved" => 0, "catalog" => 2, _ => 1 })
            .Select(x => x.i).Cast<int?>().FirstOrDefault();
        return preferred is { } index ? new ResearchChoice { Mode = "option", Option = index, Value = fact.Options[index].Value } : new ResearchChoice { Mode = "none" };
    }

    /// <summary>
    /// The moderator picks for <paramref name="fact"/>. Choosing to type starts from the first value on offer.
    /// </summary>
    public void Choose(ResearchFact fact, string mode, int option)
    {
        var choice = choices[fact.Key];
        choice.Mode = mode;
        choice.Option = option;
        choice.Chosen = true;
        if (mode == "option")
        {
            choice.Value = fact.Options[option].Value;
        }
        if (mode == "custom" && choice.Custom.Length == 0 && fact.Options.Count > 0)
        {
            choice.Custom = fact.Options[0].Value;
        }
    }

    /// <summary>
    /// What is saved: each fact with a value, a typed one without a source. A fact left out, or typed empty, isn't sent.
    /// </summary>
    public List<ResearchFactChoice> Picked(IReadOnlyList<ResearchFact> facts) =>
    [
        .. facts
            .Select(f => (Fact: f, Choice: choices[f.Key]))
            .Where(x => x.Choice.Mode != "none")
            .Select(x => x.Choice.Mode == "custom"
                ? new ResearchFactChoice(x.Fact.Key, x.Choice.Custom.Trim(), null)
                : new ResearchFactChoice(x.Fact.Key, x.Fact.Options[x.Choice.Option].Value, x.Fact.Options[x.Choice.Option].SourceId))
            .Where(f => f.Value.Length > 0)
    ];
}
