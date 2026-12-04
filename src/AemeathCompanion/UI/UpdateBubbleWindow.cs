using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using AemeathCompanion.Native;

namespace AemeathCompanion.UI;

/// <summary>
/// Topmost, non-activating floating host window for the new-update notification speech bubble.
/// Appears above Aemeath when a newer version is available and disappears as soon as the user interacts once.
/// </summary>
public sealed class UpdateBubbleWindow : Window
{
    private const int WM_MOUSEACTIVATE = 0x0021;
    private const int MA_NOACTIVATE = 3;

    private readonly UpdateBubbleControl _control;
    private nint _hwnd;

    public event Action? BubbleClicked;

    public UpdateBubbleWindow()
    {
        Title = "Aemeath Update Notice";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        Width = UpdateBubbleControl.CanvasWidth;
        Height = UpdateBubbleControl.TotalHeight;

        _control = new UpdateBubbleControl();
        Content = _control;

        MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            BubbleClicked?.Invoke();
        };
        MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            BubbleClicked?.Invoke();
        };

        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            Win32Interop.ConfigureOverlayWindow(_hwnd, clickThrough: false, noActivate: true);
            HwndSource.FromHwnd(_hwnd)?.AddHook(WndProc);
        };
    }

    public void SetVersionTag(string? latestTag) => _control.SetVersionTag(latestTag);

    private nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == WM_MOUSEACTIVATE)
        {
            handled = true;
            return new nint(MA_NOACTIVATE);
        }
        return 0;
    }

    public void UpdateLayoutAndRender(
        bool visible,
        double companionCenterX,
        double companionCenterY,
        double companionHalfHpx,
        double spriteTopPadPx,
        IReadOnlyList<MonitorBounds> monitors,
        double dt,
        bool enforceTopmost)
    {
        if (!visible)
        {
            if (IsVisible) Hide();
            return;
        }

        if (!IsVisible)
        {
            Show();
            if (_hwnd != 0)
                Win32Interop.ConfigureOverlayWindow(_hwnd, clickThrough: false, noActivate: true);
        }

        double dpiScale = _hwnd != 0 ? Win32Interop.GetWindowDpiScale(_hwnd) : 1.0;
        double canvasWpx = UpdateBubbleControl.CanvasWidth * dpiScale;
        double totalHpx = UpdateBubbleControl.TotalHeight * dpiScale;
        double marginPx = 6.0 * dpiScale;

        var mon = Win32Interop.FindMonitorForPoint(monitors, companionCenterX, companionCenterY);
        double leftPx = Math.Clamp(
            companionCenterX - canvasWpx * 0.5,
            mon.WorkRect.Left + marginPx,
            Math.Max(mon.WorkRect.Left + marginPx, mon.WorkRect.Right - canvasWpx - marginPx));

        double visualHeadTopY = companionCenterY - companionHalfHpx + spriteTopPadPx;
        double topPx = Math.Clamp(
            visualHeadTopY - totalHpx - 4.0 * dpiScale,
            mon.WorkRect.Top + marginPx,
            Math.Max(mon.WorkRect.Top + marginPx, mon.WorkRect.Bottom - totalHpx - marginPx));

        if (_hwnd != 0)
        {
            Win32Interop.MoveWindowPhysical(_hwnd, (int)Math.Round(leftPx), (int)Math.Round(topPx), enforceTopmost);
        }

        double tailXdip = (companionCenterX - leftPx) / Math.Max(0.5, dpiScale);
        _control.UpdateFrame(dt, tailXdip);
    }

    public void ReinforceTopmost()
    {
        if (_hwnd != 0 && IsVisible)
            Win32Interop.ForceTopmost(_hwnd);
    }
}
