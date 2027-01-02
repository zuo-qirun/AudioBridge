using System.Diagnostics;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace AudioBridge;

internal readonly record struct EnginePeriods(uint Default, uint Fundamental, uint Min, uint Max);

// Direct WASAPI interop for IAudioClient3. NAudio does not expose the
// low-period shared mode API, which lets an event-driven stream run at the
// endpoint's minimum engine period instead of the default 10 ms.
internal sealed class LowLatencyClient : IDisposable
{
    const int CLSCTX_ALL = 23;
    readonly NativeAudioClient3 client;
    NativeRenderClient? render;
    NativeCaptureClient? capture;

    LowLatencyClient(NativeAudioClient3 client) { this.client = client; }

    public static LowLatencyClient? TryOpen(string id)
    {
        NativeMMDeviceEnumerator? enumerator = null;
        NativeMMDevice? device = null;
        try
        {
            enumerator = (NativeMMDeviceEnumerator)new MMDeviceEnumeratorCom();
            if (enumerator.GetDevice(id, out device) != 0 || device == null) return null;
            Guid iid = typeof(NativeAudioClient3).GUID;
            if (device.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out object iface) != 0 ||
                iface is not NativeAudioClient3 client) return null;
            return new LowLatencyClient(client);
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
            return null;
        }
        finally
        {
            if (device != null) { try { Marshal.ReleaseComObject(device); } catch { } }
            if (enumerator != null) { try { Marshal.ReleaseComObject(enumerator); } catch { } }
        }
    }

    static void Check(int hr, string operation)
    {
        if (hr != 0) throw new COMException(operation, hr);
    }

    public WaveFormat GetMixFormat()
    {
        Check(client.GetMixFormat(out nint p), "GetMixFormat");
        try { return WaveFormat.MarshalFromPtr(p); }
        finally { Marshal.FreeCoTaskMem(p); }
    }

    public (long Default, long Minimum) GetDevicePeriod()
    {
        Check(client.GetDevicePeriod(out long def, out long min), "GetDevicePeriod");
        return (def, min);
    }

    public EnginePeriods? GetSharedPeriods(WaveFormat format)
    {
        nint p = WaveFormat.MarshalToPtr(format);
        try
        {
            int hr = client.GetSharedModeEnginePeriod(p, out uint def, out uint fundamental, out uint min, out uint max);
            return hr == 0 ? new(def, fundamental, min, max) : null;
        }
        finally { Marshal.FreeHGlobal(p); }
    }

    public bool InitializeShared(uint periodFrames, WaveFormat format, uint flags)
    {
        nint p = WaveFormat.MarshalToPtr(format);
        try { return client.InitializeSharedAudioStream(flags, periodFrames, p, IntPtr.Zero) == 0; }
        finally { Marshal.FreeHGlobal(p); }
    }

    public uint GetBufferSize()
    {
        Check(client.GetBufferSize(out uint frames), "GetBufferSize");
        return frames;
    }

    public uint GetPadding()
    {
        Check(client.GetCurrentPadding(out uint frames), "GetCurrentPadding");
        return frames;
    }

    public void SetEventHandle(nint handle) => Check(client.SetEventHandle(handle), "SetEventHandle");
    public void Start() => Check(client.Start(), "Start");
    public void Stop() => Check(client.Stop(), "Stop");

    NativeRenderClient Render()
    {
        if (render != null) return render;
        Guid iid = typeof(NativeRenderClient).GUID;
        Check(client.GetService(ref iid, out nint service), "GetService(render)");
        try { render = (NativeRenderClient)Marshal.GetObjectForIUnknown(service); }
        finally { Marshal.Release(service); }
        return render;
    }

    NativeCaptureClient Capture()
    {
        if (capture != null) return capture;
        Guid iid = typeof(NativeCaptureClient).GUID;
        Check(client.GetService(ref iid, out nint service), "GetService(capture)");
        try { capture = (NativeCaptureClient)Marshal.GetObjectForIUnknown(service); }
        finally { Marshal.Release(service); }
        return capture;
    }

    public nint RenderBuffer(int frames)
    {
        Check(Render().GetBuffer((uint)frames, out nint data), "GetBuffer");
        return data;
    }

    public void RenderRelease(int frames, bool silent)
    {
        Check(Render().ReleaseBuffer((uint)frames, silent ? 2u : 0u), "ReleaseBuffer");
    }

    public uint CaptureNextPacketSize()
    {
        Check(Capture().GetNextPacketSize(out uint frames), "GetNextPacketSize");
        return frames;
    }

    public nint CaptureBuffer(out int frames, out bool silent)
    {
        Check(Capture().GetBuffer(out nint data, out uint count, out uint flags, out _, out _), "GetBuffer(capture)");
        frames = checked((int)count);
        silent = (flags & 2u) != 0;
        return data;
    }

    public void CaptureRelease(int frames) => Check(Capture().ReleaseBuffer((uint)frames), "ReleaseBuffer(capture)");

    public void Dispose()
    {
        if (render != null) { try { Marshal.ReleaseComObject(render); } catch { } render = null; }
        if (capture != null) { try { Marshal.ReleaseComObject(capture); } catch { } capture = null; }
        try { Marshal.ReleaseComObject(client); } catch { }
    }
}

// Declared as one flat interface: COM interop vtable offsets must match the
// native IAudioClient -> IAudioClient2 -> IAudioClient3 layout exactly.
[ComImport, Guid("7ED4EE07-8E67-4CD4-8C1A-2B7A5987AD42"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface NativeAudioClient3
{
    // IAudioClient
    [PreserveSig] int Initialize(int shareMode, uint streamFlags, long bufferDuration, long periodicity, nint format, nint sessionGuid);
    [PreserveSig] int GetBufferSize(out uint frames);
    [PreserveSig] int GetStreamLatency(out long latency);
    [PreserveSig] int GetCurrentPadding(out uint frames);
    [PreserveSig] int IsFormatSupported(int shareMode, nint format, out nint closest);
    [PreserveSig] int GetMixFormat(out nint format);
    [PreserveSig] int GetDevicePeriod(out long defaultPeriod, out long minimumPeriod);
    [PreserveSig] int Start();
    [PreserveSig] int Stop();
    [PreserveSig] int Reset();
    [PreserveSig] int SetEventHandle(nint eventHandle);
    [PreserveSig] int GetService(ref Guid iid, out nint service);
    // IAudioClient2
    [PreserveSig] int IsOffloadCapable(int category, out int capable);
    [PreserveSig] int SetClientProperties(nint properties);
    [PreserveSig] int GetBufferSizeLimits(nint format, int eventDriven, out long minDuration, out long maxDuration);
    // IAudioClient3
    [PreserveSig] int GetSharedModeEnginePeriod(nint format, out uint defaultPeriod, out uint fundamentalPeriod, out uint minPeriod, out uint maxPeriod);
    [PreserveSig] int GetCurrentSharedModeEnginePeriod(out nint format, out uint currentPeriod);
    [PreserveSig] int InitializeSharedAudioStream(uint streamFlags, uint periodFrames, nint format, nint sessionGuid);
}

[ComImport, Guid("F294ACFC-3146-4483-A7BF-ADDCA7C260E2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface NativeRenderClient
{
    [PreserveSig] int GetBuffer(uint framesRequested, out nint data);
    [PreserveSig] int ReleaseBuffer(uint framesWritten, uint flags);
}

[ComImport, Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface NativeCaptureClient
{
    [PreserveSig] int GetBuffer(out nint data, out uint framesRead, out uint flags, out ulong devicePosition, out ulong qpcPosition);
    [PreserveSig] int ReleaseBuffer(uint framesRead);
    [PreserveSig] int GetNextPacketSize(out uint frames);
}

[ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
internal class MMDeviceEnumeratorCom { }

[ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface NativeMMDeviceEnumerator
{
    [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out nint devices);
    [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out NativeMMDevice device);
    [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out NativeMMDevice device);
    [PreserveSig] int RegisterEndpointNotificationCallback(nint client);
    [PreserveSig] int UnregisterEndpointNotificationCallback(nint client);
}

[ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface NativeMMDevice
{
    [PreserveSig] int Activate(ref Guid iid, int clsCtx, nint activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
    [PreserveSig] int OpenPropertyStore(uint access, out nint properties);
    [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
    [PreserveSig] int GetState(out uint state);
}
