using System.Xml.Linq;
using ExileLens.App.ViewModels;

namespace ExileLens.Tests;

/// <summary>
/// Guards the expandable "Settings" sidebar entry: every settings group has a sidebar row, each row finds its panel
/// on the Settings page by name, and expanding/collapsing edits the flat navigation list in place.
/// </summary>
[TestClass]
public sealed class SettingsNavigationTests
{
    private static readonly XNamespace Avalonia = "https://github.com/avaloniaui";
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

    private static readonly Lazy<XDocument> SettingsView = new(() => Load("SettingsView.axaml"));
    private static readonly Lazy<XDocument> MainWindow = new(() => Load("MainWindow.axaml"));

    private static XDocument Load(string name) => XDocument.Load(Path.Combine(AppContext.BaseDirectory, "Views", name));

    private static XElement Named(XDocument doc, string name) =>
        doc.Descendants().Single(e => (string?)e.Attribute(Xaml + "Name") == name);

    private static List<XElement> PagePanels() =>
        Named(SettingsView.Value, "SectionsHost").Elements(Avalonia + "Border")
            .Where(b => ((string?)b.Attribute("Classes"))?.Split(' ').Contains("panel") == true)
            .ToList();

    // ---------- Section catalog ----------

    [TestMethod]
    public void SectionKeysAndTitlesAreUniqueAndNonEmpty()
    {
        var all = SettingsSections.All;

        Assert.AreEqual(10, all.Count);
        Assert.AreEqual(all.Count, all.Select(s => s.Key).Distinct(StringComparer.Ordinal).Count());
        Assert.AreEqual(all.Count, all.Select(s => s.Title).Distinct(StringComparer.Ordinal).Count());
        foreach (var section in all)
        {
            Assert.IsFalse(string.IsNullOrWhiteSpace(section.Key));
            Assert.IsFalse(string.IsNullOrWhiteSpace(section.Title));
            Assert.IsFalse(section.Key.Contains(' ', StringComparison.Ordinal), "keys become x:Name values");
        }
    }

    [TestMethod]
    public void ElementNameIsPrefixedKey()
    {
        Assert.AreEqual("SectionGeneral", SettingsSections.General.ElementName);
        Assert.AreEqual("SectionMapModifiers", SettingsSections.MapModifiers.ElementName);
    }

    [TestMethod]
    public void UpdatesSectionIsListedForTheTrayShortcut()
    {
        CollectionAssert.Contains(SettingsSections.All.ToArray(), SettingsSections.Updates);
    }

    // ---------- Settings page markup ----------

    [TestMethod]
    public void EveryPagePanelHasASectionInPageOrder()
    {
        var names = PagePanels().Select(p => (string?)p.Attribute(Xaml + "Name")).ToArray();

        CollectionAssert.AreEqual(SettingsSections.All.Select(s => s.ElementName).ToArray(), names);
    }

    [TestMethod]
    public void SectionTitlesMatchPanelHeadings()
    {
        foreach (var section in SettingsSections.All)
        {
            var heading = Named(SettingsView.Value, section.ElementName).Descendants(Avalonia + "TextBlock")
                .First(t => (string?)t.Attribute("Classes") == "subtitle");

            Assert.AreEqual(section.Title, (string?)heading.Attribute("Text"), section.Key);
        }
    }

    [TestMethod]
    public void SectionsSitDirectlyInTheScrolledHost()
    {
        // The view computes a section's position as host offset + its own Bounds.Top, which needs direct children.
        var host = Named(SettingsView.Value, "SectionsHost");

        Assert.AreEqual("ScrollViewer", host.Parent!.Name.LocalName);
        Assert.AreEqual("Scroller", (string?)host.Parent.Attribute(Xaml + "Name"));
    }

    // ---------- Sidebar markup ----------

    [TestMethod]
    public void SidebarRowsExpandThroughAToggleBoundToIsExpanded()
    {
        var nav = Named(MainWindow.Value, "NavList");
        var toggle = nav.Descendants(Avalonia + "ToggleButton").Single();

        Assert.AreEqual("{Binding Selected}", (string?)nav.Attribute("SelectedItem"));
        Assert.AreEqual("{Binding IsExpanded}", (string?)toggle.Attribute("IsChecked"));
        Assert.AreEqual("{Binding HasChildren}", (string?)toggle.Attribute("IsVisible"));
    }

    // ---------- Scroll offset ----------

    [TestMethod]
    public void ScrollOffsetPutsSectionBelowInset()
    {
        Assert.AreEqual(372, SettingsSections.ScrollOffset(sectionTop: 400, extent: 3000, viewport: 700, inset: 28));
    }

    [TestMethod]
    public void ScrollOffsetClampsToTop()
    {
        Assert.AreEqual(0, SettingsSections.ScrollOffset(sectionTop: 20, extent: 3000, viewport: 700, inset: 28));
    }

    [TestMethod]
    public void ScrollOffsetClampsToBottomForLastSections()
    {
        Assert.AreEqual(2300, SettingsSections.ScrollOffset(sectionTop: 2900, extent: 3000, viewport: 700, inset: 28));
    }

    [TestMethod]
    public void ScrollOffsetIsZeroWhenPageFitsViewport()
    {
        Assert.AreEqual(0, SettingsSections.ScrollOffset(sectionTop: 300, extent: 500, viewport: 700));
    }

    // ---------- Section request ----------

    [TestMethod]
    public void SectionRequestKeepsLatestUntilTaken()
    {
        var request = new SectionRequest();
        var raised = 0;
        request.Requested += (_, _) => raised++;

        request.Request(SettingsSections.Trade);
        request.Request(SettingsSections.Chat);

        Assert.AreEqual(2, raised);
        Assert.AreSame(SettingsSections.Chat, request.Pending);
        Assert.AreSame(SettingsSections.Chat, request.Take());
        Assert.IsNull(request.Pending);
        Assert.IsNull(request.Take());
    }

    [TestMethod]
    public void SectionRequestSurvivesWithoutListeners()
    {
        // A jump requested before the page view exists is applied once the view subscribes.
        var request = new SectionRequest();
        request.Request(SettingsSections.Updates);

        Assert.AreSame(SettingsSections.Updates, request.Pending);
    }

    // ---------- Expand / collapse ----------

    private static (List<string> Items, string Parent, string[] Children) NavList()
    {
        var parent = "Settings";
        return (["Overview", "History", parent, "After"], parent, ["A", "B", "C"]);
    }

    [TestMethod]
    public void InsertChildrenPlacesThemRightAfterParentInOrder()
    {
        var (items, parent, children) = NavList();

        Assert.IsTrue(NavigationList.InsertChildren(items, parent, children));
        CollectionAssert.AreEqual(new[] { "Overview", "History", "Settings", "A", "B", "C", "After" }, items);
    }

    [TestMethod]
    public void InsertChildrenTwiceIsANoOp()
    {
        var (items, parent, children) = NavList();
        NavigationList.InsertChildren(items, parent, children);

        Assert.IsFalse(NavigationList.InsertChildren(items, parent, children));
        Assert.AreEqual(7, items.Count);
    }

    [TestMethod]
    public void RemoveChildrenRestoresOriginalList()
    {
        var (items, parent, children) = NavList();
        var original = items.ToArray();
        NavigationList.InsertChildren(items, parent, children);

        Assert.IsTrue(NavigationList.RemoveChildren(items, parent, children));
        CollectionAssert.AreEqual(original, items);
    }

    [TestMethod]
    public void RemoveChildrenWhenHiddenIsANoOp()
    {
        var (items, parent, children) = NavList();
        var original = items.ToArray();

        Assert.IsFalse(NavigationList.RemoveChildren(items, parent, children));
        CollectionAssert.AreEqual(original, items);
    }

    [TestMethod]
    public void ParentAtEndOfListExpandsAndCollapses()
    {
        List<string> items = ["Overview", "Settings"];
        string[] children = ["A", "B"];

        Assert.IsTrue(NavigationList.InsertChildren(items, "Settings", children));
        CollectionAssert.AreEqual(new[] { "Overview", "Settings", "A", "B" }, items);
        Assert.IsTrue(NavigationList.RemoveChildren(items, "Settings", children));
        CollectionAssert.AreEqual(new[] { "Overview", "Settings" }, items);
    }

    [TestMethod]
    public void MissingParentOrNoChildrenChangesNothing()
    {
        var (items, _, children) = NavList();
        var original = items.ToArray();

        Assert.IsFalse(NavigationList.InsertChildren(items, "Unknown", children));
        Assert.IsFalse(NavigationList.InsertChildren(items, "Settings", Array.Empty<string>()));
        Assert.IsFalse(NavigationList.RemoveChildren(items, "Unknown", children));
        CollectionAssert.AreEqual(original, items);
    }

    // ---------- Static captions ----------

    [TestMethod]
    public void MarketProviderCaptionIsStaticNotBound()
    {
        var caption = SettingsView.Value.Descendants(Avalonia + "TextBlock")
            .Single(t => ((string?)t.Attribute("Text"))?.Contains("MarketProvider", StringComparison.Ordinal) == true);

        Assert.AreEqual("{x:Static vm:SettingsViewModel.MarketProvider}", (string?)caption.Attribute("Text"),
            "a fixed caption needs no binding");
    }
}
