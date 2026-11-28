namespace ExileLens.Core.Trade;

/// <summary>Account links of the official Path of Exile site (shared by both games).</summary>
public static class TradeAccounts
{
    public const string ProfileBaseUrl = "https://www.pathofexile.com/account/view-profile/";

    /// <summary>
    /// Profile page of a trade seller: "Name#1234" becomes ".../view-profile/Name-1234", the site's URL form of the
    /// account discriminator. Null for a missing or blank name.
    /// </summary>
    public static string? ProfileUrl(string? accountName)
    {
        if (string.IsNullOrWhiteSpace(accountName))
        {
            return null;
        }

        return ProfileBaseUrl + Uri.EscapeDataString(accountName.Trim().Replace('#', '-'));
    }
}
