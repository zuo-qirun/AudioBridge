using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;

namespace AudioBridge;

// A Windows WLAN streaming request is scoped to the WLAN client handle.
// Only request it on the interface which actually carries this session.
internal sealed class WifiStreaming : IDisposable
{
    const int MediaStreamingMode = 3; // wlan_intf_opcode_media_streaming_mode
    IntPtr client;

    [DllImport("wlanapi.dll")]
    static extern uint WlanOpenHandle(uint version, IntPtr reserved, out uint negotiated, out IntPtr handle);
    [DllImport("wlanapi.dll")]
    static extern uint WlanSetInterface(IntPtr handle, in Guid id, int opcode, uint size, in int value, IntPtr reserved);
    [DllImport("wlanapi.dll")]
    static extern uint WlanCloseHandle(IntPtr handle, IntPtr reserved);

    public static WifiStreaming? TryStart(IPAddress local)
    {
        WifiStreaming? request = null;
        try
        {
            var adapter = NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n =>
                n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 &&
                n.OperationalStatus == OperationalStatus.Up &&
                n.GetIPProperties().UnicastAddresses.Any(a => a.Address.Equals(local)));
            if (adapter == null || !Guid.TryParse(adapter.Id, out var id)) return null;
            request = new();
            if (WlanOpenHandle(2, IntPtr.Zero, out _, out request.client) == 0 &&
                WlanSetInterface(request.client, id, MediaStreamingMode, sizeof(int), 1, IntPtr.Zero) == 0)
                return request;
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
        request?.Dispose();
        return null;
    }

    public void Dispose()
    {
        var handle = Interlocked.Exchange(ref client, IntPtr.Zero);
        if (handle != IntPtr.Zero) WlanCloseHandle(handle, IntPtr.Zero);
    }
}
