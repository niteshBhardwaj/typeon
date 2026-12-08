using TypeOn.Guides;
using TypeOn.Preferences;
using WritingAssistant.Engine;

namespace WritingAssistant;

public sealed partial class MainWindow
{
    private readonly GuideClient guides = new();

    private async Task<OrganizationGuide?> ReadGuide(PreferenceAccount account)
    {
        try
        {
            return await guides.Read(account, ReadKey(account), preferenceLifetime.Token).ConfigureAwait(false);
        }
        catch (Exception error) when (IsPreferenceError(error))
        {
            return null;
        }
    }

    private async Task<AnalysisResult> AnalyzeWithGuide(AnalysisRequest request, PreferenceAccount? account)
    {
        var guide = account is null ? null : await ReadGuide(account).ConfigureAwait(false);
        using var checker = new CheckerClient();
        return checker.Analyze(request with { OrganizationGuide = guide });
    }

    private async Task<bool> IsGuideCurrent(PreferenceAccount account, GuideFinding expected)
    {
        var fresh = await ReadGuide(account).ConfigureAwait(false);
        return fresh?.Version == expected.Version && fresh.Organization == expected.Organization && fresh.Group == expected.Group;
    }
}
