using System;
using System.Drawing;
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
    private readonly int?[] latest = new int?[2];
    private readonly int?[] live = new int?[2];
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
        }

        panel.Startup.IsChecked = ReadStartup();
        panel.Apply(latest, live, refreshing);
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
        panel?.Apply(latest, live, refreshing);
        try
        {
            int?[] sample = await Task.Run((Func<int?[]>)UnifyingBattery.Read);
            for (int i = 0; i < sample.Length; i++)
            {
                live[i] = sample[i];
                if (sample[i].HasValue)
                    latest[i] = sample[i];
            }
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

        Icon next = TrayGlyph.Create(latest, live);
        tray.Update(next, Hint("M720", 0) + "\n" + Hint("K850", 1));
        icon?.Dispose();
        icon = next;
        panel?.Apply(latest, live, refreshing);
    }

    private string Hint(string name, int index)
    {
        if (latest[index] is not int value)
            return $"{name} · No reading";

        string low = value <= LowBatteryPercent ? " · Low battery" : "";
        string stale = live[index].HasValue ? "" : " (last known)";
        return $"{name} · {value}%{low}{stale}";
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
