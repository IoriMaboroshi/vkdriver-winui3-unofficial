using Microsoft.UI.Xaml;
using VkDriver.App.Devices;
using VkDriver.App.Services;

namespace VkDriver.App;

public partial class App : Application
{
    private static Mutex? _singleInstance;

    public static DeviceRegistry Devices { get; } = new();
    public static ApplicationProfileManager ApplicationProfiles { get; } = new(Devices);
    public static ScreenClockAutoSyncService ScreenClockAutoSync { get; } =
        new(Devices, ApplicationProfiles);
    public static Window? Main { get; private set; }

    public App()
    {
        InitializeComponent();
        UnhandledException += (_, e) =>
        {
            try { System.IO.File.AppendAllText(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "vkdriver-crash.log"), e.Exception + "\n"); } catch { }
            e.Handled = true;
        };
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        _singleInstance = new Mutex(
            initiallyOwned: true,
            name: @"Local\VkDriver.App.SingleInstance",
            createdNew: out var createdNew);
        if (!createdNew)
        {
            _singleInstance.Dispose();
            _singleInstance = null;
            Exit();
            return;
        }

        Devices.Start();
        ScreenClockAutoSync.Start();
        ApplicationProfiles.Start();
        var startInTray = Environment.GetCommandLineArgs().Any(argument =>
            string.Equals(argument, "--minimized", StringComparison.OrdinalIgnoreCase));
        Main = new MainWindow(startInTray);
        if (!startInTray)
            Main.Activate();
    }
}
