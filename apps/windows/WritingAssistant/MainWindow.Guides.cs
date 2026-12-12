using TypeOn.Guides;
using TypeOn.Preferences;
using WritingAssistant.Engine;

namespace WritingAssistant;

public sealed partial class MainWindow
{
    private readonly GuideClient guides = new();

    private async Task<OrganizationGuide?> ReadGuide(PreferenceAccount account, CancellationToken cancellation = default)
    {
        try
        {
            using var linked = cancellation.CanBeCanceled
                ? CancellationTokenSource.CreateLinkedTokenSource(preferenceLifetime.Token, cancellation) : null;
            var token = linked?.Token ?? preferenceLifetime.Token;
            token.ThrowIfCancellationRequested();
            return await guides.Read(account, ReadKey(account), token).ConfigureAwait(false);
        }
        catch (Exception error) when (IsPreferenceError(error))
        {
            return null;
        }
    }

    private async Task<AnalysisResult> AnalyzeWithGuide(AnalysisRequest request, PreferenceAccount? account,
        CancellationToken cancellation = default)
    {
        var guide = account is null ? null : await ReadGuide(account, cancellation).ConfigureAwait(false);
        cancellation.ThrowIfCancellationRequested();
        using var checker = new CheckerClient();
        return checker.Analyze(request with { OrganizationGuide = guide });
    }

    private async Task<bool> IsGuideCurrent(PreferenceAccount account, GuideFinding expected)
    {
        var fresh = await ReadGuide(account).ConfigureAwait(false);
        return fresh?.Version == expected.Version && fresh.Organization == expected.Organization && fresh.Group == expected.Group;
    }
}
