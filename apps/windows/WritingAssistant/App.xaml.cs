using Microsoft.UI.Xaml;
using TypeOn.Preferences;
using WritingAssistant.Focus;

namespace WritingAssistant;

public partial class App : Application
{
    private MainWindow? window;

    public App() => InitializeComponent();

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        string[] arguments = Environment.GetCommandLineArgs();
        string[] excludedApps = AppExclusions.Normalize(arguments
            .Where(argument => argument.StartsWith("--exclude-app=", StringComparison.Ordinal))
            .SelectMany(argument => argument["--exclude-app=".Length..].Split(',')));
        string storage = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TypeOn");
        string? traceArgument = arguments.FirstOrDefault(argument => argument.StartsWith("--focus-trace=", StringComparison.Ordinal));
        var trace = traceArgument is null ? null : new FocusTrace(traceArgument["--focus-trace=".Length..]);
        string? anchorArgument = arguments.FirstOrDefault(argument => argument.StartsWith("--badge-anchors=", StringComparison.Ordinal));
        string anchorPath = anchorArgument is null
            ? Path.Combine(storage, "badge-anchors.json")
            : anchorArgument["--badge-anchors=".Length..];
        string? exclusionsArgument = arguments.FirstOrDefault(argument => argument.StartsWith("--exclusions-file=", StringComparison.Ordinal));
        string exclusionsPath = exclusionsArgument is null ? Path.Combine(storage, "app-exclusions.json") :
            exclusionsArgument["--exclusions-file=".Length..];
        string? preferencesArgument = arguments.FirstOrDefault(argument => argument.StartsWith("--preferences-dir=", StringComparison.Ordinal));
        string preferencesPath = preferencesArgument is null ? Path.Combine(storage, "preferences") :
            preferencesArgument["--preferences-dir=".Length..];
        try
        {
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
            window = new MainWindow(new AppExclusions(exclusionsPath), excludedApps, anchorPath, trace, preferencesPath,
                checkingEnabled: !arguments.Contains("--checking-off", StringComparer.Ordinal), domains, redact,
                reviewTaskbarForQa: arguments.Contains("--qa-review-window", StringComparer.Ordinal));
            window.Activate();
            window.InitializeTray();
            if (arguments.Contains("--workspace", StringComparer.Ordinal))
                window.OpenWorkspace();
        }
        catch (Exception error)
        {
            trace?.Policy("AppLaunchFailed", error is Microsoft.UI.Xaml.Markup.XamlParseException
                ? $"{error.GetType().Name}: {error.Message.Replace('\r', ' ').Replace('\n', ' ')}"
                : error.GetType().Name);
            trace?.Dispose();
            throw;
        }
    }
}
