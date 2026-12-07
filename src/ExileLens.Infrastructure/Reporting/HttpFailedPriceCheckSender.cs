using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;
using ExileLens.Application.Reporting;

namespace ExileLens.Infrastructure.Reporting;

/// <summary>
/// Posts a failed price check as one flat JSON object. Flat string fields work with form-to-email services such as
/// FormSubmit (whose "_subject" / "_template" / "_captcha" keys format the mail) and with any custom endpoint.
/// </summary>
public sealed class HttpFailedPriceCheckSender(HttpClient http) : IFailedPriceCheckSender
{
    private static readonly string AppVersion =
        typeof(HttpFailedPriceCheckSender).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? "unknown";

    public async Task SendAsync(Uri endpoint, FailedPriceCheckReport report, CancellationToken cancellationToken)
    {
        using var content = new StringContent(BuildPayload(report).ToJsonString(), Encoding.UTF8, "application/json");
        using var response = await http.PostAsync(endpoint, content, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
    }

    internal static JsonObject BuildPayload(FailedPriceCheckReport report) => new()
    {
        ["_subject"] = $"Exile Lens: {Describe(report.Reason)} - {report.ItemName}",
        ["_template"] = "table",
        ["_captcha"] = "false",
        ["reason"] = Describe(report.Reason),
        ["game"] = report.Game.ToString(),
        ["league"] = report.League,
        ["item"] = report.ItemName,
        ["error"] = report.Error ?? string.Empty,
        ["matchingListings"] = report.MatchingListings.ToString(CultureInfo.InvariantCulture),
        ["enabledFilters"] = report.EnabledFilters.ToString(CultureInfo.InvariantCulture),
        ["appVersion"] = AppVersion,
        ["occurredAt"] = report.OccurredAt.ToString("u", CultureInfo.InvariantCulture),
        ["itemText"] = report.ItemText,
    };

    internal static string Describe(FailedPriceCheckReason reason) => reason switch
    {
        FailedPriceCheckReason.MarketUnavailable => "market data unavailable",
        FailedPriceCheckReason.NoListings => "no listings found",
        _ => reason.ToString(),
    };
}
