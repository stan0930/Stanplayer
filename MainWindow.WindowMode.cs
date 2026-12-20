using System.Windows;
using System.Windows.Automation;
using System.Windows.Interop;

namespace Play;

public partial class MainWindow
{
    private bool keepAtBottom;
    private bool fullscreenOnTop;
    private nint windowHandle;

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var source = (HwndSource)PresentationSource.FromVisual(this);
        windowHandle = source.Handle;
        source.AddHook(OnWindowMessage);
        Activated += (_, _) => UpdateWindowLayer();
        Deactivated += (_, _) => UpdateWindowLayer();
    }

    private nint OnWindowMessage(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        const int getMinMaxInfo = 0x0024;
        const int mouseActivate = 0x0021;
        const int windowPosChanging = 0x0046;
        const int doNotActivate = 3;

        if (message == getMinMaxInfo && !fullScreen)
            NativeMethods.FitMaximizedWindow(hwnd, lParam);

        if (!keepAtBottom)
            return 0;

        if (message == windowPosChanging)
            NativeMethods.KeepWindowAtBottom(lParam);
        else if (message == mouseActivate)
        {
            handled = true;
            return doNotActivate;
        }
        return 0;
    }

    private void OnPinClick(object sender, RoutedEventArgs e) => TogglePin();

    private void TogglePin()
    {
        keepAtBottom = !keepAtBottom;
        PinIndicator.Visibility = keepAtBottom ? Visibility.Visible : Visibility.Collapsed;
        PinButton.ToolTip = keepAtBottom ? "取消置底 (P)" : "置底 (P)";
        AutomationProperties.SetName(PinButton, keepAtBottom ? "取消置底" : "置底");
        UpdateWindowLayer(force: true);
        RevealControls();
    }

    private void UpdateWindowLayer(bool force = false)
    {
        if (windowHandle == 0)
            return;

        bool onTop = fullScreen && IsActive && !keepAtBottom;
        if (force || onTop != fullscreenOnTop)
        {
            fullscreenOnTop = onTop;
            nint layer = keepAtBottom ? NativeMethods.Bottom : onTop ? NativeMethods.Topmost : NativeMethods.NotTopmost;
            NativeMethods.SetWindowLayer(windowHandle, layer);
        }

        if (force && fullScreen && WindowState != WindowState.Minimized)
            NativeMethods.TryFillMonitor(windowHandle, NativeMethods.MonitorFromWindow(windowHandle, 2),
                workArea: keepAtBottom);
    }

    private void FocusPlayback()
    {
        if (!keepAtBottom || IsActive)
            Overlay.Focus();
    }
}
