namespace ExileLens.Core.Items;

/// <summary>Reference site the wiki lookup shortcut opens.</summary>
public enum ItemReferenceSite
{
    /// <summary>Community wiki: poewiki.net (PoE 1), poe2wiki.net (PoE 2).</summary>
    Wiki = 0,

    /// <summary>Game data browser: poedb.tw (PoE 1), poe2db.tw (PoE 2).</summary>
    PoeDb = 1,
}

/// <summary>Builds the reference page URL of a copied item: the unique's own page, otherwise its base type's.</summary>
public static class ItemReference
{
    private const string Poe1Wiki = "https://www.poewiki.net/wiki/";
    private const string Poe2Wiki = "https://www.poe2wiki.net/wiki/";
    private const string Poe1Db = "https://poedb.tw/us/";
    private const string Poe2Db = "https://poe2db.tw/us/";

    /// <summary>
    /// Name the reference sites file the item under: an identified unique's name (a Foulborn copy under the plain unique),
    /// otherwise the base type (rares and magic items have random names; an unidentified unique shows only its base).
    /// Null when the item has no usable name.
    /// </summary>
    public static string? PageName(ParsedItem item)
    {
        var name = item.Rarity == ItemRarity.Unique ? item.TradeName ?? item.Name ?? item.BaseType : item.BaseType;
        name = name?.Trim();
        return string.IsNullOrEmpty(name) ? null : name;
    }

    /// <summary>Page of the item on the chosen site for its game; null when the item has no usable name.</summary>
    public static string? Url(GameId game, ParsedItem item, ItemReferenceSite site)
    {
        if (PageName(item) is not { } name)
        {
            return null;
        }

        return site switch
        {
            // MediaWiki titles: spaces as underscores, everything else percent-encoded (apostrophes resolve as %27).
            ItemReferenceSite.Wiki => (game == GameId.Poe2 ? Poe2Wiki : Poe1Wiki) + Uri.EscapeDataString(name.Replace(' ', '_')),

            // poedb slugs drop apostrophes ("Kaom's Heart" → "Kaoms_Heart").
            _ => (game == GameId.Poe2 ? Poe2Db : Poe1Db)
                 + Uri.EscapeDataString(name.Replace("'", string.Empty, StringComparison.Ordinal).Replace(' ', '_')),
        };
    }
}
