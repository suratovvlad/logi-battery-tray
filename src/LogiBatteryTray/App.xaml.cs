using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace LogiBatteryWinUI;

public partial class App : Application
{
    internal const int RefreshSeconds = 60;
    internal const int LowBatteryPercent = 15;
    private const string InstanceName = @"Local\LogiBatteryTray.WinUI";
    private const string ShowEventName = @"Local\LogiBatteryTray.WinUI.Show";
    private const string StartupKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string StartupName = "LogiBatteryTray";
    private const string DeviceSelectionKey = @"Software\LogiBatteryTray";
    private readonly Dictionary<string, BatteryReading> previous = new(StringComparer.Ordinal);
    private BatteryDevice[] devices = [];
    private string mouseSelection;
    private string keyboardSelection;
    private Mutex instance;
    private EventWaitHandle showEvent;
    private RegisteredWaitHandle showRegistration;
    private DispatcherQueue dispatcher;
    private DispatcherQueueTimer timer;
    private TrayIcon tray;
    private Icon icon;
    private BatteryWindow panel;
    private bool refreshing;
    private bool exiting;

    public App() => InitializeComponent();

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        instance = new Mutex(true, InstanceName, out bool firstInstance);
        if (!firstInstance)
        {
            if (EventWaitHandle.TryOpenExisting(ShowEventName, out var signal))
            {
                using (signal) signal.Set();
            }
            instance.Dispose();
            Exit();
            return;
        }

        dispatcher = DispatcherQueue.GetForCurrentThread();
        using (var settings = Registry.CurrentUser.OpenSubKey(DeviceSelectionKey))
        {
            mouseSelection = settings?.GetValue("Mouse") as string;
            keyboardSelection = settings?.GetValue("Keyboard") as string;
        }
        showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        showRegistration = ThreadPool.RegisterWaitForSingleObject(showEvent,
            (_, _) => dispatcher.TryEnqueue(ShowPanel), null, Timeout.Infinite, false);

        tray = new TrayIcon();
        tray.Clicked += () => dispatcher.TryEnqueue(TogglePanel);
        UpdatePresentation();
        SystemEvents.UserPreferenceChanged += OnPreferenceChanged;

        timer = dispatcher.CreateTimer();
        timer.Interval = TimeSpan.FromSeconds(RefreshSeconds);
        timer.Tick += (_, _) => _ = RefreshAsync();
        timer.Start();

        if (!Array.Exists(Environment.GetCommandLineArgs(), arg => arg == "--tray"))
            ShowPanel();
        _ = RefreshAsync();
    }

    private void OnPreferenceChanged(object sender, UserPreferenceChangedEventArgs args)
    {
        dispatcher.TryEnqueue(UpdatePresentation);
    }

    private void ShowPanel()
    {
        if (exiting)
            return;

        if (panel == null)
        {
            panel = new BatteryWindow(() => tray.GetBounds().Contains(Forms.Cursor.Position));
            panel.RefreshButton.Click += (_, _) => _ = RefreshAsync();
            panel.ExitButton.Click += (_, _) => Shutdown();
            panel.Startup.Click += (_, _) => ChangeStartup();
            panel.DeviceSelected += SaveSelection;
        }

        panel.Startup.IsChecked = ReadStartup();
        panel.Apply(devices, mouseSelection, keyboardSelection, refreshing);
        Rectangle bounds = tray.GetBounds();
        Point anchor = bounds.IsEmpty ? Forms.Cursor.Position : new Point(bounds.Left + bounds.Width / 2, bounds.Bottom);
        panel.OpenNear(anchor);
    }

    private void TogglePanel()
    {
        if (panel?.AppWindow.IsVisible == true)
            panel.AppWindow.Hide();
        else
            ShowPanel();
    }

    private async Task RefreshAsync()
    {
        if (refreshing || exiting)
            return;

        refreshing = true;
        panel?.Apply(devices, mouseSelection, keyboardSelection, refreshing);
        try
        {
            Task<IList<BatteryDevice>> receiver = Task.Run(ReceiverBattery.Read);
            Task<IList<BatteryDevice>> bluetooth = Task.Run(BluetoothBattery.ReadAsync);
            IList<BatteryDevice>[] readings = await Task.WhenAll(receiver, bluetooth);
            BatteryDevice[] sample = readings.SelectMany(items => items)
                .OrderBy(item => item.Kind).ThenBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(item => item.Id, StringComparer.Ordinal).DistinctBy(item => item.Id).ToArray();
            for (int i = 0; i < sample.Length; i++)
            {
                BatteryDevice item = sample[i];
                if (item.Reading is BatteryReading reading)
                    previous[item.Id] = reading;
                else if (previous.TryGetValue(item.Id, out reading))
                    sample[i] = item with { Reading = reading, IsLastKnown = true };
            }
            devices = sample;
        }
        finally
        {
            refreshing = false;
            UpdatePresentation();
        }
    }

    private void UpdatePresentation()
    {
        if (exiting)
            return;

        BatteryDevice mouse = Selected(DeviceKind.Mouse, mouseSelection);
        BatteryDevice keyboard = Selected(DeviceKind.Keyboard, keyboardSelection);
        Icon next = TrayGlyph.Create(mouse, keyboard);
        tray.Update(next, Hint("Mouse", mouse) + "\n" + Hint("Keyboard", keyboard));
        icon?.Dispose();
        icon = next;
        panel?.Apply(devices, mouseSelection, keyboardSelection, refreshing);
    }

    private BatteryDevice Selected(DeviceKind kind, string id)
    {
        if (id != null)
            return devices.FirstOrDefault(device => device.Kind == kind && device.Id == id);

        return devices.Where(device => device.Kind == kind)
            .OrderBy(device => device.Reading != null && !device.IsLastKnown ? 0 : device.Reading != null ? 1 : 2)
            .ThenBy(device => device.Connection == Connection.Bluetooth)
            .FirstOrDefault();
    }

    private static string Hint(string kind, BatteryDevice device)
    {
        if (device == null)
            return $"{kind} · Unavailable";

        string name = device.Name.Length <= 24 ? device.Name : device.Name[..23] + "…";
        string hint = $"{name} · {device.ReadingText}" + (device.Reading?.IsLow == true ? " · Low" : "");
        return hint.Length <= 62 ? hint : hint[..61] + "…";
    }

    private void SaveSelection(DeviceKind kind, string id)
    {
        string valueName = kind == DeviceKind.Mouse ? "Mouse" : "Keyboard";
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(DeviceSelectionKey);
            if (id == null)
                key.DeleteValue(valueName, false);
            else
                key.SetValue(valueName, id);
        }
        catch (Exception error) when (error is UnauthorizedAccessException or System.Security.SecurityException)
        {
            panel.Status.Text = "Couldn't save the selection for next time";
        }

        if (kind == DeviceKind.Mouse)
            mouseSelection = id;
        else
            keyboardSelection = id;
        UpdatePresentation();
    }
    private bool ReadStartup()
    {
        using var key = Registry.CurrentUser.OpenSubKey(StartupKey);
        return key?.GetValue(StartupName) != null;
    }

    private void ChangeStartup()
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(StartupKey);
            if (panel.Startup.IsChecked == true)
                key.SetValue(StartupName, $"\"{Environment.ProcessPath}\" --tray");
            else
                key.DeleteValue(StartupName, false);
        }
        catch (Exception error) when (error is UnauthorizedAccessException or System.Security.SecurityException)
        {
            panel.Startup.IsChecked = ReadStartup();
            panel.Status.Text = "Couldn't change the startup setting";
        }
    }

    private void Shutdown()
    {
        exiting = true;
        timer.Stop();
        SystemEvents.UserPreferenceChanged -= OnPreferenceChanged;
        tray.Dispose();
        icon?.Dispose();
        panel?.CloseForExit();
        showRegistration.Unregister(null);
        showEvent.Dispose();
        instance.Dispose();
        Exit();
    }
}
