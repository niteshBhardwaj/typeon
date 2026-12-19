using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using WritingAssistant.Badge;
using WritingAssistant.Engine;

namespace WritingAssistant;

internal enum TrayCommand : uint
{
    Open = 1,
    Enable,
    Pause,
    Settings,
    Quit,
    Review,
    Snippets,
    CreateSnippet,
    Rewrite,
    Chat,
    ChatAtFocus,
    Workspace,
    ReviewDocument,
    ReviewAtCaret,
    NextIssue,
    PreviousIssue,
    UndoInlineDismiss,
}

internal sealed class TrayIcon : IDisposable
{
    private const uint IconId = 1;
    private const int AlternateReviewId = 1;
    private const int ErrorHotkeyAlreadyRegistered = 1409;
    private const uint CallbackMessage = 0x8001;
    private const uint WmContextMenu = 0x007b;
    private const uint WmHotkey = 0x0312;
    private const uint WmWtsSessionChange = 0x02B1;
    private const uint NinSelect = 0x0400;
    private const uint NinKeySelect = 0x0401;
    private const uint NimAdd = 0;
    private const uint NimModify = 1;
    private const uint NimDelete = 2;
    private const uint NimSetFocus = 3;
    private const uint NimSetVersion = 4;
    private const uint NifMessage = 0x01;
    private const uint NifIcon = 0x02;
    private const uint NifTip = 0x04;
    private const uint NifInfo = 0x10;
    private const uint NifShowTip = 0x80;
    private const uint TpmRightButton = 0x02;
    private const uint TpmReturnCommand = 0x0100;
    private const uint MfSeparator = 0x0800;
    private const uint ModNoRepeat = 0x4000;

    private readonly nint window;
    private readonly Action<TrayCommand> onCommand;
    private readonly SubclassProcedure subclass;
    private readonly ShortcutBindings shortcuts;
    private readonly uint taskbarCreated = RegisterWindowMessage("TaskbarCreated");
    private bool hasSubclass;
    private Action<Microsoft.Win32.SessionSwitchReason>? sessionChanged;
    private readonly DispatcherQueueTimer retry;
    private readonly TrayRegistration registration = new();
    public event Action? RegistrationUpdated;

    public bool IsRegistered => hasSubclass && registration.IsRegistered;
    public bool HasAlternateReview { get; private set; }

    private TrayIcon(nint window, Action<TrayCommand> onCommand)
    {
        this.window = window;
        this.onCommand = onCommand;
        subclass = ProcessMessage;
        retry = DispatcherQueue.GetForCurrentThread().CreateTimer();
        retry.IsRepeating = false;
        retry.Tick += RetryRegistration;
        shortcuts = new(RegisterShortcut, id => UnregisterHotKey(window, id));
    }

    public static TrayIcon? TryCreate(nint window, Action<TrayCommand> onCommand, ShortcutPreferences preferences, bool reviewForQa)
    {
        var icon = new TrayIcon(window, onCommand);
        icon.hasSubclass = SetWindowSubclass(window, icon.subclass, IconId, 0);
        // Hotkeys only need the window subclass. Explorer may still be starting.
        if (icon.hasSubclass)
        {
            icon.RegisterOrRetry();
            if (!reviewForQa)
                icon.HasAlternateReview = icon.RegisterShortcut(AlternateReviewId, ShortcutPreferences.AlternateReview) == ShortcutChange.Applied;
            foreach (ShortcutAction action in preferences.Actions)
            {
                if (preferences.Get(action) is { } chord)
                    icon.shortcuts.Change(action, chord, () => true);
            }
            return icon;
        }

        icon.Dispose();
        return null;
    }

    public ShortcutChord? ActiveShortcut(ShortcutAction action) => shortcuts.Active(action);

    public ShortcutChange ChangeShortcut(ShortcutAction action, ShortcutChord? chord, Func<bool> save) =>
        shortcuts.Change(action, chord, save);

    private ShortcutChange RegisterShortcut(int id, ShortcutChord chord)
    {
        if (RegisterHotKey(window, id, ModNoRepeat | (uint)chord.Modifiers, chord.Key))
            return ShortcutChange.Applied;
        return Marshal.GetLastPInvokeError() == ErrorHotkeyAlreadyRegistered ? ShortcutChange.InUse : ShortcutChange.Unavailable;
    }

    private NotifyIconData IconData() => new()
    {
        Size = (uint)Marshal.SizeOf<NotifyIconData>(),
        Window = window,
        Id = IconId,
        Tip = "TypeOn Writing Assistant",
        Info = "",
        InfoTitle = "",
    };

    private void RetryRegistration(DispatcherQueueTimer sender, object args)
    {
        if (hasSubclass && !IsRegistered)
            RegisterOrRetry();
    }

    // A restarted shell may have lost our icon without delivering TaskbarCreated.
    public void RefreshRegistration()
    {
        if (hasSubclass)
            RegisterOrRetry();
    }

    private void RegisterOrRetry(bool shellRestarted = false)
    {
        retry.Stop();
        bool wasRegistered = IsRegistered;
        if (registration.RecordAttempt(Register(), shellRestarted) is { } delay)
        {
            retry.Interval = delay;
            retry.Start();
        }
        if (shellRestarted || wasRegistered != IsRegistered)
            RegistrationUpdated?.Invoke();
    }

    private bool Register()
    {
        NotifyIconData data = IconData();
        data.Flags = NifMessage | NifIcon | NifTip | NifShowTip;
        data.Callback = CallbackMessage;
        data.Icon = LoadIcon(0, 32512); // IDI_APPLICATION is a shared system icon.
        // A taskbar broadcast can also arrive while the original icon still exists.
        uint first = IsRegistered ? NimModify : NimAdd;
        uint fallback = IsRegistered ? NimAdd : NimModify;
        if (data.Icon == 0 || (!ShellNotifyIcon(first, ref data) && !ShellNotifyIcon(fallback, ref data)))
            return false;

        data.Version = 4;
        if (ShellNotifyIcon(NimSetVersion, ref data))
            return true;

        ShellNotifyIcon(NimDelete, ref data);
        return false;
    }

    public bool ListenForSessionChanges(Action<Microsoft.Win32.SessionSwitchReason> handler)
    {
        // Register the application's own HWND for this session only. This
        // remains active even when Explorer is recreating the tray icon.
        const uint notifyForThisSession = 0;
        if (!hasSubclass || !WTSRegisterSessionNotification(window, notifyForThisSession)) return false;
        sessionChanged = handler;
        return true;
    }

    private nint ProcessMessage(nint hwnd, uint message, nuint wparam, nint lparam, nuint id, nuint reference)
    {
        if (message == WmWtsSessionChange)
            sessionChanged?.Invoke((Microsoft.Win32.SessionSwitchReason)(int)wparam);
        if (message == CallbackMessage && IsRegistered && (((uint)lparam >> 16) & 0xffff) == IconId)
        {
            switch ((uint)lparam & 0xffff)
            {
                case NinSelect:
                case NinKeySelect:
                    onCommand(TrayCommand.Open);
                    break;
                case WmContextMenu:
                    ShowMenu((short)wparam, (short)(wparam >> 16));
                    break;
            }
            return 0;
        }

        if (message == WmHotkey)
        {
            ShortcutAction? action = wparam == AlternateReviewId && HasAlternateReview
                ? ShortcutAction.Review : shortcuts.ActionFor((int)wparam);
            TrayCommand? command = action switch
            {
                ShortcutAction.Review => TrayCommand.Review,
                ShortcutAction.ReviewDocument => TrayCommand.ReviewDocument,
                ShortcutAction.ReviewAtCaret => TrayCommand.ReviewAtCaret,
                ShortcutAction.NextIssue => TrayCommand.NextIssue,
                ShortcutAction.PreviousIssue => TrayCommand.PreviousIssue,
                ShortcutAction.UndoInlineDismiss => TrayCommand.UndoInlineDismiss,
                ShortcutAction.PickSnippet => TrayCommand.Snippets,
                ShortcutAction.CreateSnippet => TrayCommand.CreateSnippet,
                ShortcutAction.Rewrite => TrayCommand.Rewrite,
                ShortcutAction.ChatWithSelection => TrayCommand.ChatAtFocus,
                _ => null,
            };
            if (command is { } hotkeyCommand)
                onCommand(hotkeyCommand);
            return 0;
        }

        if (taskbarCreated != 0 && message == taskbarCreated)
        {
            RegisterOrRetry(shellRestarted: true);
        }
        return DefSubclassProc(hwnd, message, wparam, lparam);
    }

    private void ShowMenu(int x, int y)
    {
        nint menu = CreatePopupMenu();
        if (menu == 0)
            return;

        try
        {
            AppendMenu(menu, 0, (uint)TrayCommand.Open, "Open TypeOn");
            AppendMenu(menu, 0, (uint)TrayCommand.Enable, "Enable checking");
            AppendMenu(menu, 0, (uint)TrayCommand.Pause, "Pause for one hour");
            AppendMenu(menu, 0, (uint)TrayCommand.Settings, "Settings");
            AppendMenu(menu, 0, (uint)TrayCommand.Snippets, "Snippets");
            AppendMenu(menu, 0, (uint)TrayCommand.Chat, "Open chat");
            AppendMenu(menu, 0, (uint)TrayCommand.Workspace, "Open workspace");
            AppendMenu(menu, MfSeparator, 0, null);
            AppendMenu(menu, 0, (uint)TrayCommand.Quit, "Quit");
            SetForegroundWindow(window);
            uint selected = TrackPopupMenu(menu, TpmRightButton | TpmReturnCommand, x, y, 0, window, 0);
            PostMessage(window, 0, 0, 0); // Let the menu dismiss normally on subsequent invocations.
            NotifyIconData data = IconData();
            ShellNotifyIcon(NimSetFocus, ref data);
            if (selected != 0)
                onCommand((TrayCommand)selected);
        }
        finally
        {
            DestroyMenu(menu);
        }
    }

    public void Notify(string title, string message)
    {
        if (!IsRegistered)
            return;
        var data = IconData();
        data.Flags = NifInfo;
        data.Info = message;
        data.InfoTitle = title;
        data.InfoFlags = 1; // NIIF_INFO
        ShellNotifyIcon(NimModify, ref data);
    }

    public void Dispose()
    {
        if (sessionChanged is not null)
        {
            sessionChanged = null;
            WTSUnRegisterSessionNotification(window);
        }
        retry.Stop();
        retry.Tick -= RetryRegistration;
        RegistrationUpdated = null;
        if (IsRegistered)
        {
            NotifyIconData data = IconData();
            ShellNotifyIcon(NimDelete, ref data);
        }
        shortcuts.Dispose();
        if (HasAlternateReview)
        {
            UnregisterHotKey(window, AlternateReviewId);
            HasAlternateReview = false;
        }
        if (hasSubclass)
        {
            RemoveWindowSubclass(window, subclass, IconId);
            hasSubclass = false;
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public uint Size;
        public nint Window;
        public uint Id;
        public uint Flags;
        public uint Callback;
        public nint Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Tip;
        public uint State;
        public uint StateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Info;
        public uint Version;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string InfoTitle;
        public uint InfoFlags;
        public Guid Guid;
        public nint BalloonIcon;
    }

    private delegate nint SubclassProcedure(nint hwnd, uint message, nuint wparam, nint lparam, nuint id, nuint reference);

    [DllImport("wtsapi32.dll", ExactSpelling = true)]
    private static extern bool WTSRegisterSessionNotification(nint hwnd, uint flags);

    [DllImport("wtsapi32.dll", ExactSpelling = true)]
    private static extern bool WTSUnRegisterSessionNotification(nint hwnd);

    [DllImport("shell32.dll", EntryPoint = "Shell_NotifyIconW", ExactSpelling = true)]
    private static extern bool ShellNotifyIcon(uint message, ref NotifyIconData data);

    [DllImport("comctl32.dll", ExactSpelling = true)]
    private static extern bool SetWindowSubclass(nint hwnd, SubclassProcedure proc, nuint id, nuint reference);

    [DllImport("comctl32.dll", ExactSpelling = true)]
    private static extern bool RemoveWindowSubclass(nint hwnd, SubclassProcedure proc, nuint id);

    [DllImport("comctl32.dll", ExactSpelling = true)]
    private static extern nint DefSubclassProc(nint hwnd, uint message, nuint wparam, nint lparam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessage(string message);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint LoadIcon(nint instance, nint resource);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern bool RegisterHotKey(nint hwnd, int id, uint modifiers, uint key);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool UnregisterHotKey(nint hwnd, int id);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint CreatePopupMenu();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool AppendMenu(nint menu, uint flags, nuint item, string? text);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint TrackPopupMenu(nint menu, uint flags, int x, int y, int reserved, nint hwnd, nint rect);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool SetForegroundWindow(nint hwnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool PostMessage(nint hwnd, uint message, nuint wparam, nint lparam);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool DestroyMenu(nint menu);
}
