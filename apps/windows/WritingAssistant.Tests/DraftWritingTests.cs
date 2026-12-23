using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using WritingAssistant.Engine;
using WritingAssistant.Focus;

namespace WritingAssistant.Tests;

[TestClass]
public sealed class DraftWritingTests
{
    [TestMethod]
    [DataRow("one\ntwo", "one\r\ntwo")]
    [DataRow("one\r\ntwo", "one\ntwo")]
    public void MultilineComposerConfirmsOnlyTheInsertedLineEndings(string replacement, string rendered)
    {
        const string draft = "🎬\nold old.";
        var range = (7, 10);
        Assert.IsTrue(ComposerEdit.ConfirmedPaste(draft, range, replacement, $"🎬\nold {rendered}."));
        foreach (string wrong in new[] { $"🎬\r\nold {rendered}.", $"🎬\n{rendered} old.",
            $"🎬\nold {rendered}!", "🎬\nold one\n\ntwo.", "🎬\nold one\u2028two.", draft })
            Assert.IsFalse(ComposerEdit.ConfirmedPaste(draft, range, replacement, wrong));
    }

    [TestMethod]
    public void ClipboardRestoreRequiresTheConfirmedDraftWithoutStructuralPlaceholder()
    {
        foreach (string blank in new[] { "", "\n", "\uFFFC", "\u200B\uFEFF" })
        {
            Assert.IsTrue(ComposerEdit.ConfirmedPaste(blank, (0, 0), "Video\n🎬", "Video\r\n🎬"));
            Assert.IsFalse(ComposerEdit.ConfirmedPaste(blank, (0, 0), "Video", blank));
            Assert.IsFalse(ComposerEdit.ConfirmedPaste(blank, (0, 0), "Video", null));
            Assert.IsFalse(ComposerEdit.ConfirmedPaste(blank, (0, 0), "Video", "Video edited"));
        }
    }

    [TestMethod]
    public void ClipboardRestoreChecksTheExactOccurrenceAndBothNeighbors()
    {
        const string draft = "🎬 teh teh.";
        Assert.IsTrue(ComposerEdit.ConfirmedPaste(draft, (7, 10), "the", "🎬 teh the."));
        Assert.IsFalse(ComposerEdit.ConfirmedPaste(draft, (7, 10), "the", "🎬 the teh."));
        Assert.IsFalse(ComposerEdit.ConfirmedPaste(draft, (7, 10), "the", "🎬 teh the!"));
    }

    [TestMethod]
    public void MultiFieldStarterRequiresEachSlotAfterTheOthersAreFilled()
    {
        const string seed = "Write to [name] about [topic] before [date].";
        foreach (var brief in new[] { "Write to  about launch before Friday.",
            "Write to Sam about\u00a0 before Friday.", "Write to Sam about launch before ." })
            Assert.IsTrue(DraftWriting.NeedsStarterDetails(seed, brief), brief);
        Assert.IsTrue(DraftWriting.NeedsStarterDetails("Explain [topic] to [audience]", "Explain music to "));
        Assert.IsFalse(DraftWriting.NeedsStarterDetails(seed, "Write to Sam about launch before Friday."));
        Assert.IsFalse(DraftWriting.NeedsStarterDetails(seed, "A completely different brief about music."));
        Assert.IsFalse(DraftWriting.NeedsStarterDetails(seed, "Write to Sam about before-and-after photos before Friday."));
    }

    [TestMethod]
    public void SelectedStarterNeedsDetailsEvenAfterOtherEdits()
    {
        const string seed = "Prepare a brief for [audience].";
        foreach (var text in new[] { seed, seed + " By Friday.", "For [AUDIENCE] please.",
            "Prepare a brief for  .", "Prepare a brief for\u00a0" })
            Assert.IsTrue(DraftWriting.NeedsStarterDetails(seed, text), text);
        Assert.IsFalse(DraftWriting.NeedsStarterDetails(seed, "Prepare a brief for friends."));
        Assert.IsFalse(DraftWriting.NeedsStarterDetails(seed, "Use [wide shot] here."));
        Assert.IsFalse(DraftWriting.NeedsStarterDetails(null, seed));
        Assert.IsTrue(DraftWriting.NeedsStarterDetails("Write to [name] about [topic]", "Write to Sam about [topic]"));
        Assert.IsTrue(DraftWriting.NeedsStarterDetails("Pour [équipe]", "Pour [ÉQUIPE] demain"));
        Assert.IsFalse(DraftWriting.NeedsStarterDetails("Pour [équipe]", "Pour Montréal"));
        Assert.IsTrue(DraftWriting.NeedsStarterDetails("Write about ", " Write about  "));
    }

    [TestMethod]
    public void HostedFlowLabelsDistinguishVideoFromHomeOnTheSamePage()
    {
        using var labels = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "flow-labels.json")));
        var locales = new HashSet<string>();
        foreach (var pair in labels.RootElement.EnumerateArray())
        {
            var locale = pair.GetProperty("locale").GetString()!;
            Assert.IsTrue(locales.Add(locale));
            var site = "https://flow.google.com/?hl=" + locale;
            var video = pair.GetProperty("video").GetString()!;
            Assert.IsTrue(FocusedParagraph.IsFlowPage(site, video), locale);
            Assert.IsFalse(FocusedParagraph.IsFlowPage(site, pair.GetProperty("home").GetString()), locale);
            Assert.IsFalse(FocusedParagraph.IsFlowPage("https://example.org/", video), locale);
            Assert.IsFalse(FocusedParagraph.IsFlowPage(site, video + " search"), locale);
        }
        Assert.IsGreaterThanOrEqualTo(11, locales.Count);
    }

    [TestMethod]
    public void VideoDirectionIsScopedToTheVerifiedComposer()
    {
        var field = Blank with { NativeWindow = 0, UsesComposerPaste = true, ChromeHosts = ["flow.google.com"],
            FlowPage = true, VideoRightToLeft = true };
        static bool Rtl(FocusedParagraph p) => new DraftInsertion(p, () => true, true, 4096).RightToLeft;
        Assert.IsTrue(Rtl(field));
        Assert.IsFalse(Rtl(field with { VideoRightToLeft = false }));
        Assert.IsFalse(Rtl(field with { VideoRightToLeft = null }));
        Assert.IsFalse(Rtl(field with { FlowPage = false }));
        Assert.IsFalse(Rtl(field with { ChromeHosts = ["flow.google.com", "example.org"] }));
    }

    [TestMethod]
    public void LocalizedFlowLabelsRemainScopedToTheExactVideoField()
    {
        const string site = "https://flow.google.com/create";
        foreach (string label in new[] { "Describe el vídeo que quieres…", "Décrivez la vidéo que vous souhaitez",
            "Beschreibe das gewünschte Video", "Descreva o vídeo que você deseja", "Descrivi il video che desideri",
            "आप जो वीडियो चाहते हैं उसका वर्णन करें", "作成したい動画を説明してください。", "원하는 동영상을 설명하세요",
            "描述你想要的视频", "描述你想要的影片", "صف الفيديو الذي تريده", "  DESCRIBE THE VIDEO YOU WANT...  " })
        {
            Assert.IsTrue(FocusedParagraph.IsFlowPage(site, label), label);
            Assert.IsFalse(FocusedParagraph.IsFlowPage(site, "Search " + label));
            Assert.IsFalse(FocusedParagraph.IsFlowPage("https://example.org/create", label));
        }
        Assert.IsFalse(FocusedParagraph.IsFlowPage(site, "Buscar vídeos"));
        Assert.IsFalse(FocusedParagraph.IsFlowPage(site, "Describe the video you want to find"));
        Assert.IsFalse(FocusedParagraph.IsFlowPage(site, "Describe the video you want" + new string('.', 128)));
    }

    [TestMethod]
    public void FlowHomeAndVideoFieldUseDifferentStarters()
    {
        const string label = "Describe the video you want";
        const string site = "https://flow.google.com/";
        Assert.IsTrue(FocusedParagraph.IsFlowPage(site, label));
        Assert.IsFalse(FocusedParagraph.IsFlowPage(site, "Ask anything"));
        Assert.IsFalse(FocusedParagraph.IsFlowPage(site + "?q=flow"));
        Assert.IsFalse(FocusedParagraph.IsFlowPage("https://flow.google.com.example/", label));
        Assert.IsFalse(FocusedParagraph.IsFlowPage("http://flow.google.com/", label));
        var field = Blank with { ChromeHosts = ["flow.google.com"], FlowPage = true, UsesComposerPaste = true };
        Assert.IsTrue(field.IsVideoComposer);
        Assert.IsFalse((field with { ChromeHosts = ["flow.google.com", "example.org"] }).IsVideoComposer);
    }
    [TestMethod]
    public void VideoStartersUseOnlyTheChosenBriefAndRequireVerifiedTopLevelContext()
    {
        var web = Blank with { NativeWindow = 0, UsesComposerPaste = true, ChromeHosts = ["labs.google"], FlowPage = true };
        Assert.IsTrue(FocusedParagraph.IsFlowPage("https://labs.google/fx/en/tools/flow/project/1"));
        Assert.IsFalse(FocusedParagraph.IsFlowPage("https://labs.google/fx/tools/other?q=flow"));
        Assert.IsFalse(FocusedParagraph.IsFlowPage("https://labs.google.example/tools/flow"));
        Assert.IsFalse((web with { FlowPage = false }).IsVideoComposer);
        Assert.IsTrue(web.IsVideoComposer);
        Assert.IsFalse((web with { ChromeHosts = ["labs.google", "other.example"] }).IsVideoComposer);
        Assert.IsFalse((web with { ChromeHosts = ["labs.google.example"] }).IsVideoComposer);
        var starters = DraftWriting.VideoStarters();
        Assert.HasCount(2, starters);
        Assert.AreEqual("Describe the video you want", starters[0].Label);
        Assert.AreEqual("Give a reference or idea", starters[1].Label);
        var request = DraftWriting.Request(DraftAction.Start, DraftContext.Video, starters[0].Seed, null,
            "not shared", "en", 1, true, 4096)!;
        Assert.AreEqual("", request.Passage);
        StringAssert.EndsWith(request.Instruction, starters[0].Seed);
    }

    [TestMethod]
    public void VideoBriefNeedsACompleteReferenceAndUsesSceneDirections()
    {
        var seed = DraftWriting.Starters(DraftContext.Video)[1].Seed;
        var option = DraftWriting.Options(DraftContext.Video)[0];
        string? Instruction(string text) => DraftWriting.Request(DraftAction.Start, DraftContext.Video,
            text, option, "private", "en-US", 1, true, 4096)?.Instruction;
        Assert.IsNull(Instruction(seed + " At night."));
        Assert.IsNull(Instruction(seed.ToUpperInvariant()));
        foreach (string blank in new[] { "", " ", "\r\n", "\u00a0" })
            Assert.IsNull(Instruction("  " + seed.Replace("[your reference or idea]", blank) + " At night."));
        Assert.IsNotNull(Instruction(seed.Replace("[your reference or idea]", "🌅")));
        Assert.IsNotNull(Instruction("Include camera movement, lighting and sound."));
        var ready = Instruction(seed.Replace("[your reference or idea]", "rain on a window"));
        Assert.IsNotNull(ready);
        StringAssert.Contains(ready, "video prompt");
        StringAssert.Contains(ready, "rain on a window");
        StringAssert.Contains(ready, option);
        Assert.DoesNotContain("product design", ready);
        Assert.DoesNotContain("private", ready);
        var ideas = DraftWriting.Request(DraftAction.Ideas, DraftContext.Video, "private", null,
            "private", "en", 1, true, 4096)!;
        StringAssert.Contains(ideas.Instruction, "camera movement");
        Assert.DoesNotContain("acceptance tests", ideas.Instruction);
    }

    private static readonly FocusedParagraph Blank = new(new(new(1, 2), "field"), 4, "", 3);

    [TestMethod]
    public void RequiresAWholeUnprotectedEmptyCandidate()
    {
        Assert.IsTrue(DraftInsertion.IsCandidate(Blank));
        foreach (string value in new[] { " ", "\t", "\r\n", "\u200b", "first paragraph" })
            Assert.IsFalse(DraftInsertion.IsCandidate(Blank with { Text = value }));
        Assert.IsFalse(DraftInsertion.IsCandidate(Blank with { NativeParagraphStart = 1 }));
        Assert.IsFalse(DraftInsertion.IsCandidate(Blank with { CopyOnly = true }));
        Assert.IsFalse(DraftInsertion.IsCandidate(Blank with { NotepadCaret = 12 }));
        Assert.IsFalse(DraftInsertion.IsCandidate(Blank with { NativeWindow = 0 }));
    }

    [TestMethod]
    public void ChromeRequiresMatchingBlankSurfacesAndARecognizedDocument()
    {
        var web = Blank with { NativeWindow = 0, UsesComposerPaste = true, Text = "\uFFFC", ChromeHosts = ["mail.google.com"] };
        Assert.IsTrue(web.IsGmailComposer);
        Assert.IsFalse((web with { ChromeHosts = ["mail.google.com", "example.com"] }).IsGmailComposer);
        Assert.IsTrue(DraftInsertion.IsCandidate(web));
        Assert.IsFalse(DraftInsertion.IsCandidate(web with { ChromeHosts = null }));
        Assert.IsTrue(ComposerEdit.IsLabelArtifact("A", "", "Ask anything"));
        Assert.IsFalse(ComposerEdit.IsLabelArtifact("A", "A", "Ask anything"));
        Assert.IsFalse(ComposerEdit.IsLabelArtifact("A", null, "Ask anything"));
        Assert.IsFalse(ComposerEdit.IsLabelArtifact("A", "", "A"));
        Assert.IsFalse(ComposerEdit.IsLabelArtifact("A", "", "Message"));
        Assert.IsFalse(ComposerEdit.IsLabelArtifact("As", "", "Ask anything"));
        Assert.IsTrue(ComposerEdit.IsBlankWebSurface("\uFFFC", "", false));
        Assert.IsTrue(ComposerEdit.IsBlankWebSurface("\n", "\n", false));
        Assert.IsTrue(ComposerEdit.IsBlankWebSurface("\uFFFC", null, true));
        Assert.IsFalse(ComposerEdit.IsBlankWebSurface("\uFFFC", null, false));
        Assert.IsTrue(DraftInsertion.IsCandidate(web with { Text = "\u200B\n" }));
        Assert.IsFalse(DraftInsertion.IsCandidate(web with { ChromeHosts = ["other.example"], Text = "\u200B\n" }));
        Assert.IsFalse(DraftInsertion.IsCandidate(web with { Text = " \u200B" }));
        Assert.IsFalse(DraftInsertion.IsCandidate(web with { Text = "\u200BHello" }));
        Assert.IsFalse(ComposerEdit.IsBlankWebSurface("\uFFFC", "draft", false));
        Assert.IsFalse(ComposerEdit.IsBlankWebSurface("\uFFFC", "\uFFFC", false));
        foreach (string text in new[] { " ", "\t", "\n\n", "\u200B", "draft" })
        {
            Assert.IsFalse(ComposerEdit.IsBlankWebSurface(text, "", false));
            Assert.IsFalse(ComposerEdit.IsBlankWebSurface(text, null, true));
        }
    }

    [TestMethod]
    public void T3StructuralNewlineRequiresTheTipTapClass()
    {
        Assert.IsTrue(ComposerEdit.IsBlankSurface("composer-tiptap editor", "\n"));
        Assert.IsTrue(DraftInsertion.IsCandidate(Blank with { UsesComposerPaste = true, Text = "\n" }));
        Assert.IsFalse(ComposerEdit.IsBlankSurface("editor", "\n"));
        Assert.IsFalse(ComposerEdit.IsBlankSurface("composer-tiptap-extra", "\n"));
        Assert.IsFalse(ComposerEdit.IsBlankSurface("composer-tiptap", "\n\n"));
        Assert.IsFalse(ComposerEdit.IsBlankSurface("composer-tiptap", " \n"));
        Assert.IsFalse(DraftInsertion.IsCandidate(Blank with { Text = "\n" }));
    }

    [TestMethod]
    public void ChromiumHandoffRequiresTheOriginalBrowserAndForegroundWriter()
    {
        var browser = Blank with { NativeWindow = 0, UsesComposerPaste = true, ChromeHosts = ["flow.google.com"] };
        var insertion = new DraftInsertion(browser, () => true, true, 120);
        var lost = new FocusObservation(17, FocusState.Unavailable, browser.Field.Window)
            { FieldDiagnostic = "MissingProtectionStatus" };
        Assert.IsTrue(insertion.IsOpeningHandoff(lost, true));
        Assert.IsTrue(insertion.IsOpeningHandoff(lost with { FieldDiagnostic = null }, true));
        Assert.IsFalse(insertion.IsOpeningHandoff(lost, false));
        Assert.IsFalse(insertion.IsOpeningHandoff(lost with { Window = new HostWindow(2, 2) }, true));
        Assert.IsFalse(insertion.IsOpeningHandoff(lost with { Window = null }, true));
        Assert.IsFalse(insertion.IsOpeningHandoff(lost with { Paragraph = browser with { Text = "changed" } }, true));
        foreach (var state in Enum.GetValues<FocusState>().Where(s => s is not (FocusState.NoEditableField or FocusState.Unavailable)))
            Assert.IsFalse(insertion.IsOpeningHandoff(lost with { State = state }, true), state.ToString());
    }

    [TestMethod]
    public void WriterHandoffOnlyCoversLossOfFocusFromTheOriginalWindow()
    {
        var target = new DraftInsertion(Blank, () => true, true, 120);
        var lost = new FocusObservation(5, FocusState.NoEditableField, Blank.Field.Window);
        Assert.IsTrue(target.IsOpeningHandoff(lost, true));
        Assert.IsFalse(target.IsOpeningHandoff(lost, false));
        Assert.IsFalse(target.IsOpeningHandoff(lost with { Window = new HostWindow(2, 3) }, true));
        Assert.IsFalse(target.IsOpeningHandoff(lost with { Window = null }, true));
        Assert.IsFalse(target.IsOpeningHandoff(lost with { Paragraph = Blank with { Text = "changed" } }, true));
        foreach (var state in Enum.GetValues<FocusState>().Where(s => s != FocusState.NoEditableField))
            Assert.IsFalse(target.IsOpeningHandoff(lost with { State = state }, true));
    }

    [TestMethod]
    public void CannotDispatchTwiceOrAfterRevocation()
    {
        int writes = 0;
        bool Write(string text) { writes++; return true; }
        var target = new DraftInsertion(Blank, () => true, true, 120);
        Assert.AreEqual(EditOutcome.Applied, target.Commit("😀\nשלום", () => true, Write, () => "😀\r\nשלום"));
        Assert.AreEqual(EditOutcome.AlreadyUsed, target.Commit("new", () => true, Write, () => ""));
        target = new(Blank, () => true, true, 120);
        Assert.AreEqual(EditOutcome.Stale, target.Commit("text", () => { target.Revoke(); return true; }, Write, () => ""));
        target = new(Blank, () => true, true, 120);
        Assert.AreEqual(EditOutcome.Stale, target.Commit("text", () => false, Write, () => ""));
        Assert.AreEqual(1, writes);
    }

    [TestMethod]
    public void NeverRetryUnconfirmedOrTruncateOutput()
    {
        var target = new DraftInsertion(Blank, () => true, false, 6);
        Assert.IsFalse(target.Fits("abcdefg"));
        Assert.IsFalse(target.Fits("a\nb"));
        Assert.IsFalse(target.Fits("a\u2028b"));
        Assert.IsFalse(target.Fits("a\u2029b"));
        Assert.IsFalse(new DraftInsertion(Blank, () => true, true, 3).Fits("a\nb"));
        Assert.IsFalse(target.Fits("a\0b"));
        Assert.IsFalse(target.Fits(" "));
        Assert.AreEqual(EditOutcome.Unconfirmed, target.Commit("hello", () => true, _ => true, () => "hel"));
        Assert.AreEqual(EditOutcome.AlreadyUsed, target.Commit("hello", () => true, _ => true, () => "hello"));
    }

    [TestMethod]
    public void StartAndIdeasNeverCarryOtherDrafts()
    {
        foreach (var context in Enum.GetValues<DraftContext>())
        {
            var starters = DraftWriting.Starters(context);
            Assert.HasCount(context == DraftContext.Video ? 2 : 3, starters);
            var start = DraftWriting.Request(DraftAction.Start, context, starters[0].Seed, null, "PRIVATE", "en-US", 1, true, 4096)!;
            Assert.AreEqual("draft", start.Operation);
            Assert.AreEqual("", start.Passage);
            Assert.DoesNotContain("PRIVATE", start.Instruction);
            var ideas = DraftWriting.Request(DraftAction.Ideas, context, "PRIVATE", "PRIVATE", "PRIVATE", "en-US", 1, true, 4096)!;
            Assert.DoesNotContain("PRIVATE", ideas.Instruction);
            Assert.AreEqual("", ideas.Passage);
            var shorter = DraftWriting.Request(DraftAction.Shorten, context, "PRIVATE", null, "new edit", "en-US", 1, true, 4096)!;
            Assert.AreEqual("rewrite", shorter.Operation);
            Assert.AreEqual("new edit", shorter.Passage);
            Assert.DoesNotContain("PRIVATE", shorter.Instruction);
        }
        Assert.IsNull(DraftWriting.Request(DraftAction.Start, DraftContext.General, new string('a', 1024), null, "", "en", 0, true, 4096));
    }

    [TestMethod]
    public void SyntheticBriefsReachTheIntendedContextWithoutSurroundingText()
    {
        var contexts = Enum.GetValues<DraftContext>().ToDictionary(c => c, _ => 0);
        var unique = new HashSet<string>();
        foreach (string line in File.ReadLines(Path.Combine(AppContext.BaseDirectory, "blank-writing.jsonl")))
        {
            using var json = JsonDocument.Parse(line);
            var item = json.RootElement;
            var context = Enum.Parse<DraftContext>(item.GetProperty("context").GetString()!);
            string brief = item.GetProperty("brief").GetString()!;
            string locale = item.GetProperty("locale").GetString()!;
            string expected = item.GetProperty("expect").GetString()!;
            Assert.IsTrue(unique.Add(brief));
            Assert.IsFalse(string.IsNullOrWhiteSpace(expected));
            var request = DraftWriting.Request(DraftAction.Start, context, brief, null,
                "DO NOT SHARE", locale, 1, true, 4096);
            Assert.IsNotNull(request);
            Assert.AreEqual("draft", request.Operation);
            Assert.AreEqual(locale, request.Locale);
            Assert.AreEqual("", request.Passage);
            StringAssert.EndsWith(request.Instruction, brief);
            Assert.DoesNotContain("DO NOT SHARE", request.Instruction);
            Assert.DoesNotContain(expected, request.Instruction);
            if (context == DraftContext.Title) StringAssert.Contains(request.Instruction, "One line only.");
            if (context == DraftContext.Prompt) StringAssert.Contains(request.Instruction, "Do not perform the task.");
            contexts[context]++;
        }
        Assert.IsTrue(contexts.Values.All(count => count >= 10));
    }

    [TestMethod]
    public void BriefBudgetIncludesTheSelectedFormatAndQuestionWithoutTruncation()
    {
        foreach (var context in Enum.GetValues<DraftContext>())
        foreach (string? option in DraftWriting.Options(context).Append(null))
        foreach (bool multiline in new[] { true, false })
        {
            int count = DraftWriting.BriefLimit(context, option, multiline, 500);
            string brief = new string('x', count - 2) + "📝";
            var request = DraftWriting.Request(DraftAction.Start, context, brief, option, "", "en-US", 1, multiline, 500);
            Assert.IsNotNull(request);
            Assert.AreEqual(TypeOn.Inference.InferenceRequest.MaxInstructionLength, request.Instruction.Length);
            StringAssert.EndsWith(request.Instruction, brief);
            Assert.IsNull(DraftWriting.Request(DraftAction.Start, context, brief + "x", option, "", "en-US", 1, multiline, 500));
        }
    }

    [TestMethod]
    public void FollowUpUsesOnlyTheReviewedVersionAndTheNewInstruction()
    {
        var request = DraftWriting.Request(DraftAction.Revise, DraftContext.Email, "Use a warmer tone", null,
            "Edited text", "en-US", 3, true, 4096)!;
        Assert.AreEqual("rewrite", request.Operation);
        Assert.AreEqual("Edited text", request.Passage);
        Assert.Contains("Use a warmer tone", request.Instruction);
        Assert.IsNull(DraftWriting.Request(DraftAction.Revise, DraftContext.Email, " ", null, "Draft", "en", 1, true, 4096));
        Assert.IsNull(DraftWriting.Request(DraftAction.Revise, DraftContext.Email, "Polish", null, "", "en", 1, true, 4096));
    }

    [TestMethod]
    public void EditableStarterFieldsAreAllowedOnlyInPlainSeeds()
    {
        static string Payload(string seed, string label = "Create a brief") =>
            JsonSerializer.Serialize(new { version = 1, ideas = new[] { new { label, seed } } });
        foreach (string seed in new[] { "Write to [recipient] about [previous conversation].",
            "Explain [topic] to [audience].", "Décris [l’idée].", "लेख [विषय] के बारे में लिखें।" })
            Assert.AreEqual(seed, DraftWriting.ParseIdeas(Payload(seed)).Single().Seed);
        Assert.IsEmpty(DraftWriting.ParseIdeas(Payload("Use this", "[label]")));
        foreach (string seed in new[] { "[unfinished", "[a[b]]", "x]", "[]", "[ ]", "[text](link)", "![img]",
            "[ref][url]", "[a.b]", "text\u2028line", "text\u2029line", "[" + new string('a', 61) + "]" })
            Assert.IsEmpty(DraftWriting.ParseIdeas(Payload(seed)), seed);
    }

    [TestMethod]
    public void StarterSuggestionsAreBoundedPlainText()
    {
        const string idea = "{\"label\":\"Plan a trip\",\"seed\":\"List things to pack\"}";
        static string Payload(string entries) => "{\"version\":1,\"ideas\":[" + entries + "]}";
        Assert.HasCount(1, DraftWriting.ParseIdeas(Payload(idea)));
        foreach (string invalid in new[] { "invalid", "null", "[]", Payload(idea + "," + idea), Payload(idea.Replace("trip", "<a>")),
            Payload(idea.Replace("trip", "https://site")), Payload(idea.Replace("pack", "pack\\n")), Payload(idea.Replace("trip", new string('a', 55))),
            Payload(idea.Replace("{", "{\"run\":true,")), Payload(idea).Replace("1", "2") })
            Assert.IsEmpty(DraftWriting.ParseIdeas(invalid));
    }

    [TestMethod]
    public void RetainOnlyTwoPriorVersionsIncludingManualEdits()
    {
        var history = new DraftVersions();
        history.Remember("first");
        history.Remember("edited");
        history.Remember("edited");
        history.Remember("third");
        Assert.AreEqual("third", history.Back());
        Assert.AreEqual("edited", history.Back());
        Assert.IsNull(history.Back());
    }
}

public sealed partial class InferenceTests
{
    [TestMethod]
    public async Task DraftUsesDedicatedInstructionsWithoutToolsOrAttachedText()
    {
        using var http = new HttpClient(new ResponsesHandler(async (message, token) =>
        {
            using var body = JsonDocument.Parse(await message.Content!.ReadAsStringAsync(token));
            var root = body.RootElement;
            StringAssert.Contains(root.GetProperty("instructions").GetString()!, "Create a new draft");
            Assert.IsFalse(root.TryGetProperty("tools", out _));
            using var content = JsonDocument.Parse(root.GetProperty("input")[0].GetProperty("content").GetString()!);
            Assert.AreEqual("", content.RootElement.GetProperty("passage").GetString());
            return Response("completed", "output_text", "Design a reading app.");
        }));
        var request = DraftWriting.Request(DraftAction.Start, DraftContext.Prompt, "a reading app", null, "", "en", 0, true, 4096)!;
        var response = await ChatGptConnection.SendPlanResponse(http, "fixture-access-token", "fixture-model", request, CancellationToken.None);
        Assert.IsTrue(response?.Matches(request));
    }
}
