using System.Xml.Linq;
using ExileLens.Application.Localization;

namespace ExileLens.Tests;

/// <summary>
/// The "Search" button next to "Open on trade": it sends the search at once and stops every pending wait (the opening
/// delay and the filter quiet period) so no scheduled search fires after it.
/// </summary>
[TestClass]
public sealed class SearchButtonTests
{
    private static readonly XNamespace Avalonia = "https://github.com/avaloniaui";
    private static readonly Lazy<string> ViewModelSource = new(() =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "App", "PriceCheckOverlayViewModel.cs.txt")));

    private static XDocument View() =>
        XDocument.Load(Path.Combine(AppContext.BaseDirectory, "Views", "PriceCheckOverlayView.axaml"));

    [TestMethod]
    public void SearchSitsNextToOpenOnTrade()
    {
        var buttons = View().Descendants(Avalonia + "Button").ToList();
        var search = buttons.Single(b => (string?)b.Attribute("Command") == "{Binding SearchCommand}");
        var trade = buttons.Single(b => (string?)b.Attribute("Command") == "{Binding OpenTradeCommand}");

        Assert.AreSame(search.Parent, trade.Parent, "both buttons share one row");
        Assert.AreEqual(Avalonia + "UniformGrid", search.Parent!.Name, "equal widths; Search fills the row when trade is hidden");
        Assert.AreEqual("1", (string?)search.Parent.Attribute("Rows"));
        Assert.IsNull(search.Attribute("IsVisible"), "Search is always offered, even for bulk items without a trade link");
        Assert.AreEqual("{Binding CanOpenTrade}", (string?)trade.Attribute("IsVisible"));
        Assert.IsTrue(search.Descendants(Avalonia + "TextBlock").Any(t => (string?)t.Attribute("Text") == "{loc:Tr price.search}"));
    }

    [TestMethod]
    public void SearchStopsPendingWaitsBeforeSending()
    {
        var source = ViewModelSource.Value;
        StringAssert.Contains(source, "private Task SearchAsync() => SearchNowAsync();");
        StringAssert.Contains(source, "private Task RefreshAsync() => SearchNowAsync();");

        var body = source[source.IndexOf("private Task SearchNowAsync()", StringComparison.Ordinal)..];
        body = body[..body.IndexOf("\n    }", StringComparison.Ordinal)];
        var stop = body.IndexOf("StopPendingSearch();", StringComparison.Ordinal);
        var run = body.IndexOf("return RunAsync();", StringComparison.Ordinal);
        Assert.IsTrue(stop >= 0 && run > stop, "the opening delay and filter quiet period are stopped before the search is sent");
        StringAssert.Contains(body, "if (IsChoosingUnique)"); // no search before a unique is picked
    }

    [TestMethod]
    public void StopPendingSearchClearsEveryWait()
    {
        var source = ViewModelSource.Value;
        var body = source[source.IndexOf("private void StopPendingSearch()", StringComparison.Ordinal)..];
        body = body[..body.IndexOf("\n    }", StringComparison.Ordinal)];
        foreach (var step in new[] { "_debounce.Stop();", "_quiet.Cancel();", "IsSearchPending = false;", "IsWaitingToSearch = false;" })
        {
            StringAssert.Contains(body, step);
        }
    }

    [TestMethod]
    public void SearchLabelIsTranslated()
    {
        foreach (var language in Localizer.Languages)
        {
            Assert.IsTrue(Localizer.Table(language.Code).TryGetValue(Texts.PriceSearch, out var text) && text.Length > 0, language.Code);
        }
    }
}
