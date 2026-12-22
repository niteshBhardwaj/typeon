using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using System.Runtime.CompilerServices;
using System.ComponentModel;
using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace WritingAssistant;

internal static class Program
{
    // Separate from --focus-trace. Only fixed lifecycle events reach this sink.
    internal enum LifetimeEvent { Starting, Ready, Quit, WindowClose, Closed, DispatcherReturned, StartupFailed, UnhandledException }
    private static FocusTrace? lifetime;
    internal static void RecordLifetime(LifetimeEvent phase) => lifetime?.Policy(phase.ToString());

    internal static string Storage => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TypeOn");

    [STAThread]
    private static void Main(string[] arguments)
    {
        string? preferencesArgument = arguments.FirstOrDefault(argument => argument.StartsWith("--preferences-dir=", StringComparison.Ordinal));
        string preferencesPath = preferencesArgument is null ? Path.Combine(Storage, "preferences") :
            preferencesArgument["--preferences-dir=".Length..];
        string profile = Path.TrimEndingDirectorySeparator(Path.GetFullPath(preferencesPath)).ToUpperInvariant();
        string identity = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(profile)));
        // Create the signal before taking the instance lock so a launch during
        // startup is retained. The signal carries no arguments or draft data.
        using var reopen = new EventWaitHandle(false, EventResetMode.AutoReset, $@"Local\TypeOn.Reopen.{identity}");
        using var instance = new Mutex(initiallyOwned: false, $@"Local\TypeOn.Desktop.{identity}", out bool firstInstance);
        string ownerName = $@"Local\TypeOn.Owner.{identity}";
        if (!firstInstance)
        {
            AllowProfileActivation(ownerName);
            reopen.Set();
            return;
        }

        const string option = "--lifetime-log=";
        if (arguments.FirstOrDefault(arg => arg.StartsWith(option, StringComparison.Ordinal)) is { } log)
        {
            try { lifetime = new FocusTrace(log[option.Length..]); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                // Diagnostics must never prevent a launch or overwrite an existing file.
            }
        }
        using (lifetime)
        {
            if (lifetime is not null)
                AppDomain.CurrentDomain.UnhandledException += (_, _) =>
                {
                    RecordLifetime(LifetimeEvent.UnhandledException);
                    lifetime?.Dispose();
                };
            RecordLifetime(LifetimeEvent.Starting);
            StartDesktop(reopen, preferencesPath, ownerName);
            RecordLifetime(LifetimeEvent.DispatcherReturned);
        }
    }

    // Keep XAML initialization off the repeat-launch path. Main owns the
    // profile handles for the entire lifetime of the dispatcher.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void StartDesktop(EventWaitHandle reopen, string preferencesPath, string ownerName)
    {
        WinRT.ComWrappersSupport.InitializeComWrappers();
        Application.Start(_ =>
        {
            var context = new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread());
            SynchronizationContext.SetSynchronizationContext(context);
            new App(reopen, preferencesPath, ownerName);
        });
    }

    // Windows can grant the newly launched process foreground rights without
    // granting them to the already-running instance. Pass them only to the
    // matching TypeOn binary in this session. The reopen signal works either way.
    private static void AllowProfileActivation(string ownerName)
    {
        try
        {
            using var map = MemoryMappedFile.OpenExisting(ownerName, MemoryMappedFileRights.Read);
            using var view = map.CreateViewAccessor(0, sizeof(int), MemoryMappedFileAccess.Read);
            int id = view.ReadInt32(0);
            if (id <= 0)
                return;
            using var owner = Process.GetProcessById(id);
            using var current = Process.GetCurrentProcess();
            if (owner.SessionId == current.SessionId && Environment.ProcessPath is { } path &&
                path.Equals(owner.MainModule?.FileName, StringComparison.OrdinalIgnoreCase))
                AllowSetForegroundWindow(id);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException
            or InvalidOperationException or Win32Exception)
        {
            // The first instance may still be starting, closing or running an older version.
        }
    }

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);
}
