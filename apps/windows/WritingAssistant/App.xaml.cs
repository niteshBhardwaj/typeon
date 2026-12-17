using Microsoft.UI.Xaml;
using System.IO.MemoryMappedFiles;
using TypeOn.Preferences;
using WritingAssistant.Focus;

namespace WritingAssistant;

public partial class App : Application
{
    private MainWindow? window;
    private bool released;
    private readonly string preferencesPath;
    private readonly string ownerName;
    private MemoryMappedFile? profileOwner;
    private readonly EventWaitHandle reopen;
    private RegisteredWaitHandle? reopenWait;

    private void ReleaseInstance()
    {
        released = true;
        reopenWait?.Unregister(null);
        reopenWait = null;
        profileOwner?.Dispose();
        profileOwner = null;
    }

    internal App(EventWaitHandle reopen, string preferencesPath, string ownerName)
    {
        this.reopen = reopen;
        this.preferencesPath = preferencesPath;
        this.ownerName = ownerName;
        InitializeComponent();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        string[] arguments = Environment.GetCommandLineArgs();
        string[] excludedApps = AppExclusions.Normalize(arguments
            .Where(argument => argument.StartsWith("--exclude-app=", StringComparison.Ordinal))
            .SelectMany(argument => argument["--exclude-app=".Length..].Split(',')));
        string? traceArgument = arguments.FirstOrDefault(argument => argument.StartsWith("--focus-trace=", StringComparison.Ordinal));
        string? exclusionsArgument = arguments.FirstOrDefault(argument => argument.StartsWith("--exclusions-file=", StringComparison.Ordinal));
        string exclusionsPath = exclusionsArgument is null ? Path.Combine(Program.Storage, "app-exclusions.json") :
            exclusionsArgument["--exclusions-file=".Length..];
        var trace = traceArgument is null ? null : new FocusTrace(traceArgument["--focus-trace=".Length..]);
        try
        {
            PublishProfileOwner(ownerName, trace);
            var domains = new DomainExclusions(arguments.Where(argument => argument.StartsWith("--exclude-domain=", StringComparison.Ordinal))
                .SelectMany(argument => argument["--exclude-domain=".Length..].Split(',', StringSplitOptions.RemoveEmptyEntries)));
            SensitiveData redact = SensitiveData.None;
            foreach (string value in arguments.Where(argument => argument.StartsWith("--redact=", StringComparison.Ordinal)))
            {
                if (!Enum.TryParse(value["--redact=".Length..], true, out SensitiveData categories) ||
                    (categories & ~ContentRedaction.All) != 0)
                    throw new ArgumentException("Invalid redaction categories.");
                redact |= categories;
            }
            window = new MainWindow(new AppExclusions(exclusionsPath), excludedApps, trace, preferencesPath,
                checkingEnabled: !arguments.Contains("--checking-off", StringComparer.Ordinal), domains, redact,
                reviewTaskbarForQa: arguments.Contains("--qa-review-window", StringComparer.Ordinal),
                draftOnlyForQa: arguments.Contains("--qa-draft-only", StringComparer.Ordinal),
                testEditorOnly: arguments.Contains("--qa-test-editor-only", StringComparer.Ordinal));
            window.Closed += (_, _) => ReleaseInstance();
            var queue = window.DispatcherQueue;
            reopenWait = ThreadPool.RegisterWaitForSingleObject(reopen, (_, _) =>
            {
                queue.TryEnqueue(() =>
                {
                    if (!released)
                        window.ReopenLauncher();
                });
            }, null, Timeout.Infinite, executeOnlyOnce: false);
            window.InitializeTray();
            if (arguments.Contains("--workspace", StringComparer.Ordinal))
                window.OpenWorkspace();
            else if (arguments.Contains("--write", StringComparer.Ordinal))
                window.OpenWritingDesk();
        }
        catch (Exception error)
        {
            ReleaseInstance();
            trace?.Policy("AppLaunchFailed", error is Microsoft.UI.Xaml.Markup.XamlParseException
                ? $"{error.GetType().Name}: {error.Message.Replace('\r', ' ').Replace('\n', ' ')}"
                : error.GetType().Name);
            trace?.Dispose();
            throw;
        }
    }

    private void PublishProfileOwner(string ownerName, FocusTrace? trace)
    {
        try
        {
            profileOwner = MemoryMappedFile.CreateOrOpen(ownerName, sizeof(int));
            using var owner = profileOwner.CreateViewAccessor(0, sizeof(int));
            owner.Write(0, Environment.ProcessId);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // Foreground permission transfer is optional. Keep the reopen signal available.
            profileOwner?.Dispose();
            profileOwner = null;
            trace?.Policy("ProfileActivationUnavailable", error.GetType().Name);
        }
    }
}
