using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using VkDriver.Core.Devices;

namespace VkDriver.App.Views;

public sealed partial class DeviceSelectionPage : Page
{
    public DeviceSelectionPage() => InitializeComponent();

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        App.Devices.DevicesChanged += OnDevicesChanged;
        App.Devices.CurrentChanged += OnDevicesChanged;
        Refresh();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        App.Devices.DevicesChanged -= OnDevicesChanged;
        App.Devices.CurrentChanged -= OnDevicesChanged;
    }

    private void OnDevicesChanged(object? sender, EventArgs e) =>
        DispatcherQueue.TryEnqueue(Refresh);

    private void Refresh()
    {
        var devices = App.Devices.Devices;
        var busy = App.Devices.BusyDevices.ToDictionary(item => item.Id, item => item.Name);

        var hasConnectedDevices =
            UpdateCard("m5pro", M5ProButton, M5ProStatus, devices) |
            UpdateCard("mag75max", Mag75Button, Mag75Status, devices) |
            UpdateCard("m2pro", M2ProButton, M2ProStatus, devices);
        DeviceCardsPanel.Visibility =
            hasConnectedDevices ? Visibility.Visible : Visibility.Collapsed;

        ScanProgress.IsActive = devices.Count == 0 && busy.Count == 0;
        ScanProgress.Visibility = ScanProgress.IsActive
            ? Visibility.Visible
            : Visibility.Collapsed;
        if (devices.Count == 0)
        {
            StatusBar.Severity = InfoBarSeverity.Informational;
            StatusBar.Title = "正在检测设备";
            StatusBar.Message = busy.Count == 0
                ? "请连接设备；无线设备请按任意键唤醒。"
                : "检测到被其他驱动占用的设备，请关闭原厂驱动后重试。";
            StatusBar.IsOpen = true;
        }
        else
        {
            StatusBar.IsOpen = false;
        }
    }

    private static bool UpdateCard(
        string id,
        Button button,
        TextBlock status,
        IReadOnlyList<IDeviceProvider> devices)
    {
        var device = devices.FirstOrDefault(item => item.Model.Id == id);
        if (device != null)
        {
            button.Visibility = Visibility.Visible;
            button.IsEnabled = true;
            status.Text = device.IsConnected ? "已连接" : "正在连接";
            return true;
        }

        button.Visibility = Visibility.Collapsed;
        button.IsEnabled = false;
        status.Text = "未连接";
        return false;
    }

    private async void ChooseDevice_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string id }) return;
        var device = App.Devices.Devices.FirstOrDefault(item => item.Model.Id == id);
        if (device == null) return;
        try
        {
            M5ProButton.IsEnabled = false;
            Mag75Button.IsEnabled = false;
            M2ProButton.IsEnabled = false;
            ScanProgress.Visibility = Visibility.Visible;
            ScanProgress.IsActive = true;
            StatusBar.Severity = InfoBarSeverity.Informational;
            StatusBar.Title = "正在读取设备";
            StatusBar.Message = "首次进入会读取并缓存当前设备状态。";
            StatusBar.IsOpen = true;

            if (device is IDeviceSummaryProvider summary)
                await summary.ReadSummaryAsync();
            else
                await device.ReadStateAsync();

            App.Devices.RequireExplicitSelection = false;
            App.Devices.Select(id);
            if (App.Main is MainWindow main)
                main.CompleteDeviceSelection();
        }
        catch (Exception ex)
        {
            StatusBar.Severity = InfoBarSeverity.Error;
            StatusBar.Title = "设备读取失败";
            StatusBar.Message = ex.Message;
            StatusBar.IsOpen = true;
            Refresh();
        }
        finally
        {
            ScanProgress.IsActive = false;
            ScanProgress.Visibility = Visibility.Collapsed;
        }
    }
}
