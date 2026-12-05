using VkDriver.Core.Devices;

namespace VkDriver.App.Views;

public interface IDeviceAware
{
    void OnDeviceChanged(IDeviceProvider? device);
}
