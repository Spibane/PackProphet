namespace PackProphet.Services;

/// <summary>
/// The Collection page's filters, held outside the page so they survive opening a card and coming
/// back. The page is torn down on every navigation; without this the list it returned to was a
/// different list, and the scroll position recorded against it pointed at the wrong card.
/// </summary>
public sealed class CollectionFilters
{
    public string Search { get; set; } = "";
    public string Own { get; set; } = "all";
    public HashSet<int> Rarities { get; } = [];
    public HashSet<string> Types { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>A pack belongs to one set, so it is kept only alongside that set.</summary>
    public string Pack { get; set; } = "";
    public string PackSet { get; set; } = "";
}
