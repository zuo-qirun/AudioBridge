using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace AudioBridge;

public sealed record OutputSnapshot(Endpoint[] Devices, string DefaultId)
{
    public Endpoint? Resolve(string preference) =>
        Devices.FirstOrDefault(d => d.Id == (preference == "" ? DefaultId : preference));

    public static OutputSnapshot Scan(OutputSnapshot? previous = null)
    {
        using var devices = new MMDeviceEnumerator();
        var list = new List<Endpoint>();
        string defaultId = "";
        if (devices.HasDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia))
        {
            using var current = devices.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            defaultId = current.ID;
        }
        foreach (var device in devices.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
        {
            using (device)
            {
                string id = device.ID;
                var known = previous?.Devices.FirstOrDefault(d => d.Id == id);
                list.Add(known ?? new Endpoint(id, device.FriendlyName));
            }
        }
        return new(list.ToArray(), defaultId);
    }
}

// All MMDevice access happens off the UI thread. A callback only wakes the scanner.
public sealed class OutputMonitor : IMMNotificationClient, IDisposable
{
    readonly AutoResetEvent changed = new(true);
    readonly Action<OutputSnapshot> publish;
    volatile bool stopping;
    int refreshNames;

    public OutputMonitor(Action<OutputSnapshot> publish)
    {
        this.publish = publish;
        _ = Task.Factory.StartNew(Watch, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    void Watch()
    {
        MMDeviceEnumerator? listener = null;
        OutputSnapshot? snapshot = null;
        try
        {
            try
            {
                listener = new MMDeviceEnumerator();
                listener.RegisterEndpointNotificationCallback(this);
            }
            catch { listener?.Dispose(); listener = null; }
            int timeout = listener == null ? 3000 : 30000;
            while (!stopping)
            {
                changed.WaitOne(timeout);
                if (stopping) break;
                try
                {
                    var result = OutputSnapshot.Scan(Interlocked.Exchange(ref refreshNames, 0) != 0 ? null : snapshot);
                    if (!stopping && (snapshot == null || result.DefaultId != snapshot.DefaultId ||
                            !result.Devices.SequenceEqual(snapshot.Devices)))
                        publish(result);
                    snapshot = result;
                    timeout = listener == null ? 3000 : 30000;
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine(ex);
                    timeout = 1500;
                }
            }
        }
        finally
        {
            try { listener?.UnregisterEndpointNotificationCallback(this); } catch { }
            listener?.Dispose();
            lock (changed) changed.Dispose();
        }
    }
    void Wake() { lock (changed) if (!stopping) changed.Set(); }
    public void OnDeviceAdded(string id) => Wake();
    public void OnDeviceRemoved(string id) => Wake();
    public void OnDeviceStateChanged(string id, DeviceState state) => Wake();
    public void OnDefaultDeviceChanged(DataFlow flow, Role role, string id)
    {
        if (flow == DataFlow.Render && role == Role.Multimedia) Wake();
    }
    public void OnPropertyValueChanged(string id, PropertyKey key)
    {
        if (!key.Equals(PropertyKeys.PKEY_Device_FriendlyName)) return;
        Interlocked.Exchange(ref refreshNames, 1);
        Wake();
    }
    public void Dispose() { lock (changed) { if (stopping) return; stopping = true; changed.Set(); } }
}
