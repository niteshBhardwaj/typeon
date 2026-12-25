using Microsoft.VisualStudio.TestTools.UnitTesting;
using TypeOn.Preferences;
using WritingAssistant.Engine;

namespace WritingAssistant.Tests;

[TestClass]
public sealed class SelectionTabsTests
{
    [TestMethod]
    public void CompactToolbarKeepsThreePrimaryActionsAndAllOtherCommands()
    {
        CollectionAssert.AreEqual(new[] { SelectionAction.Improve, SelectionAction.Rephrase, SelectionAction.Tone },
            SelectionTabs.Default.Take(SelectionTabs.VisibleCount).Select(tab => tab.Action).ToArray());
        CollectionAssert.AreEquivalent(new[] { SelectionAction.Translate, SelectionAction.Proofread, SelectionAction.Shorten },
            SelectionTabs.Default.Skip(SelectionTabs.VisibleCount).Select(tab => tab.Action).ToArray());
    }

    [TestMethod]
    public void SavesTabOrderAndPromptsAndRestoresMissingBuiltInTabs()
    {
        string directory = Directory.CreateTempSubdirectory("typeon-selection-tabs-").FullName;
        try
        {
            string path = Path.Combine(directory, "selection-tabs.json");
            CollectionAssert.AreEqual(SelectionTabs.Default.ToArray(), SelectionTabs.Load(path));
            var custom = new SelectionTab(SelectionAction.Custom, "Plain language", "Use simple words.\nKeep the meaning.");
            var builtIn = SelectionTabs.Default.Single(tab => tab.Action == SelectionAction.Shorten);
            SelectionTabs.Save(path, [builtIn, custom, .. SelectionTabs.Default.Where(tab => tab != builtIn)]);
            CollectionAssert.AreEqual(
                new[] { builtIn, custom }.Concat(SelectionTabs.Default.Where(tab => tab != builtIn)).ToArray(),
                SelectionTabs.Load(path));

            PreferenceFiles.Save(path, new[]
            {
                builtIn with { Name = "Edited built-in name", Prompt = "Edited built-in prompt" },
                custom,
                custom with { Name = "plain language", Prompt = "Duplicate" },
                custom with { Name = "Empty prompt", Prompt = "" },
            });
            CollectionAssert.AreEqual(
                new[] { builtIn, custom }.Concat(SelectionTabs.Default.Where(tab => tab != builtIn)).ToArray(),
                SelectionTabs.Load(path));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [TestMethod]
    public void BuiltInPromptsMatchTheSelectionWritingInstructions()
    {
        Assert.AreEqual(SelectionWriting.Prompt(RewriteStyle.Improve, null), SelectionTabs.PromptFor(SelectionAction.Improve));
        Assert.AreEqual(SelectionWriting.Prompt(RewriteStyle.Rephrase, null), SelectionTabs.PromptFor(SelectionAction.Rephrase));
        Assert.Contains("the selected language", SelectionTabs.PromptFor(SelectionAction.Translate));
        Assert.Contains(ParagraphRewrite.ProofreadInstruction, SelectionTabs.PromptFor(SelectionAction.Proofread));
        foreach (var tone in Enum.GetValues<TonePreset>())
            Assert.Contains(SelectionTone.Instruction(tone), SelectionTabs.PromptFor(SelectionAction.Tone));
    }
}
