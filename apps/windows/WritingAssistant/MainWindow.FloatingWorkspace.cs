using System.Drawing;
using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using TypeOn.Preferences;
using Windows.Graphics;
using WritingAssistant.Badge;
using Screen = System.Windows.Forms.Screen;

namespace WritingAssistant;

public sealed partial class MainWindow
{
    private const int MinimumWorkspaceWidth = 360;
    private const int MinimumWorkspaceHeight = 300;
    private WorkspacePosition workspacePosition = new();
    private string? workspacePositionPath;
    private DispatcherQueueTimer? workspacePositionTimer;
    private nint workspaceHandle;
    private bool workspaceHasFocus;
    private bool arrangingWorkspace;

    private void InitializeFloatingWorkspace(string preferencesPath)
    {
        workspaceHandle = WinRT.Interop.WindowNative.GetWindowHandle(this);
        workspacePositionPath = Path.Combine(preferencesPath, "floating-workspace.json");
        try { workspacePosition = PreferenceFiles.Read<WorkspacePosition>(workspacePositionPath) ?? new(); }
        catch (Exception error) when (IsPreferenceError(error))
        {
            trace?.Policy("FloatingWorkspacePreferencesUnavailable", error.GetType().Name);
        }

        KeepWorkspaceOnTop.IsChecked = workspacePosition.AlwaysOnTop;
        UpdateWorkspaceHeightLabel();
        UpdateWorkspacePin();
        WorkspaceRoot.ActualThemeChanged += (_, _) => StyleWorkspaceTitleBar();
        StyleWorkspaceTitleBar();
        workspacePositionTimer = DispatcherQueue.CreateTimer();
        workspacePositionTimer.Interval = TimeSpan.FromMilliseconds(350);
        workspacePositionTimer.IsRepeating = false;
        workspacePositionTimer.Tick += (_, _) => SaveWorkspacePosition();
        WorkspaceRoot.Loaded += PlaceFloatingWorkspace;
        Activated += (_, args) =>
        {
            workspaceHasFocus = args.WindowActivationState != WindowActivationState.Deactivated;
            floatingLauncher?.SetVisible(FloatingLauncherActive && !workspaceHasFocus);
            UpdateWorkspacePin();
        };
    }

    private void PlaceFloatingWorkspace(object sender, RoutedEventArgs args)
    {
        WorkspaceRoot.Loaded -= PlaceFloatingWorkspace;
        Screen display = Screen.AllScreens.FirstOrDefault(screen => screen.DeviceName == workspacePosition.Position?.Display) ??
            Screen.FromHandle(workspaceHandle);
        Rectangle work = display.WorkingArea;
        double scale = WorkspaceScale;
        Arrange(scale);
        // Moving a restored window to a display can change its DPI during MoveAndResize.
        if (WorkspaceScale != scale)
            Arrange(WorkspaceScale);
        AppWindow.Changed += WorkspaceBoundsChanged;
        ReportWorkspaceBounds("FloatingWorkspaceShown", work);

        void Arrange(double displayScale)
        {
            var size = new Size(Pixels(Math.Clamp(workspacePosition.Width, MinimumWorkspaceWidth, 10000), displayScale),
                Pixels(Math.Clamp(workspacePosition.Height, MinimumWorkspaceHeight, 10000), displayScale));
            UpdateWorkspaceMinimum(work, displayScale);
            MoveWorkspace(FloatingPlacement.Workspace(work, size, workspacePosition.Position,
                Pixels(76, displayScale), workspacePosition.FitHeight));
        }
    }

    private void WorkspaceBoundsChanged(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (arrangingWorkspace || !(args.DidPositionChange || args.DidSizeChange || args.DidPresenterChange) ||
            AppWindow.Presenter is not OverlappedPresenter presenter)
            return;

        FitWorkspaceHeightButton.IsEnabled = presenter.State == OverlappedPresenterState.Restored;
        if (!FitWorkspaceHeightButton.IsEnabled || workspacePositionTimer is null)
            return;
        workspacePositionTimer.Stop();
        workspacePositionTimer.Start();
    }

    private void ToggleWorkspaceHeight(object sender, RoutedEventArgs args)
    {
        if (AppWindow.Presenter is not OverlappedPresenter { State: OverlappedPresenterState.Restored })
            return;
        Rectangle work = Screen.FromHandle(workspaceHandle).WorkingArea;
        Rectangle current = WorkspaceBounds;
        bool fit = current.Height != work.Height;
        double scale = WorkspaceScale;
        if (fit)
            workspacePosition = workspacePosition with { Height = (int)Math.Round(current.Height / scale) };
        int restoredHeight = Pixels(Math.Clamp(workspacePosition.Height, MinimumWorkspaceHeight, 10000), scale);
        if (restoredHeight >= work.Height)
            restoredHeight = Math.Min(work.Height, Math.Max(Pixels(MinimumWorkspaceHeight, scale), work.Height * 4 / 5));
        MoveWorkspace(FloatingPlacement.WorkspaceHeight(work, current, restoredHeight, fit));
        SaveWorkspacePosition();
        ReportWorkspaceBounds(fit ? "FloatingWorkspaceFitHeight" : "FloatingWorkspaceRestoreHeight", work);
    }

    private void ToggleWorkspaceOnTop(object sender, RoutedEventArgs args)
    {
        workspacePosition = workspacePosition with { AlwaysOnTop = KeepWorkspaceOnTop.IsChecked == true };
        UpdateWorkspacePin();
        SaveWorkspacePosition();
        trace?.Policy("FloatingWorkspacePin", workspacePosition.AlwaysOnTop.ToString());
    }

    private void UpdateWorkspacePin()
    {
        if (workspaceHandle == 0 || AppWindow.Presenter is not OverlappedPresenter presenter)
            return;
        nint foreground = WorkspaceForegroundWindow();
        WorkspaceWindowProcess(foreground, out uint process);
        // A secondary TypeOn window can cover the workspace while its tool is in use.
        bool pinned = workspacePosition.AlwaysOnTop && (foreground == workspaceHandle || process != Environment.ProcessId);
        if (presenter.IsAlwaysOnTop != pinned)
            presenter.IsAlwaysOnTop = pinned;
    }

    private void ShowFloatingWorkspace()
    {
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter)
            presenter.Restore();
        if (!AppWindow.IsVisible)
            AppWindow.Show();
        Activate();
        UpdateWorkspacePin();
    }

    private void SaveWorkspacePosition()
    {
        workspacePositionTimer?.Stop();
        if (workspacePositionPath is null || !AppWindow.IsVisible ||
            AppWindow.Presenter is not OverlappedPresenter { State: OverlappedPresenterState.Restored })
            return;
        Screen display = Screen.FromHandle(workspaceHandle);
        Rectangle work = display.WorkingArea;
        Rectangle current = WorkspaceBounds;
        double scale = WorkspaceScale;
        bool fit = current.Height == work.Height;
        workspacePosition = workspacePosition with
        {
            Position = FloatingPlacement.Remember(display.DeviceName, work, current, 0),
            Width = (int)Math.Round(current.Width / scale),
            Height = fit ? workspacePosition.Height : (int)Math.Round(current.Height / scale),
            FitHeight = fit,
        };
        UpdateWorkspaceMinimum(work, scale);
        UpdateWorkspaceHeightLabel();
        try { PreferenceFiles.Save(workspacePositionPath, workspacePosition); }
        catch (Exception error) when (IsPreferenceError(error))
        {
            trace?.Policy("FloatingWorkspacePreferencesUnavailable", error.GetType().Name);
        }
        ReportWorkspaceBounds("FloatingWorkspacePositionSaved", work);
    }

    private void UpdateWorkspaceHeightLabel()
    {
        string label = workspacePosition.FitHeight ? "Restore height" : "Fit height";
        FitWorkspaceHeightLabel.Text = label;
        AutomationProperties.SetName(FitWorkspaceHeightButton, label);
        Microsoft.UI.Xaml.Controls.ToolTipService.SetToolTip(FitWorkspaceHeightButton, workspacePosition.FitHeight ?
            "Return to the previous window height" : "Fit to the full usable height of this display");
    }

    private void StyleWorkspaceTitleBar()
    {
        if (!AppWindowTitleBar.IsCustomizationSupported())
            return;
        var titleBar = AppWindow.TitleBar;
        if (System.Windows.Forms.SystemInformation.HighContrast)
        {
            titleBar.ResetToDefault();
            return;
        }
        bool dark = WorkspaceRoot.ActualTheme == ElementTheme.Dark;
        var surface = dark ? Windows.UI.Color.FromArgb(255, 30, 38, 51) : Windows.UI.Color.FromArgb(255, 255, 255, 255);
        var foreground = dark ? Windows.UI.Color.FromArgb(255, 245, 247, 250) : Windows.UI.Color.FromArgb(255, 26, 35, 51);
        var muted = dark ? Windows.UI.Color.FromArgb(255, 169, 185, 205) : Windows.UI.Color.FromArgb(255, 80, 95, 121);
        titleBar.BackgroundColor = titleBar.ButtonBackgroundColor = surface;
        titleBar.ForegroundColor = titleBar.ButtonForegroundColor = foreground;
        titleBar.InactiveBackgroundColor = titleBar.ButtonInactiveBackgroundColor = surface;
        titleBar.InactiveForegroundColor = titleBar.ButtonInactiveForegroundColor = muted;
        titleBar.ButtonHoverBackgroundColor = dark ? Windows.UI.Color.FromArgb(255, 50, 62, 82) : Windows.UI.Color.FromArgb(255, 232, 239, 251);
        titleBar.ButtonPressedBackgroundColor = dark ? Windows.UI.Color.FromArgb(255, 62, 78, 103) : Windows.UI.Color.FromArgb(255, 218, 229, 249);
        titleBar.ButtonHoverForegroundColor = titleBar.ButtonPressedForegroundColor = foreground;
    }

    private void UpdateWorkspaceMinimum(Rectangle work, double scale)
    {
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = Math.Min(work.Width, Pixels(MinimumWorkspaceWidth, scale));
            presenter.PreferredMinimumHeight = Math.Min(work.Height, Pixels(MinimumWorkspaceHeight, scale));
        }
    }

    private void MoveWorkspace(Rectangle bounds)
    {
        arrangingWorkspace = true;
        try { AppWindow.MoveAndResize(new RectInt32(bounds.X, bounds.Y, bounds.Width, bounds.Height)); }
        finally { arrangingWorkspace = false; }
    }

    private Rectangle WorkspaceBounds => new(AppWindow.Position.X, AppWindow.Position.Y, AppWindow.Size.Width, AppWindow.Size.Height);
    private double WorkspaceScale => (WorkspaceWindowDpi(workspaceHandle) is > 0 and var dpi ? dpi : 96) / 96.0;

    private static int Pixels(int dips, double scale) => (int)Math.Round(dips * scale);

    private void ReportWorkspaceBounds(string kind, Rectangle work)
    {
        Rectangle current = WorkspaceBounds;
        trace?.Policy(kind, $"window={current.X},{current.Y},{current.Width},{current.Height};work={work.X},{work.Y},{work.Width},{work.Height}");
    }

    private sealed record WorkspacePosition(FloatingPosition? Position = null, int Width = 512, int Height = 648,
        bool FitHeight = true, bool AlwaysOnTop = true);

    [DllImport("user32.dll", EntryPoint = "GetDpiForWindow", ExactSpelling = true)]
    private static extern uint WorkspaceWindowDpi(nint window);

    [DllImport("user32.dll", EntryPoint = "GetForegroundWindow", ExactSpelling = true)]
    private static extern nint WorkspaceForegroundWindow();

    [DllImport("user32.dll", EntryPoint = "GetWindowThreadProcessId", ExactSpelling = true)]
    private static extern uint WorkspaceWindowProcess(nint window, out uint process);
}
