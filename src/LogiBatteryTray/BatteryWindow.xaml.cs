using System;
using System.Drawing;
using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.System;
using WinRT.Interop;

namespace LogiBatteryWinUI;

public sealed partial class BatteryWindow : Window
{
    private readonly IntPtr handle;
    private bool exit;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    internal BatteryWindow(Func<bool> pointerOverTray)
    {
        InitializeComponent();
        Title = "Logi Battery Tray";
        SystemBackdrop = new DesktopAcrylicBackdrop();
        handle = WindowNative.GetWindowHandle(this);
        AppWindow.IsShownInSwitchers = false;
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.SetBorderAndTitleBar(false, false);
            presenter.IsResizable = false;
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = false;
            presenter.IsAlwaysOnTop = true;
        }

        int round = 2;
        DwmSetWindowAttribute(handle, 33, ref round, sizeof(int));
        AppWindow.Closing += (_, e) =>
        {
            if (exit)
                return;
            e.Cancel = true;
            AppWindow.Hide();
        };
        Activated += (_, e) =>
        {
            // Let the tray click perform the toggle if it caused the panel to lose focus.
            if (e.WindowActivationState == WindowActivationState.Deactivated && !exit && !pointerOverTray())
                AppWindow.Hide();
        };
        Surface.KeyboardAccelerators.Add(new KeyboardAccelerator { Key = VirtualKey.Escape });
        Surface.KeyboardAccelerators[0].Invoked += (_, e) =>
        {
            AppWindow.Hide();
            e.Handled = true;
        };
    }

    internal void OpenNear(Point anchor)
    {
        if (AppWindow.IsVisible)
        {
            Activate();
            return;
        }

        DisplayArea display = DisplayArea.GetFromPoint(new PointInt32(anchor.X, anchor.Y), DisplayAreaFallback.Nearest);
        RectInt32 area = display.WorkArea;
        AppWindow.Move(new PointInt32(area.X + area.Width / 2, area.Y + area.Height / 2));
        double scale = GetDpiForWindow(handle) / 96.0;
        if (scale == 0) scale = 1;
        int width = (int)Math.Round(326 * scale);
        int height = (int)Math.Round(278 * scale);
        int gap = (int)Math.Round(10 * scale);
        int x = Math.Clamp(anchor.X - width + gap, area.X + gap, Math.Max(area.X + gap, area.X + area.Width - width - gap));
        int y = Math.Max(area.Y + gap, area.Y + area.Height - height - gap);
        AppWindow.MoveAndResize(new RectInt32(x, y, width, height));
        Activate();
    }

    internal void Apply(int?[] values, int?[] current, bool refreshing)
    {
        SetReading(MouseBar, MouseLevel, values[0], current[0]);
        SetReading(KeyboardBar, KeyboardLevel, values[1], current[1]);
        RefreshButton.IsEnabled = !refreshing;
        if (refreshing)
            Status.Text = "Refreshing…";
        else if (values[0] <= App.LowBatteryPercent || values[1] <= App.LowBatteryPercent)
        {
            string devices = values[0] <= App.LowBatteryPercent && values[1] <= App.LowBatteryPercent
                ? "M720 and K850" : values[0] <= App.LowBatteryPercent ? "M720" : "K850";
            Status.Text = $"Low battery · {devices}";
        }
        else if (!values[0].HasValue && !values[1].HasValue)
            Status.Text = "Waiting for Unifying devices";
        else if (!current[0].HasValue || !current[1].HasValue)
            Status.Text = values[0].HasValue && values[1].HasValue
                ? "Dimmed values are the last known readings" : "Waiting for one device to respond";
        else
            Status.Text = $"Refreshes every {App.RefreshSeconds} seconds";
    }

    private static void SetReading(ProgressBar bar, TextBlock label, int? value, int? current)
    {
        label.Text = value.HasValue ? $"{value}%" : "—";
        bar.Value = value.GetValueOrDefault();
        bar.Opacity = label.Opacity = current.HasValue ? 1 : 0.55;
    }

    internal void CloseForExit()
    {
        exit = true;
        Close();
    }
}
