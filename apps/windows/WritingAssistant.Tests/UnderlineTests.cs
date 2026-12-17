using System.Drawing;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using WritingAssistant.Badge;
using WritingAssistant.Focus;

namespace WritingAssistant.Tests;

[TestClass]
public sealed class UnderlineTests
{
    [TestMethod]
    public void ReusedClipBufferDropsPreviousMarksAndRechecksMonitorEdges()
    {
        Rectangle viewport = new(0, 0, 120, 60);
        UnderlineRectangle[] glyphs = [new(new(0, 3, "teh"), new(30, 8, 30, 16))];
        List<UnderlineRectangle> buffer = [];
        UnderlineLayout.ClipInto(glyphs, viewport, viewport, [viewport], buffer);
        Assert.AreEqual(30, buffer.Single().Bounds.Width);
        UnderlineLayout.ClipInto(glyphs, viewport, viewport, [new(0, 0, 40, 60)], buffer);
        Assert.AreEqual(10, buffer.Single().Bounds.Width);
        UnderlineLayout.ClipInto([], viewport, viewport, [viewport], buffer);
        Assert.IsEmpty(buffer);
    }

    [TestMethod]
    public void Utf16EndpointsMatchTheFullPrefixWhenProviderUsesUnicodeScalars()
    {
        const string paragraph = "😀 We was ready. We was ready.";
        string[] units = paragraph.EnumerateRunes().Select(rune => rune.ToString()).ToArray();
        int second = paragraph.LastIndexOf("was", StringComparison.Ordinal);
        Assert.AreEqual(second - 1, UnderlineRanges.FindCharacterUnits(paragraph[..second], Read));
        Assert.AreEqual(second + 2, UnderlineRanges.FindCharacterUnits(paragraph[..(second + 3)], Read));
        Assert.AreEqual(-1, UnderlineRanges.FindCharacterUnits("😀 I was", Read));

        string Read(int count) => string.Concat(units.Take(count));
    }

    [TestMethod]
    public void VirtualStopsPreserveTheExactRepeatedOccurrenceAndLiveRange()
    {
        const string text = "We was ready. We was ready.";
        int second = text.LastIndexOf("was", StringComparison.Ordinal);
        foreach (int stops in new[] { 1, 2, 7, 16 })
        {
            int last = -1;
            int calls = 0;
            string Read(int count)
            {
                last = count;
                calls++;
                return text[..Math.Clamp(count - stops, 0, text.Length)];
            }
            foreach (int endpoint in new[] { second, second + 3 })
            {
                calls = 0;
                Assert.AreEqual(endpoint + stops, UnderlineRanges.FindCharacterUnits(text[..endpoint], Read));
                Assert.AreEqual(endpoint + stops, last);
                Assert.IsLessThanOrEqualTo(6, calls);
            }
        }
    }

    [TestMethod]
    public void VirtualStopSearchRejectsTruncationAndChangedTextWithoutUnboundedProbes()
    {
        int calls = 0;
        Assert.AreEqual(-1, UnderlineRanges.FindCharacterUnits("We was ready.", _ => { calls++; return "We"; }));
        Assert.IsLessThanOrEqualTo(6, calls);
        calls = 0;
        Assert.AreEqual(-1, UnderlineRanges.FindCharacterUnits("We was ready.", _ => { calls++; return "It"; }));
        Assert.AreEqual(1, calls);
        Assert.AreEqual(-1, UnderlineRanges.FindCharacterUnits("We was ready.", count =>
            count == 13 ? "We was" : "It was ready."));
        Assert.AreEqual(-1, UnderlineRanges.FindCharacterUnits("We was ready.", _ => null));
    }

    [TestMethod]
    public void WrappedRangesKeepBothVisibleRowsAndHideTheScrolledOutRow()
    {
        Rectangle[] glyphs = [new(110, 100, 40, 20), new(115, 125, 30, 20)];
        var field = new Rectangle(100, 95, 160, 100);
        var display = new Rectangle(0, 0, 1024, 768);
        CollectionAssert.AreEqual(new[] { new Rectangle(110, 117, 40, 5), new Rectangle(115, 142, 30, 5) },
            Clip(glyphs, field, display, [display]));
        var visible = new Rectangle(100, 130, 160, 100);
        CollectionAssert.AreEqual(new[] { new Rectangle(115, 142, 30, 5) },
            Clip(glyphs, visible, display, [display]));
        Assert.IsEmpty(Clip(glyphs, new(100, 160, 160, 100), display, [display]));
        Assert.IsEmpty(Clip(glyphs, new(100, 80, 160, 30), display, [display]));
        Assert.IsEmpty(Clip([], field, display, [display]));
    }

    [TestMethod]
    public void ZoomedPixelsStayAlignedAcrossDisplayOriginsAndTheirSeam()
    {
        var primary = new Rectangle(0, 0, 1600, 900);
        var secondary = new Rectangle(-1200, -100, 1200, 800);
        Rectangle[] displays = [primary, secondary];
        var viewport = new Rectangle(-1100, 100, 2600, 500);
        Rectangle[] original = Clip([new(150, 150, 50, 21)], viewport, viewport, displays);
        Rectangle[] moved = Clip([new(-800, 150, 75, 33)], viewport, viewport, displays);
        Rectangle[] seam = Clip([new(-15, 150, 38, 28)], viewport, viewport, displays);
        CollectionAssert.AreEqual(new[] { new Rectangle(150, 168, 50, 6) }, original);
        CollectionAssert.AreEqual(new[] { new Rectangle(-800, 178, 75, 9) }, moved);
        CollectionAssert.AreEqual(new[] { new Rectangle(0, 174, 23, 7), new Rectangle(-15, 174, 15, 7) }, seam);
    }

    [TestMethod]
    public void HoverKeepsRepeatedOccurrencesAndWrappedRowsDistinct()
    {
        var first = new UnderlineSpan(3, 6, "was");
        var second = new UnderlineSpan(17, 20, "was");
        var area = new Rectangle(0, 0, 240, 100);
        var strips = UnderlineLayout.Clip([new(first, new(10, 10, 25, 20)), new(second, new(60, 10, 14, 20)),
            new(second, new(10, 35, 11, 20))], area, area, [area]);
        var targets = UnderlineLayout.Unambiguous(strips);

        Assert.AreEqual(new UnderlineRectangle(first, new(10, 27, 25, 5)), UnderlineLayout.Hit(targets, new(15, 28)));
        Assert.AreEqual(new UnderlineRectangle(second, new(60, 27, 14, 5)), UnderlineLayout.Hit(targets, new(62, 28)));
        Assert.AreEqual(new UnderlineRectangle(second, new(10, 52, 11, 5)), UnderlineLayout.Hit(targets, new(16, 53)));
        Assert.IsNull(UnderlineLayout.Hit(targets, new(48, 28)));
        Assert.IsNull(UnderlineLayout.Hit(targets, new(15, 22)));
    }

    [TestMethod]
    public void CaretUsesTheExactOccurrenceAndKeepsAdjacentIssuesDistinct()
    {
        var first = new UnderlineRectangle(new(3, 6, "was"), new(10, 20, 20, 3));
        var second = new UnderlineRectangle(new(17, 20, "was"), new(50, 21, 25, 3));
        var adjacent = new UnderlineRectangle(new(20, 21, ","), new(75, 21, 4, 3));
        UnderlineRectangle[] strips = [first, second, adjacent];

        Assert.AreEqual(first, UnderlineLayout.AtCaret(strips, 6));
        Assert.AreEqual(second, UnderlineLayout.AtCaret(strips, 18));
        Assert.AreEqual(adjacent, UnderlineLayout.AtCaret(strips, 20));
        Assert.IsNull(UnderlineLayout.AtCaret(strips, 7));
        var overlap = new UnderlineRectangle(new(17, 22, "was,a"), new(10, 46, 30, 3));
        Assert.IsNull(UnderlineLayout.AtCaret([second, overlap], 18));
    }

    [TestMethod]
    public void HoverStopsAtEachDisplayAndHostEdgeEvenWhenTheInkDoesNotMove()
    {
        var word = new UnderlineSpan(0, 3, "teh");
        Rectangle field = new(-90, -60, 180, 180);
        Rectangle[] work = [new(-300, -90, 300, 250), new(0, 10, 300, 250)];
        foreach (int height in new[] { 16, 20, 24, 28, 32, 40, 48 })
        {
            var glyph = new Rectangle(-30, 22 - height, 60, height);
            var geometry = new UnderlineGeometry(new(new(11, 12), "draft"), 1, field, [new(word, glyph)]);
            var marks = UnderlineLayout.Clip(geometry.TextRects, field, field, work);
            Assert.HasCount(2, marks);
            var hover = UnderlineLayout.HoverAreas(marks, geometry, field, work);
            Assert.AreEqual(word, UnderlineLayout.Hit(hover, new(-1, glyph.Top))?.Span);
            Assert.IsNull(UnderlineLayout.Hit(hover, new(1, 9)));
            Assert.AreEqual(word, UnderlineLayout.Hit(hover, new(1, 10))?.Span);
            Rectangle host = new(-90, 12, 180, 100);
            CollectionAssert.AreEqual(marks, UnderlineLayout.Clip(geometry.TextRects, field, host, work));
            var clipped = UnderlineLayout.HoverAreas(marks, geometry, host, work);
            Assert.IsNull(UnderlineLayout.Hit(clipped, new(-1, 11)));
            Assert.AreEqual(word, UnderlineLayout.Hit(clipped, new(-1, 12))?.Span);
        }
    }

    [TestMethod]
    public void KeyboardReviewAtWrappedEndUsesLastRowAndRejectsCompetingEndings()
    {
        var phrase = new UnderlineSpan(0, 11, "in order to");
        var first = new UnderlineRectangle(phrase, new(-30, 20, 40, 5));
        var last = new UnderlineRectangle(phrase, new(-70, 45, 20, 5));
        var other = new UnderlineRectangle(new(9, 11, "to"), new(20, 20, 10, 5));
        var next = new UnderlineRectangle(new(11, 12, ","), new(-50, 45, 5, 5));
        Assert.AreEqual(last, UnderlineLayout.AtCaret([first, last], 11));
        Assert.AreEqual(last, UnderlineLayout.AtCaret([last, first], 11));
        Assert.IsNull(UnderlineLayout.AtCaret([first, other, last], 11));
        Assert.AreEqual(next, UnderlineLayout.AtCaret([first, other, last, next], 11));
    }

    [TestMethod]
    public void OnlyTheRenderedUnderlineTriggersHover()
    {
        var word = new UnderlineSpan(3, 6, "was");
        var phrase = new UnderlineSpan(17, 28, "in order to");
        var display = new Rectangle(0, 0, 240, 100);
        var editor = new Rectangle(0, 15, 240, 85);
        var targets = UnderlineLayout.Unambiguous(UnderlineLayout.Clip([new(word, new(10, 10, 25, 20)),
            new(phrase, new(60, 10, 70, 20))], editor, display, [display]));

        Assert.AreEqual(word, UnderlineLayout.Hit(targets, new(15, 30))?.Span);
        Assert.IsNull(UnderlineLayout.Hit(targets, new(15, 21)));
        Assert.IsNull(UnderlineLayout.Hit(targets, new(15, 14)));
        Assert.IsNull(UnderlineLayout.Hit(targets, new(35, 21)));
        Assert.IsNull(UnderlineLayout.Hit(targets, new(80, 21)));
        Assert.AreEqual(phrase, UnderlineLayout.Hit(targets, new(80, 28))?.Span);
    }

    [TestMethod]
    public void WrappedWritingSuggestionCanBeHoveredOnTheUnderlineOfEitherRow()
    {
        var sentence = new UnderlineSpan(22, 65, "In order to begin, open the project folder.", "clarity");
        var viewport = new Rectangle(0, 10, 240, 90);
        UnderlineRectangle[] words = [new(sentence, new(20, 6, 190, 20)), new(sentence, new(10, 32, 80, 20))];
        var targets = UnderlineLayout.Unambiguous(UnderlineLayout.Clip(words, viewport, viewport, [viewport]));

        Assert.AreEqual(sentence, UnderlineLayout.Hit(targets, new(185, 25))?.Span);
        Assert.AreEqual(sentence, UnderlineLayout.Hit(targets, new(35, 52))?.Span);
        Assert.IsNull(UnderlineLayout.Hit(targets, new(35, 38)));
        Assert.IsNull(UnderlineLayout.Hit(targets, new(35, 8)));
        Assert.IsNull(UnderlineLayout.Hit(targets, new(95, 38)));
    }

    [TestMethod]
    public void NotepadJumpsToTheNearestIssueAcrossParagraphsWithoutWrapping()
    {
        var first = new UnderlineSpan(3, 6, "was");
        var second = new UnderlineSpan(48, 51, "teh");
        var third = new UnderlineSpan(91, 102, "in order to");
        UnderlineSpan[] spans = [third, first, second];

        Assert.AreEqual(first, NotepadDocument.FindAdjacentIssue(spans, 0, forward: true));
        Assert.AreEqual(second, NotepadDocument.FindAdjacentIssue(spans, 4, forward: true));
        Assert.AreEqual(third, NotepadDocument.FindAdjacentIssue(spans, 48, forward: true));
        Assert.AreEqual(second, NotepadDocument.FindAdjacentIssue(spans, 48, forward: true, includeCaret: true));
        Assert.AreEqual(second, NotepadDocument.FindAdjacentIssue(spans, 92, forward: false));
        Assert.AreEqual(first, NotepadDocument.FindAdjacentIssue(spans, 51, forward: false));
        Assert.IsNull(NotepadDocument.FindAdjacentIssue(spans, 3, forward: false));
        Assert.IsNull(NotepadDocument.FindAdjacentIssue(spans, 91, forward: true));
    }

    [TestMethod]
    public void OverlappingProviderRectanglesStayPassiveWhenTheOccurrenceIsAmbiguous()
    {
        var first = new UnderlineSpan(3, 6, "was");
        var second = new UnderlineSpan(17, 20, "was");
        var shared = new Rectangle(10, 20, 20, 3);
        var independent = new Rectangle(50, 20, 20, 3);
        var targets = UnderlineLayout.Unambiguous([new(first, shared), new(second, shared), new(second, independent)]);

        Assert.IsNull(UnderlineLayout.Hit(targets, new(18, 21)));
        Assert.AreEqual(new UnderlineRectangle(second, independent), UnderlineLayout.Hit(targets, new(51, 21)));
    }

    private static Rectangle[] Clip(Rectangle[] glyphs, Rectangle field, Rectangle host, Rectangle[] displays) =>
        UnderlineLayout.Clip(glyphs.Select(glyph => new UnderlineRectangle(new(0, 3, "was"), glyph)), field, host, displays)
            .Select(segment => segment.Bounds).ToArray();

    [TestMethod]
    public void MalformedProviderRectanglesAreDiscarded()
    {
        var measured = UnderlineRanges.ParseRectangles([double.NaN, 2, 10, 12, -20.5, 5.2, 12.2, 15.2,
            35, 24, 0, 8, 400, 2, double.PositiveInfinity, 20]).ToArray();
        CollectionAssert.AreEqual(new[] { Rectangle.FromLTRB(-21, 5, -8, 21) }, measured);
        Assert.IsEmpty(UnderlineRanges.ParseRectangles([0, 1, 2]).ToArray());
    }
}
