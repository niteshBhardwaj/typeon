using Microsoft.VisualStudio.TestTools.UnitTesting;
using WritingAssistant.Engine;

namespace WritingAssistant.Tests;

[TestClass]
public sealed class WorkspaceWritingAgentsTests
{
    [TestMethod]
    public void HumanizerKeepsConditionsNegationQuantitiesNamesAndQuotedWording()
    {
        const string draft = "In the event that Amina approves, we will not ship 12 crates prior to June 15. Her note said “we will wait”.";
        var review = Evaluate(WritingAgent.Humanizer, draft);
        Assert.AreEqual("If Amina approves, we’ll not ship 12 crates before June 15. Her note said “we will wait”.", review.Replacement);
        Assert.AreEqual("If Amina approves, we will not ship 12 crates before June 15. Her note said “we will wait”.",
            Evaluate(WritingAgent.Humanizer, draft, option: 1).Replacement);
    }

    [TestMethod]
    public void ParaphraserPreservesOrderUnitsAndLinks()
    {
        const string draft = "With regard to Luis Chen’s order, reserve 4 seats at €25 each before June 15. See https://example.test/prior-to.";
        Assert.AreEqual("About Luis Chen’s order, reserve 4 seats at €25 each before June 15. See https://example.test/prior-to.",
            Evaluate(WritingAgent.Paraphraser, draft).Replacement);
        Assert.AreEqual("We will send Maya 4 samples by Friday.",
            Evaluate(WritingAgent.Paraphraser, "We’ll send Maya 4 samples by Friday.", option: 1).Replacement);
        Assert.IsNull(Evaluate(WritingAgent.Paraphraser, "Luis already reserved 4 seats.").Replacement);
    }

    [TestMethod]
    public void ReaderReactionsLabelSimulationAndAskAudienceSpecificQuestions()
    {
        const string draft = "We need the SLA in order to confirm 4 seats by June 15.";
        var teammate = Evaluate(WritingAgent.ReaderReactions, draft);
        var manager = Evaluate(WritingAgent.ReaderReactions, draft, (int)ReaderAudience.Manager);
        var customer = Evaluate(WritingAgent.ReaderReactions, draft, (int)ReaderAudience.Customer);
        StringAssert.Contains(teammate.Feedback, "Simulated reaction · Teammate");
        StringAssert.Contains(teammate.Feedback, "who owns it");
        StringAssert.Contains(manager.Feedback, "decision or approval");
        StringAssert.Contains(customer.Feedback, "How does this affect me");
        StringAssert.Contains(customer.Feedback, "“SLA”");
        Assert.AreEqual("We need the SLA to confirm 4 seats by June 15.", customer.Replacement);
        Assert.IsNull(Evaluate(WritingAgent.ReaderReactions, "Amina sent four quotes.").Replacement);
    }

    [TestMethod]
    [DataRow(ResumeSection.Experience, "Employer: Northwind Labs\rRole: Technician\rDates: 2021–2024\rAchievement: Cut errors by 12%.",
        "Technician — Northwind Labs\r2021–2024\r• Cut errors by 12%.")]
    [DataRow(ResumeSection.Education, "Institution: River College\rDegree: BS in Physics\rDates: 2017–2021",
        "BS in Physics — River College\r2017–2021")]
    [DataRow(ResumeSection.Certification, "Credential: Cloud A: Level II\rIssuer: Example Institute\rDate: May 2024",
        "Cloud A: Level II — Example Institute\rMay 2024")]
    public void ResumeUsesOnlySuppliedFacts(ResumeSection section, string draft, string expected)
    {
        var review = Evaluate(WritingAgent.Resume, draft, (int)section);
        Assert.AreEqual(expected, review.Replacement);
        Assert.AreEqual("Drafted from the supplied facts.", review.Feedback);
    }

    [TestMethod]
    public void ResumeReportsGapsAndRefusesAmbiguousOrUnknownFields()
    {
        const string partial = "Role: Technician\rEmployer: Northwind Labs\rDates:";
        Assert.AreEqual("Technician — Northwind Labs", Evaluate(WritingAgent.Resume, partial).Replacement);
        StringAssert.Contains(Evaluate(WritingAgent.Resume, partial).Feedback, "Dates, Achievement");
        Assert.IsNull(Evaluate(WritingAgent.Resume, partial + "\rEmployer: Another Company").Replacement);
        Assert.IsNull(Evaluate(WritingAgent.Resume, partial + "\rSalary: €75000").Replacement);
        Assert.IsNull(Evaluate(WritingAgent.Resume, "Role: ").Replacement);
    }

    [TestMethod]
    public void ScopeUsesUtf16AndRejectsChangedPassageRevisionOrRepeatedApply()
    {
        const string draft = "📌 Draft A\r\nPrior to noon we will tell Li.\r\nPrior to noon we will tell Li.";
        var ranges = WorkspaceWritingAgents.Passages(draft, WritingAgent.Humanizer);
        Assert.HasCount(3, ranges);
        Assert.AreEqual("📌 Draft A\r\n".Length, ranges[1].Start);
        var review = WorkspaceWritingAgents.Review(WritingAgent.Humanizer, draft, ranges[1], 8, 0);
        Assert.IsTrue(review.CanApply(draft, ranges[1], 8));
        Assert.IsFalse(review.CanApply(draft, ranges[2], 8));
        Assert.IsFalse(review.CanApply(draft, ranges[1], 9));
        Assert.IsFalse(review.CanApply(draft.Replace("noon", "dusk"), ranges[1], 8));
        string applied = draft[..review.Range.Start] + review.Replacement + draft[review.Range.End..];
        Assert.AreEqual("📌 Draft A\r\nBefore noon we’ll tell Li.\r\nPrior to noon we will tell Li.", applied);
        Assert.IsFalse(review.CanApply(applied, ranges[1], 8));
    }

    [TestMethod]
    public void ResumeGroupsMultipleLabeledLinesAndKeepsAdjacentEntriesSeparate()
    {
        const string first = "Role: Technician\r\nEmployer: Northwind Labs";
        const string second = "Role: Intern\r\nEmployer: Southwind";
        var entries = WorkspaceWritingAgents.Passages(first + "\r\n \r\n" + second, WritingAgent.Resume);
        CollectionAssert.AreEqual(new AgentPassage[] { new(0, first.Length), new(first.Length + 5, second.Length) }, entries);
    }

    private static AgentReview Evaluate(WritingAgent agent, string draft, int option = 0) =>
        WorkspaceWritingAgents.Review(agent, draft, new(0, draft.Length), 1, option);
}
