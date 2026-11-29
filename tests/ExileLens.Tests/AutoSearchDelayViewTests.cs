using System.Globalization;
using System.Xml.Linq;
using ExileLens.Application.Settings;

namespace ExileLens.Tests;

/// <summary>The opening delay of the first trade search: shown in the overlay and configurable in Settings.</summary>
[TestClass]
public sealed class AutoSearchDelayViewTests
{
    private static readonly XNamespace Avalonia = "https://github.com/avaloniaui";

    [TestMethod]
    public void OverlayShowsThePlaceholderWhileWaitingToSearch()
    {
        var view = Load("PriceCheckOverlayView.axaml");

        var placeholder = view.Descendants(Avalonia + "StackPanel")
            .Single(p => (string?)p.Attribute("IsVisible") == "{Binding ShowsPricePlaceholder}");
        Assert.IsTrue(placeholder.Elements(Avalonia + "TextBlock")
                .Any(t => (string?)t.Attribute("IsVisible") == "{Binding IsWaitingToSearch}"),
            "the wait is explained under the placeholder");

        Assert.AreEqual(1, view.Descendants(Avalonia + "StackPanel")
            .Count(p => (string?)p.Attribute("IsVisible") == "{Binding !ShowsPricePlaceholder}"), "the result hides meanwhile");
        Assert.IsFalse(view.Descendants().Any(e => (string?)e.Attribute("IsVisible") is "{Binding IsLoading}" or "{Binding !IsLoading}"),
            "the price card follows the placeholder flag, not the loading flag alone");
    }

    [TestMethod]
    public void SettingsOfferTheDelayWithinItsBounds()
    {
        var view = Load("SettingsView.axaml");

        var box = view.Descendants(Avalonia + "NumericUpDown")
            .Single(n => (string?)n.Attribute("Value") == "{Binding AutoSearchDelaySeconds}");
        Assert.AreEqual("0", (string?)box.Attribute("Minimum"), "0 searches at once");
        Assert.AreEqual(TradeSettings.MaxAutoSearchDelaySeconds.ToString(CultureInfo.InvariantCulture), (string?)box.Attribute("Maximum"));
        Assert.AreEqual("{Binding AutoSearch}", (string?)box.Parent?.Attribute("IsEnabled"), "only meaningful with auto search on");
    }

    private static XDocument Load(string file) =>
        XDocument.Load(Path.Combine(AppContext.BaseDirectory, "Views", file));
}
