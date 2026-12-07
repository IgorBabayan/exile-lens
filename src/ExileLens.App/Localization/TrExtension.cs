using ExileLens.Application.Localization;

namespace ExileLens.App.Localization;

/// <summary>
/// <c>{loc:Tr price.title}</c>: the UI string for a key in the language chosen at start-up. Resolved once when the view
/// is loaded (a plain string, no binding), which is why a language change applies after a restart.
/// </summary>
public sealed class TrExtension
{
    public TrExtension()
    {
    }

    public TrExtension(string key)
    {
        Key = key;
    }

    public string Key { get; set; } = string.Empty;

    public string ProvideValue(IServiceProvider serviceProvider) => Loc.T(Key);
}
