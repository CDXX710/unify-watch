// Minimal Core Audio interop. Only the members used are declared; earlier vtable slots are placeholders.
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
namespace UnifyWatch;

[StructLayout(LayoutKind.Sequential)] public struct PropKey { public Guid Fmt; public int Pid; }
[StructLayout(LayoutKind.Sequential)] public struct PropVar { public short Vt; short a, b, c; public IntPtr Ptr; IntPtr q; }

[ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IMMDeviceEnumerator {
    void EnumAudioEndpoints(int flow, int mask, out IMMDeviceCollection c);
    void GetDefaultAudioEndpoint(int flow, int role, out IMMDevice d);
    void GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice d);
    void RegisterEndpointNotificationCallback(IMMNotificationClient c);
    void UnregisterEndpointNotificationCallback(IMMNotificationClient c);
}
[ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IMMDeviceCollection { void GetCount(out int n); void Item(int i, out IMMDevice d); }
[ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IMMDevice {
    void Activate(ref Guid iid, int ctx, IntPtr p, [MarshalAs(UnmanagedType.IUnknown)] out object o);
    void OpenPropertyStore(int access, out IPropertyStore s);
    void GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
    void GetState(out int state);
}
[ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IPropertyStore { void GetCount(out int n); void GetAt(int i, out PropKey k); void GetValue(ref PropKey k, out PropVar v); }
[ComVisible(true), Guid("7991EEC9-7E89-4D85-8390-6C703CEC60C0"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IMMNotificationClient {
    [PreserveSig] int OnDeviceStateChanged([MarshalAs(UnmanagedType.LPWStr)] string id, int state);
    [PreserveSig] int OnDeviceAdded([MarshalAs(UnmanagedType.LPWStr)] string id);
    [PreserveSig] int OnDeviceRemoved([MarshalAs(UnmanagedType.LPWStr)] string id);
    [PreserveSig] int OnDefaultDeviceChanged(int flow, int role, [MarshalAs(UnmanagedType.LPWStr)] string id);
    [PreserveSig] int OnPropertyValueChanged([MarshalAs(UnmanagedType.LPWStr)] string id, PropKey key);
}
[ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IAudioMeterInformation { void GetPeakValue(out float p); }
[ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IAudioEndpointVolume { void a(); void b(); void c(); void d(); void e(); void GetMasterVolumeLevel(out float db); void g(); void h(); void i(); void j(); void k(); void l(); void GetMute(out int m); }
[ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IAudioSessionManager2 { void a(); void b(); void GetSessionEnumerator(out IAudioSessionEnumerator e); }
[ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IAudioSessionEnumerator { void GetCount(out int n); void GetSession(int i, out IAudioSessionControl2 s); }
[ComImport, Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IAudioSessionControl2 { void GetState(out int s); void a(); void b(); void c(); void d(); void e(); void f(); void g(); void h(); void i(); void j(); void GetProcessId(out uint pid); }
[ComImport, Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IAudioClient {
    void Initialize(int share, int flags, long dur, long period, IntPtr fmt, IntPtr session);
    void GetBufferSize(out uint n); void GetStreamLatency(out long l); void GetCurrentPadding(out uint n);
    void IsFormatSupported(); void GetMixFormat(out IntPtr f); void GetDevicePeriod(out long a, out long b);
    void Start(); void Stop(); void Reset(); void SetEventHandle(IntPtr h);
    void GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object o);
}
[ComImport, Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IAudioCaptureClient {
    void GetBuffer(out IntPtr data, out uint frames, out uint flags, out ulong devPos, out ulong qpc);
    void ReleaseBuffer(uint frames); void GetNextPacketSize(out uint n);
}

class Endpoint {
    static readonly PropKey NameKey = new() { Fmt = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), Pid = 14 };
    [DllImport("ole32.dll")] static extern int PropVariantClear(ref PropVar v);
    public static IMMDeviceEnumerator CreateEnumerator() =>
        (IMMDeviceEnumerator)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")));

    public IMMDevice Dev; public string Id, Name; public int State;
    IAudioMeterInformation meter; IAudioEndpointVolume vol; IAudioSessionManager2 mgr;

    public static List<Endpoint> List(IMMDeviceEnumerator en, int flow, int mask) {
        var r = new List<Endpoint>(); en.EnumAudioEndpoints(flow, mask, out var c); c.GetCount(out int n);
        for (int i = 0; i < n; i++) { c.Item(i, out var d); var e = new Endpoint { Dev = d }; d.GetId(out e.Id); d.GetState(out e.State); e.Name = FriendlyName(d); r.Add(e); }
        return r;
    }
    /// Which devices Windows uses by default, one line per kind and role.
    public static string[] Defaults(IMMDeviceEnumerator en) {
        var r = new List<string>();
        foreach (int f in new[] { 1, 0 }) for (int role = 0; role < 3; role++) { string n; try { en.GetDefaultAudioEndpoint(f, role, out var d); n = FriendlyName(d); } catch (Exception) { n = "none"; } r.Add($"{(f == 1 ? "recording" : "playback")} role {role}: {n}"); }
        return r.ToArray();
    }
    static string FriendlyName(IMMDevice d) {
        try { d.OpenPropertyStore(0, out var ps); var k = NameKey; ps.GetValue(ref k, out var v); var s = v.Vt == 31 ? Marshal.PtrToStringUni(v.Ptr) : "?"; PropVariantClear(ref v); return s; } catch { return "?"; }
    }
    public T Activate<T>() { var g = typeof(T).GUID; Dev.Activate(ref g, 23, IntPtr.Zero, out var o); return (T)o; }
    public float Peak() { meter ??= Activate<IAudioMeterInformation>(); meter.GetPeakValue(out float p); return p; }
    public string Volume() { try { vol ??= Activate<IAudioEndpointVolume>(); vol.GetMasterVolumeLevel(out float db); vol.GetMute(out int m); return $"{db:0.0}dB mute={m}"; } catch (Exception e) { return $"error 0x{e.HResult:X8}"; } }
    public List<(uint pid, int state)> Sessions() {
        var r = new List<(uint, int)>(); mgr ??= Activate<IAudioSessionManager2>(); mgr.GetSessionEnumerator(out var se); se.GetCount(out int n);
        for (int i = 0; i < n; i++) { se.GetSession(i, out var s); s.GetState(out int st); s.GetProcessId(out uint p); r.Add((p, st)); Marshal.ReleaseComObject(s); }
        Marshal.ReleaseComObject(se); return r;
    }
}
