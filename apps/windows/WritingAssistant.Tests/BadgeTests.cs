using System.Drawing;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using WritingAssistant.Badge;

namespace WritingAssistant.Tests;

[TestClass]
public sealed class BadgeTests
{
    [TestMethod]
    public void BadgeUsesTheSelectedCornerAndFollowsTheField()
    {
        var workArea = new Rectangle(0, 0, 1200, 800);
        var field = new Rectangle(140, 220, 400, 100);
        var badge = new Size(70, 46);
        Assert.AreEqual(new Rectangle(470, 164, 70, 46), BadgePlacement.Place(field, workArea, badge, 10, BadgeCorner.TopRight));
        Assert.AreEqual(new Rectangle(140, 330, 70, 46), BadgePlacement.Place(field, workArea, badge, 10, BadgeCorner.BottomLeft));

        field.Offset(180, 60);
        Assert.AreEqual(new Rectangle(320, 390, 70, 46), BadgePlacement.Place(field, workArea, badge, 10, BadgeCorner.BottomLeft));
        Assert.AreEqual(BadgeCorner.BottomLeft, BadgePlacement.ClosestCorner(field, workArea,
            new(325, 380, 70, 46), 10, BadgeCorner.TopRight));
    }

    [TestMethod]
    public void BadgeClampsToTheTargetMonitorAndSkipsFieldsOutsideItsWorkArea()
    {
        var monitor = new Rectangle(-1600, -120, 1600, 900);
        var field = new Rectangle(-1640, -110, 100, 30);
        var size = new Size(70, 46);
        var expected = new Rectangle(-1600, -70, 70, 46);
        Assert.AreEqual(expected, BadgePlacement.Place(field, monitor, size, 10, BadgeCorner.TopLeft));
        Assert.IsTrue(monitor.Contains(expected));
        Assert.IsNull(BadgePlacement.Place(new Rectangle(0, 0, 90, 30), monitor, size, 10, BadgeCorner.TopRight));
    }

    [TestMethod]
    public void EdgeTabStaysOnTheRightAndRemembersTheRelativeHeightAfterDragging()
    {
        var work = new Rectangle(-1600, -100, 1600, 900);
        var tab = new Size(54, 108);
        Assert.AreEqual(new Rectangle(-54, 296, 54, 108), BadgePlacement.PlaceAtEdge(work, tab, 0.5));
        Assert.AreEqual(0, BadgePlacement.EdgePosition(work, tab.Height, -500));
        Assert.AreEqual(1, BadgePlacement.EdgePosition(work, tab.Height, 900));

        double dragged = BadgePlacement.EdgePosition(work, tab.Height, 494);
        Assert.AreEqual(new Rectangle(-54, 494, 54, 108), BadgePlacement.PlaceAtEdge(work, tab, dragged));
        Assert.AreEqual(new Rectangle(1893, 564, 27, 54),
            BadgePlacement.PlaceAtEdge(new(0, 0, 1920, 806), new(27, 54), dragged));
        Assert.IsNull(BadgePlacement.PlaceAtEdge(new(0, 0, 130, 28), tab, dragged));
    }

    [TestMethod]
    public void FloatingIconRemembersItsDropAndStaysInsideAChangedWorkArea()
    {
        var work = new Rectangle(-1600, -100, 1600, 900);
        var icon = FloatingPlacement.Drag(work, new(-1640, 780, 52, 52), 14);
        Assert.AreEqual(new Rectangle(-1586, 734, 52, 52), icon);
        var saved = FloatingPlacement.Remember("Display 2", work, icon, 14);
        Assert.AreEqual("Display 2", saved.Display);
        Assert.AreEqual(icon, FloatingPlacement.Icon(work, icon.Size, 14, saved));
        Assert.AreEqual(new Rectangle(14, 628, 78, 78),
            FloatingPlacement.Icon(new(0, 0, 1280, 720), new(78, 78), 14, saved));
    }

    [TestMethod]
    public void FloatingPanelOpensInwardAndFitsNearBothCorners()
    {
        var work = new Rectangle(-1600, -120, 1600, 900);
        var size = new Size(304, 258);
        var rightIcon = new Rectangle(-66, 714, 52, 52);
        var leftIcon = new Rectangle(-1586, -106, 52, 52);
        Assert.AreEqual(new Rectangle(-380, 522, 304, 258), FloatingPlacement.Panel(work, rightIcon, size, 10));
        Assert.AreEqual(new Rectangle(-1524, -120, 304, 258), FloatingPlacement.Panel(work, leftIcon, size, 10));
        var narrow = new Rectangle(0, 0, 420, 700);
        var centered = new Rectangle(180, 420, 52, 52);
        Assert.AreEqual(new Rectangle(54, 152, 304, 258), FloatingPlacement.Panel(narrow, centered, size, 10));
    }

    [TestMethod]
    public void FloatingWorkspaceFitsExactlyBetweenTheDisplayWorkAreaEdges()
    {
        var work = new Rectangle(-1920, -140, 1800, 1040);
        var current = new Rectangle(-850, 160, 510, 680);
        var fit = FloatingPlacement.WorkspaceHeight(work, current, 680, true);

        Assert.AreEqual(new Rectangle(-850, -140, 510, 1040), fit);
        Assert.AreEqual(new Rectangle(-850, 40, 510, 680), FloatingPlacement.WorkspaceHeight(work, fit, 680, false));
        Assert.AreEqual(new Rectangle(-684, -140, 512, 1040),
            FloatingPlacement.Workspace(work, new(512, 648), null, 52, true));
    }

    [TestMethod]
    public void FloatingWorkspaceCanRestoreOnASmallerDisplayAndRemainReachable()
    {
        var saved = new FloatingPosition("Display 2", 1, 1);
        var work = new Rectangle(0, 44, 640, 560);

        Assert.AreEqual(new Rectangle(140, 184, 500, 420),
            FloatingPlacement.Workspace(work, new(500, 420), saved, 76, false));
        Assert.AreEqual(work, FloatingPlacement.Workspace(work, new(900, 780), saved, 76, true));
        Assert.AreEqual(work, FloatingPlacement.WorkspaceHeight(work, new(-400, 400, 900, 360), 780, false));
    }

    [TestMethod]
    public void AnchorsSurviveReloadAndRemainIndependentPerApp()
    {
        string file = Path.Combine(Path.GetTempPath(), $"typeon-anchors-test-{Guid.NewGuid():N}.json");
        try
        {
            var first = new BadgeAnchors(file);
            Assert.AreEqual(BadgeCorner.TopRight, first.Get("DraftEditor"));
            Assert.IsTrue(first.Save("DraftEditor", BadgeCorner.BottomLeft));
            Assert.IsTrue(first.Save("MailEditor", BadgeCorner.TopLeft));

            var reopened = new BadgeAnchors(file);
            Assert.AreEqual(BadgeCorner.BottomLeft, reopened.Get("drafteditor"));
            Assert.AreEqual(BadgeCorner.TopLeft, reopened.Get("MailEditor"));
            Assert.AreEqual(BadgeCorner.TopRight, reopened.Get("OtherEditor"));

            File.WriteAllText(file, "malformed JSON");
            Assert.AreEqual(BadgeCorner.TopRight, new BadgeAnchors(file).Get("DraftEditor"));
        }
        finally { File.Delete(file); }
    }
}
