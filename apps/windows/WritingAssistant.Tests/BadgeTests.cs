using System.Drawing;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using WritingAssistant.Badge;

namespace WritingAssistant.Tests;

[TestClass]
public sealed class BadgeTests
{
    [TestMethod]
    public void DotLeavesSmallGapBeforeCaretAcrossScalesAndDirections()
    {
        var work = new Rectangle(-1920, -120, 1920, 1080);
        var field = new Rectangle(-1350, 120, 930, 400);
        foreach (int dpi in new[] { 96, 120, 144, 168, 192, 216, 288 })
        foreach (bool rtl in new[] { false, true })
        foreach (int x in new[] { field.Left, field.Right - 1, -956 })
        foreach (int width in new[] { 0, 1 })
        {
            var caret = new Rectangle(x, 203, width, 27);
            var dot = FloatingPlacement.WritingMarker(work, field, dpi, rtl, caret);
            Assert.AreEqual(new Size(dpi / 3, dpi / 3), dot.Size);
            Assert.AreEqual(x + (rtl ? 1 : -1) * (int)Math.Round(17d * dpi / 96), dot.X + dot.Width / 2);
            Assert.AreEqual(216, dot.Y + dot.Height / 2);
        }
    }

    [TestMethod]
    public void MovingWriterBetweenDisplaysKeepsRelativeAnchorAndPhysicalScale()
    {
        var left = new Rectangle(-1920, -200, 1920, 1080);
        var right = new Rectangle(0, 40, 1280, 720);
        var original = new Rectangle(-976, 54, 32, 32);
        foreach (double scale in new[] { 1d, 1.25, 1.5, 1.75, 2, 3 })
        {
            var mapped = FloatingPlacement.RemapWriterAnchor(original, left, right, 1, scale);
            Assert.AreEqual((int)(32 * scale), mapped.Width);
            Assert.AreEqual(640, mapped.X + mapped.Width / 2);
            Assert.AreEqual(220, mapped.Y + mapped.Height / 2);
            Assert.AreEqual(original, FloatingPlacement.RemapWriterAnchor(mapped, right, left, scale, 1));
            foreach (bool rtl in new[] { false, true })
            {
                var card = FloatingPlacement.WritingPopover(right, mapped,
                    new((int)(410 * scale), (int)(200 * scale)), 2, false, rtl);
                Assert.IsTrue(right.Contains(card));
            }
        }
    }

    [TestMethod]
    public void TaskbarChangesKeepValidAnchorsAndConstrainOffscreenOnes()
    {
        var old = new Rectangle(0, 0, 1280, 960);
        var work = new Rectangle(40, 0, 1240, 900);
        var stable = new Rectangle(135, 211, 40, 40);
        Assert.AreEqual(stable, FloatingPlacement.RemapWriterAnchor(stable, old, work, 1.25, 1.25));
        Assert.AreEqual(new Rectangle(40, 860, 40, 40),
            FloatingPlacement.RemapWriterAnchor(new(0, 920, 40, 40), old, work, 1.25, 1.25));
        var shortcut = FloatingPlacement.RemapWriterAnchor(new(1250, 950, 1, 1), old, work, 1, 2);
        Assert.AreEqual(new Size(1, 1), shortcut.Size);
        Assert.IsTrue(work.Contains(shortcut));
        Assert.IsTrue(FloatingPlacement.RemapWriterAnchor(stable, old, Rectangle.Empty, 1, 1).IsEmpty);
    }

    [TestMethod]
    public void FlowExpansionStaysAttachedToMarkerRegardlessOfEditorHeight()
    {
        var work = new Rectangle(-1024, 40, 1024, 576);
        foreach (int dpi in new[] { 96, 120, 144, 192 })
        foreach (bool rtl in new[] { false, true })
        foreach (bool up in new[] { false, true })
        {
            var field = new Rectangle(-950, up ? 483 : 165, 870, up ? 42 : 390);
            var marker = FloatingPlacement.WritingMarker(work, field, dpi, rtl);
            int gap = (int)Math.Round(2d * dpi / 96);
            foreach (int height in new[] { 58, 120, 196 })
            {
                var size = new Size(410 * dpi / 96, height * dpi / 96);
                var card = FloatingPlacement.FlowPopover(work, field, marker, size, gap, rtl);
                Assert.IsTrue(work.Contains(card));
                Assert.IsFalse(card.IntersectsWith(marker));
                if (up) Assert.AreEqual(marker.Top - gap, card.Bottom);
                else Assert.AreEqual(marker.Bottom + gap, card.Top);
            }
        }
    }

    [TestMethod]
    public void TallFlowResultUsesAvailableSideOrStaysOnScreen()
    {
        var work = new Rectangle(0, 0, 1024, 576);
        var field = new Rectangle(450, 240, 124, 90);
        foreach (bool rtl in new[] { false, true })
        {
            var marker = FloatingPlacement.WritingMarker(work, field, 96, rtl);
            var card = FloatingPlacement.FlowPopover(work, field, marker, new(410, 500), 6, rtl);
            Assert.IsTrue(work.Contains(card));
            Assert.IsFalse(card.IntersectsWith(field));
            Assert.AreEqual(rtl, card.Right <= field.Left);
            Assert.AreEqual(work, FloatingPlacement.FlowPopover(work, field, marker, new(1500, 900), 6, rtl));
        }
    }

    [TestMethod]
    public void MissingOrStaleCaretUsesSameGapAtFirstLine()
    {
        var work = new Rectangle(0, 0, 1920, 1080);
        foreach (int height in new[] { 14, 44, 300 })
        foreach (bool rtl in new[] { false, true })
        {
            var field = new Rectangle(300, 400, 600, height);
            var dot = FloatingPlacement.WritingMarker(work, field, 120, rtl);
            Assert.AreEqual(rtl ? 920 : 279, dot.X + dot.Width / 2);
            Assert.AreEqual(400 + Math.Min(height, 25) / 2, dot.Y + dot.Height / 2);
            Assert.AreEqual(dot, FloatingPlacement.WritingMarker(work, field, 120, rtl, new Rectangle(12, 14, 1, 20)));
        }
    }

    [TestMethod]
    public void InlineWriterFlipsForTheResultAndStaysOnTheStartingDisplay()
    {
        var work = new Rectangle(-1920, 0, 1920, 1080);
        var anchor = new Rectangle(-820, 600, 32, 32);
        var prompt = FloatingPlacement.WritingPopover(work, anchor, new Size(410, 58), 4, false, false);
        var result = FloatingPlacement.WritingPopover(work, anchor, new Size(410, 400), 4, true, true);
        Assert.AreEqual(anchor.Bottom + 4, prompt.Top);
        Assert.AreEqual(anchor.Top - 4, result.Bottom);
        Assert.AreEqual(anchor.Right, result.Right);
        Assert.IsTrue(work.Contains(FloatingPlacement.WritingPopover(work, anchor, new Size(2300, 1500), 4, true, false)));
    }

    [TestMethod]
    public void WritingMarkerClampsOnlyAtScreenEdgesAndRejectsOffscreenAnchors()
    {
        var work = new Rectangle(-1920, -120, 1920, 1080);
        var field = new Rectangle(-1920, -120, 1920, 180);
        foreach (bool rtl in new[] { false, true })
        {
            var dot = FloatingPlacement.WritingMarker(work, field, 120, rtl);
            Assert.IsTrue(work.Contains(dot));
            Assert.AreEqual(work.Top, dot.Top);
            Assert.AreEqual(rtl ? work.Right : work.Left, rtl ? dot.Right : dot.Left);
            Assert.IsTrue(FloatingPlacement.WritingMarker(new(0, 0, 300, 300), field, 120, rtl).IsEmpty);
            Assert.IsTrue(FloatingPlacement.WritingMarker(work, field, 0, rtl).IsEmpty);
            Assert.IsTrue(FloatingPlacement.WritingMarker(new(0, 0, 15, 10), field, 120, rtl).IsEmpty);
        }
    }

    [TestMethod]
    public void SelectionPanelClearsArrowWhenFirstLineStartsAtTopLeft()
    {
        var work = new Rectangle(-1440, 40, 1440, 860);
        var line = new Rectangle(work.Left, work.Top, 200, 20);
        var arrow = FloatingPlacement.SelectionArrow(work, line, 28, 6);
        var panel = FloatingPlacement.SelectionPanel(work, line, arrow, line.Left, new(536, 250), 8);
        Assert.AreEqual(line.Bottom + 6, arrow.Top);
        Assert.AreEqual(arrow.Bottom + 8, panel.Top);
        Assert.AreEqual(250, panel.Height);
    }

    [TestMethod]
    public void GrowingSelectionPanelRemainsOnOneSideAndScrolls()
    {
        var work = new Rectangle(0, 0, 1024, 576);
        foreach (int y in new[] { 90, 310, 420 })
        {
            var line = new Rectangle(180, y, 260, 22);
            var arrow = FloatingPlacement.SelectionArrow(work, line, 28, 6);
            Rectangle Place(int height) => FloatingPlacement.StableSelectionPanel(work, line, arrow, 180, new(536, height), 8);
            var initial = Place(90);
            var result = Place(550);
            Assert.IsTrue(work.Contains(result) && !result.IntersectsWith(arrow) && !result.IntersectsWith(line));
            Assert.IsTrue(initial.Top == result.Top || initial.Bottom == result.Bottom);
        }
    }

    [TestMethod]
    public void SelectionPanelPreservesNormalPlacementAndAvoidsCoveringTheLauncher()
    {
        var work = new Rectangle(0, 0, 1920, 1080);
        var line = new Rectangle(100, 60, 300, 20);
        var arrow = FloatingPlacement.SelectionArrow(work, line, 28, 6);
        Assert.AreEqual(new Rectangle(66, 56, 28, 28), arrow);
        Assert.AreEqual(new Rectangle(100, 88, 536, 300),
            FloatingPlacement.SelectionPanel(work, line, arrow, line.Left, new(536, 300), 8));

        var tall = new Rectangle(0, 0, 100, 1080);
        var atEdge = FloatingPlacement.SelectionArrow(work, line with { X = 0 }, 28, 6);
        var panel = FloatingPlacement.SelectionPanel(work, tall, atEdge, 0, new(536, 1080), 8);
        Assert.AreEqual(atEdge.Right + 8, panel.Left);
        Assert.AreEqual(work.Height, panel.Height);
    }

    [TestMethod]
    public void SelectionControlsStaySeparateAcrossWorkAreasAndScaling()
    {
        foreach (var work in new Rectangle[] { new(-360, 44, 360, 420), new(1600, -800, 1920, 1040), new(-1280, -720, 1280, 680) })
        foreach (int dpi in new[] { 96, 120, 144, 168, 192, 240, 288 })
        {
            int Px(int dip) => (dip * dpi + 48) / 96;
            foreach (int x in new[] { work.Left - 10, work.Left, work.Left + Px(34), work.Right - 10 })
            foreach (int y in new[] { work.Top, work.Top + work.Height / 2, work.Bottom - Px(20) })
            foreach (int height in new[] { Px(20), work.Height * 2 })
            {
                var line = new Rectangle(x, y, Px(160), Px(20));
                var arrow = FloatingPlacement.SelectionArrow(work, line, Px(28), Px(6));
                var card = FloatingPlacement.SelectionPanel(work, line with { Height = height }, arrow,
                    x, new(Px(536), Px(550)), Px(8));
                Assert.IsTrue(work.Contains(arrow) && work.Contains(card));
                Assert.IsTrue(card.Width > 0 && card.Height > 0);
                Assert.IsFalse(arrow.IntersectsWith(card), $"Overlap at {dpi} DPI in {work}, arrow {arrow}, card {card}");
            }
        }
    }

    [TestMethod]
    public void DragKeepsTheGrabbedRowAcrossDisplayScalesAndReturnTrips()
    {
        int[] heights = [132, 165, 198, 231, 264, 330, 396];
        foreach (int from in heights)
        foreach (int to in heights)
        foreach (int row in new[] { 0, from / 4, from / 2, from - 1 })
        {
            var work = new Rectangle(-1920, -1080, 1920, 1080);
            const int cursor = -540;
            int top = FloatingPlacement.DragTop(cursor, row, from, to);
            var size = new Size(42, to);
            var bounds = FloatingPlacement.DockedIcon(work, size, size, 14, null, top);
            Assert.AreEqual(top, bounds.Top);
            Assert.IsTrue(work.Contains(bounds) && cursor >= bounds.Top && cursor < bounds.Bottom);
            Assert.AreEqual(row * (to - 1d) / (from - 1), cursor - bounds.Top, 0.501);
            var saved = FloatingPlacement.Remember("target", work, bounds, 14);
            Assert.AreEqual(bounds, FloatingPlacement.DockedIcon(work, size, size, 14, saved));
            Assert.AreEqual(520 - row, FloatingPlacement.DragTop(520, row, from, from));
        }
    }

    [TestMethod]
    public void LauncherFitsWhenMovingFromHighDpiToASmallerWorkArea()
    {
        var work = new Rectangle(-360, 44, 360, 420);
        var oversized = new Size(880, 960);
        Assert.AreEqual(work, FloatingPlacement.Drag(work, new Rectangle(1200, 900, 880, 960), 14));
        Assert.AreEqual(work, FloatingPlacement.Icon(work, oversized, 14, new("removed", 1, 1)));
        Assert.AreEqual(work, FloatingPlacement.Panel(work, new(-60, 80, 60, 80), oversized, 12));
        foreach (int scale in new[] { 100, 125, 150, 175, 200, 250, 300 })
        {
            Size size = new(42 * scale / 100, 132 * scale / 100);
            var icon = FloatingPlacement.DockedIcon(work, size, size, 14, new("removed", 1, 1));
            Assert.IsTrue(work.Contains(icon));
            Assert.AreEqual(work.Right, icon.Right);
            var panel = FloatingPlacement.DockedPanel(work, 585 * scale / 100);
            Assert.IsTrue(work.Contains(panel));
        }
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
    public void DockedLauncherRevealsInwardFromTheSameRightEdge()
    {
        var work = new Rectangle(-1600, -100, 1600, 900);
        var size = new Size(52, 132);
        var savedOnLeft = new FloatingPosition("Display 2", 0, 1);

        var compact = FloatingPlacement.DockedIcon(work, size, new(3, 132), 14, savedOnLeft);
        var revealed = FloatingPlacement.DockedIcon(work, size, size, 14, savedOnLeft);

        Assert.AreEqual(new Rectangle(-3, 654, 3, 132), compact);
        Assert.AreEqual(new Rectangle(-52, 654, 52, 132), revealed);
        Assert.IsTrue(revealed.Contains(compact));
    }

    [TestMethod]
    public void DockedReviewFillsTheUsableHeightAndTouchesTheRightEdge()
    {
        var secondary = new Rectangle(-1600, -100, 1600, 900);
        var taskbarAtTop = new Rectangle(0, 40, 1280, 760);

        Assert.AreEqual(new Rectangle(-410, -100, 410, 900), FloatingPlacement.DockedPanel(secondary, 410));
        Assert.AreEqual(new Rectangle(870, 40, 410, 760), FloatingPlacement.DockedPanel(taskbarAtTop, 410));
        Assert.AreEqual(taskbarAtTop, FloatingPlacement.DockedPanel(taskbarAtTop, 2000));
    }

    [TestMethod]
    public void LauncherStaysRevealedForFourAndAHalfSecondsAfterTypingSettles()
    {
        var activity = new LauncherActivity();
        activity.ObserveEdit(TimeSpan.Zero);
        activity.ObserveEdit(TimeSpan.FromMilliseconds(800));
        activity.ObserveEdit(TimeSpan.FromSeconds(2));

        Assert.IsTrue(activity.IsTyping(TimeSpan.FromMilliseconds(2999)));
        Assert.IsFalse(activity.IsTyping(TimeSpan.FromSeconds(3)));
        Assert.AreEqual(TimeSpan.FromSeconds(4.5), activity.Remaining(TimeSpan.FromSeconds(3)));
        Assert.IsTrue(activity.Remaining(TimeSpan.FromMilliseconds(7499)) > TimeSpan.Zero);
        Assert.AreEqual(TimeSpan.Zero, activity.Remaining(TimeSpan.FromSeconds(7.5)));
        activity.ObserveEdit(TimeSpan.FromSeconds(8));
        activity.Reset();
        Assert.AreEqual(TimeSpan.Zero, activity.Remaining(TimeSpan.FromSeconds(8)));
    }

    [TestMethod]
    public void ReturningToADraftShowsTheLauncherWithoutSimulatingTyping()
    {
        var activity = new LauncherActivity();
        activity.ObserveEdit(TimeSpan.Zero);
        activity.Reset();
        var now = TimeSpan.FromMilliseconds(200);
        activity.ObserveDraftFocus(now);
        var idle = activity.Frame(now, visible: true, pinned: false, pending: false, motion: true, immediate: true);
        Assert.AreEqual(new LauncherFrame(1, null, false, TimeSpan.FromSeconds(4.5)), idle);
        Assert.AreEqual(TimeSpan.Zero, activity.Remaining(now + TimeSpan.FromSeconds(4.5)));
        Assert.IsTrue(activity.Frame(now, visible: true, pinned: false, pending: true, motion: true).Busy);
        activity.ObserveEdit(now);
        Assert.IsTrue(activity.IsTyping(now + TimeSpan.FromMilliseconds(900)));
    }

    [TestMethod]
    public void TypingHoldsTheBusyDotsStillAndALongCheckRestartsThemAfterThePause()
    {
        var activity = new LauncherActivity();
        activity.ObserveEdit(TimeSpan.Zero);
        LauncherFrame Frame(int ms, bool pending) => activity.Frame(TimeSpan.FromMilliseconds(ms),
            visible: true, pinned: true, pending: pending, motion: true);
        Assert.AreEqual(TimeSpan.FromMilliseconds(15), Frame(0, true).NextUpdate);
        Assert.AreEqual(new LauncherFrame(1, 0, true, TimeSpan.FromMilliseconds(700)), Frame(300, false));
        activity.ObserveEdit(TimeSpan.FromMilliseconds(400));
        Assert.AreEqual(new LauncherFrame(1, 0, true, TimeSpan.FromMilliseconds(600)), Frame(800, true));
        var running = Frame(1400, true);
        Assert.IsTrue(running.Busy && running.AnalysisPhase > 0);
        Assert.AreEqual(TimeSpan.FromMilliseconds(15), running.NextUpdate);
        Assert.AreEqual(new LauncherFrame(1, null, false, TimeSpan.Zero), Frame(1600, false));
    }

    [TestMethod]
    public void LocalCheckFinishingBeforeTheFirstTickDoesNotStartAnAnimationAfterCompletion()
    {
        var activity = new LauncherActivity();
        LauncherFrame Frame(int ms, bool pending) => activity.Frame(TimeSpan.FromMilliseconds(ms),
            visible: true, pinned: true, pending: pending, motion: true);
        Frame(0, false);
        Frame(300, false);
        Assert.IsTrue(Frame(400, true).Busy);
        Assert.AreEqual(new LauncherFrame(1, null, false, TimeSpan.Zero), Frame(402, false));

        Frame(500, true);
        Assert.IsGreaterThan(0f, Frame(515, true).AnalysisPhase.GetValueOrDefault());
        var finishing = Frame(540, false);
        Assert.IsFalse(finishing.Busy);
        Assert.IsGreaterThan(0f, finishing.AnalysisPhase.GetValueOrDefault());
        Assert.AreEqual(new LauncherFrame(1, null, false, TimeSpan.Zero), Frame(820, false));
    }

    [TestMethod]
    public void StaticLauncherRetiresQuickChecksAndWakesOnlyAtStateChanges()
    {
        var activity = new LauncherActivity();
        LauncherFrame Frame(int ms, bool pending = false) => activity.Frame(TimeSpan.FromMilliseconds(ms),
            visible: true, pinned: false, pending: pending, motion: false);
        Assert.IsTrue(Frame(0, pending: true).Busy);
        Assert.AreEqual(default(LauncherFrame), Frame(25));
        activity.ObserveEdit(TimeSpan.FromSeconds(1));
        Assert.AreEqual(TimeSpan.FromMilliseconds(750), Frame(1250).NextUpdate);
        Assert.AreEqual(new LauncherFrame(1, null, false, TimeSpan.FromSeconds(4.5)), Frame(2000));
        Assert.AreEqual(default(LauncherFrame), Frame(6500));
    }

    [TestMethod]
    public void DockedLauncherClampsVerticalDraggingAndRestoresTheDrop()
    {
        var work = new Rectangle(0, 44, 1280, 720);
        var size = new Size(78, 198);

        var drop = FloatingPlacement.DockedIcon(work, size, size, 21, null, dragTop: 300);
        var saved = FloatingPlacement.Remember("Display 1", work, drop, 21);

        Assert.AreEqual(new Rectangle(1202, 300, 78, 198), drop);
        Assert.AreEqual(new Rectangle(1276, 300, 4, 72), FloatingPlacement.DockedIcon(work, size, new(4, 72), 21, saved));
        Assert.AreEqual(65, FloatingPlacement.DockedIcon(work, size, size, 21, saved, dragTop: -500).Top);
        Assert.AreEqual(545, FloatingPlacement.DockedIcon(work, size, size, 21, saved, dragTop: 800).Top);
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
}
