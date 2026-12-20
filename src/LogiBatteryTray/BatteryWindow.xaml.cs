using System;
using System.Drawing;
using System.Linq;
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
    private bool updatingPickers;
    private BatteryDevice[] shown = [];
    internal event Action<DeviceKind, string> DeviceSelected;
    private sealed record Choice(string Id, string Label);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    internal BatteryWindow(Func<bool> pointerOverTray)
    {
        InitializeComponent();
        MousePicker.SelectionChanged += (_, _) => SelectDevice(MousePicker, DeviceKind.Mouse);
        KeyboardPicker.SelectionChanged += (_, _) => SelectDevice(KeyboardPicker, DeviceKind.Keyboard);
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
            if (e.WindowActivationState == WindowActivationState.Deactivated && !exit && !pointerOverTray() &&
                !MousePicker.IsDropDownOpen && !KeyboardPicker.IsDropDownOpen)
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
        int width = (int)Math.Round(390 * scale);
        int height = (int)Math.Round(376 * scale);
        int gap = (int)Math.Round(10 * scale);
        int x = Math.Clamp(anchor.X - width + gap, area.X + gap, Math.Max(area.X + gap, area.X + area.Width - width - gap));
        int y = Math.Max(area.Y + gap, area.Y + area.Height - height - gap);
        AppWindow.MoveAndResize(new RectInt32(x, y, width, height));
        Activate();
    }

    internal void Apply(BatteryDevice[] devices, string mouse, string keyboard, bool refreshing)
    {
        updatingPickers = true;
        try
        {
            UpdatePicker(MousePicker, DeviceKind.Mouse, mouse, devices);
            UpdatePicker(KeyboardPicker, DeviceKind.Keyboard, keyboard, devices);
        }
        finally
        {
            updatingPickers = false;
        }

        if (!shown.SequenceEqual(devices))
        {
            DeviceList.Children.Clear();
            foreach (BatteryDevice device in devices)
                DeviceList.Children.Add(DeviceCard(device));
            shown = devices;
        }

        RefreshButton.IsEnabled = !refreshing;
        if (refreshing)
            Status.Text = "Refreshing…";
        else if (devices.Length == 0)
            Status.Text = "No Logitech mice or keyboards detected";
        else
            Status.Text = devices.Any(device => device.Reading?.IsLow == true)
                ? "Low battery" : $"Refreshes every {App.RefreshSeconds} seconds";
    }

    private void SelectDevice(ComboBox picker, DeviceKind kind)
    {
        if (!updatingPickers && picker.SelectedItem is ComboBoxItem { Tag: Choice choice })
            DeviceSelected?.Invoke(kind, choice.Id);
    }

    private static void UpdatePicker(ComboBox picker, DeviceKind kind, string selected, BatteryDevice[] devices)
    {
        var choicesForKind = devices.Where(item => item.Kind == kind).ToLookup(item => item.Name);
        Choice[] choices = new[] { new Choice(null, "Automatic") }.Concat(choicesForKind
            .SelectMany(group => group.Select(item => new Choice(item.Id,
                group.Count() == 1 ? item.Name : $"{item.Name} · {item.ConnectionName}")))).ToArray();
        int index = Array.FindIndex(choices, choice => choice.Id == selected);
        if (index < 0)
        {
            index = choices.Length;
            choices = choices.Append(new Choice(selected, "Selected device unavailable")).ToArray();
        }

        if (picker.IsDropDownOpen)
            return;

        if (!picker.Items.Cast<ComboBoxItem>().Select(item => (Choice)item.Tag).SequenceEqual(choices))
        {
            picker.Items.Clear();
            foreach (Choice choice in choices)
                picker.Items.Add(new ComboBoxItem { Content = choice.Label, Tag = choice });
        }
        if (picker.SelectedIndex != index)
            picker.SelectedIndex = index;
    }

    private Border DeviceCard(BatteryDevice device)
    {
        var card = new Border
        {
            Style = (Style)Surface.Resources["DeviceCardStyle"],
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 8, 12, 8),
            BorderThickness = new Thickness(1)
        };
        var rows = new StackPanel { Spacing = 3 };
        rows.Children.Add(new TextBlock
        {
            Text = device.Name,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        var sub = new TextBlock
        {
            Text = $"{device.Kind} · {device.ConnectionName} · {device.ReadingText}",
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12,
            Opacity = device.IsLastKnown ? 0.6 : 0.85
        };
        if (device.Reading?.IsLow == true)
            sub.Style = (Style)Surface.Resources["LowBatteryStyle"];
        rows.Children.Add(sub);
        if (device.Reading?.IconFill is int percent)
        {
            rows.Children.Add(new ProgressBar
            {
                Height = 4,
                Value = percent,
                Opacity = device.IsLastKnown ? 0.55 : 1
            });
        }
        card.Child = rows;
        return card;
    }

    internal void CloseForExit()
    {
        exit = true;
        Close();
    }
}
