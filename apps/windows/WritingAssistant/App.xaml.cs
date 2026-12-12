using Microsoft.UI.Xaml;
using System.Security.Cryptography;
using System.Text;
using TypeOn.Preferences;
using WritingAssistant.Focus;

namespace WritingAssistant;

public partial class App : Application
{
    private MainWindow? window;
    private Mutex? instance;

    public App() => InitializeComponent();

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        string[] arguments = Environment.GetCommandLineArgs();
        string[] excludedApps = AppExclusions.Normalize(arguments
            .Where(argument => argument.StartsWith("--exclude-app=", StringComparison.Ordinal))
            .SelectMany(argument => argument["--exclude-app=".Length..].Split(',')));
        string storage = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TypeOn");
        string? traceArgument = arguments.FirstOrDefault(argument => argument.StartsWith("--focus-trace=", StringComparison.Ordinal));
        string? exclusionsArgument = arguments.FirstOrDefault(argument => argument.StartsWith("--exclusions-file=", StringComparison.Ordinal));
        string exclusionsPath = exclusionsArgument is null ? Path.Combine(storage, "app-exclusions.json") :
            exclusionsArgument["--exclusions-file=".Length..];
        string? preferencesArgument = arguments.FirstOrDefault(argument => argument.StartsWith("--preferences-dir=", StringComparison.Ordinal));
        string preferencesPath = preferencesArgument is null ? Path.Combine(storage, "preferences") :
            preferencesArgument["--preferences-dir=".Length..];
        string profile = Path.TrimEndingDirectorySeparator(Path.GetFullPath(preferencesPath)).ToUpperInvariant();
        string identity = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(profile)));
        instance = new Mutex(initiallyOwned: false, $@"Local\TypeOn.Desktop.{identity}", out bool firstInstance);
        if (!firstInstance)
        {
            instance.Dispose();
            instance = null;
            Exit();
            return;
        }

        var trace = traceArgument is null ? null : new FocusTrace(traceArgument["--focus-trace=".Length..]);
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
            window = new MainWindow(new AppExclusions(exclusionsPath), excludedApps, trace, preferencesPath,
                checkingEnabled: !arguments.Contains("--checking-off", StringComparer.Ordinal), domains, redact,
                reviewTaskbarForQa: arguments.Contains("--qa-review-window", StringComparer.Ordinal));
            window.Closed += (_, _) =>
            {
                instance?.Dispose();
                instance = null;
            };
            window.InitializeTray();
            if (arguments.Contains("--workspace", StringComparer.Ordinal))
                window.OpenWorkspace();
        }
        catch (Exception error)
        {
            instance?.Dispose();
            instance = null;
            trace?.Policy("AppLaunchFailed", error is Microsoft.UI.Xaml.Markup.XamlParseException
                ? $"{error.GetType().Name}: {error.Message.Replace('\r', ' ').Replace('\n', ' ')}"
                : error.GetType().Name);
            trace?.Dispose();
            throw;
        }
    }
}
