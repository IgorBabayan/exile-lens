using System.Xml.Linq;

namespace ExileLens.Tests;

/// <summary>
/// Guards the custom scrollbar control theme. Avalonia's Track corrects drag deltas after every arrange using
/// Thumb.Bounds, which include the thumb's Margin; any margin on the thumb shifts the drag anchor on each layout
/// pass and makes dragging snap back toward the start in a loop.
/// </summary>
[TestClass]
public sealed class ScrollBarThemeTests
{
    private static readonly XNamespace Avalonia = "https://github.com/avaloniaui";

    private static readonly Lazy<XDocument> Theme = new(() =>
        XDocument.Load(Path.Combine(AppContext.BaseDirectory, "Themes", "ScrollBar.axaml")));

    private static List<XElement> Tracks() => Theme.Value.Descendants(Avalonia + "Track").ToList();

    [TestMethod]
    public void BothOrientationsDefineATrackWithAThumb()
    {
        var tracks = Tracks();

        Assert.AreEqual(2, tracks.Count);
        CollectionAssert.AreEquivalent(
            new[] { "Vertical", "Horizontal" },
            tracks.Select(t => (string?)t.Attribute("Orientation")).ToArray());
        foreach (var track in tracks)
        {
            Assert.AreEqual(1, track.Elements(Avalonia + "Thumb").Count());
        }
    }

    [TestMethod]
    public void ThumbHasNoMarginSoDragDeltasStayStable()
    {
        foreach (var thumb in Theme.Value.Descendants(Avalonia + "Thumb"))
        {
            Assert.IsNull(thumb.Attribute("Margin"), "A Thumb margin breaks Track's drag compensation (scroll snaps back while dragging).");
        }

        foreach (var setter in Theme.Value.Descendants(Avalonia + "ControlTheme")
                     .Where(t => (string?)t.Attribute("TargetType") == "Thumb")
                     .SelectMany(t => t.Descendants(Avalonia + "Setter")))
        {
            Assert.AreNotEqual("Margin", (string?)setter.Attribute("Property"));
        }
    }

    [TestMethod]
    public void EndInsetIsPaddingOnTheGutterAlongTheScrollAxis()
    {
        foreach (var track in Tracks())
        {
            var gutter = track.Parent!;
            var expected = (string?)track.Attribute("Orientation") == "Vertical" ? "0,2" : "2,0";

            Assert.AreEqual("Border", gutter.Name.LocalName);
            Assert.AreEqual(expected, (string?)gutter.Attribute("Padding"));
        }
    }

    [TestMethod]
    public void VerticalTrackKeepsFluentDirectionSoDraggingDownScrollsDown()
    {
        var vertical = Tracks().Single(t => (string?)t.Attribute("Orientation") == "Vertical");
        var horizontal = Tracks().Single(t => (string?)t.Attribute("Orientation") == "Horizontal");

        Assert.AreEqual("True", (string?)vertical.Attribute("IsDirectionReversed"));
        Assert.IsNull(horizontal.Attribute("IsDirectionReversed"));
    }
}
