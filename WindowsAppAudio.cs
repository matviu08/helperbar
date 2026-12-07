using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace HelperBar;

// Render sessions only: no microphone capture, process injection, audio recording or network access.
// https://learn.microsoft.com/windows/win32/api/audiopolicy/nn-audiopolicy-iaudiosessionmanager2
// https://learn.microsoft.com/windows/win32/api/endpointvolume/nn-endpointvolume-iaudiometerinformation
internal sealed class WindowsAppAudio : IDisposable
{
    private readonly IMMDeviceEnumerator enumerator = (IMMDeviceEnumerator)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E"), true)!)!;
    private readonly List<Entry> entries = new();
    private readonly bool includeHelperBar;
    private long lastRefresh;
    public List<string> Diagnostics { get; } = new();
    private sealed record Identity(string Key, string Name, bool Voice, AudioProcess Session, AudioProcess Owner);
    private sealed record Entry(object Handle, IAudioSessionControl2 Control, IAudioMeterInformation? Meter, ISimpleAudioVolume? Volume, Identity App, string Endpoint);
    public WindowsAppAudio(bool includeHelperBar = false) { this.includeHelperBar = includeHelperBar; }
    public void Refresh()
    {
        Diagnostics.Clear();
        var next = new List<Entry>();
        IMMDeviceCollection? collection = null;
        var parents = Parents();
        var identities = new Dictionary<uint, Identity?>();
        try
        {
            Check(enumerator.EnumAudioEndpoints(0, 1, out collection)); Check(collection.GetCount(out var count));
            if (count > 512) throw new InvalidOperationException("Unexpected endpoint count.");
            for (uint i = 0; i < count; i++)
            {
                IMMDevice? device = null; object? manager = null; IAudioSessionEnumerator? sessions = null;
                try
                {
                    Check(collection.Item(i, out device)); Check(device.GetId(out var endpoint));
                    var iid = typeof(IAudioSessionManager2).GUID; Check(device.Activate(ref iid, 23, IntPtr.Zero, out manager));
                    Check(((IAudioSessionManager2)manager).GetSessionEnumerator(out sessions)); Check(sessions.GetCount(out var sessionCount));
                    if (sessionCount > 2048) throw new InvalidOperationException("Unexpected audio-session count.");
                    for (var index = 0; index < sessionCount; index++)
                    {
                        object? handle = null;
                        try
                        {
                            Check(sessions.GetSession(index, out handle)); var control = (IAudioSessionControl2)handle;
                            if (control.IsSystemSoundsSession() == 0) continue;
                            Check(control.GetProcessId(out var pid)); if (pid == 0) continue;
                            if (!identities.TryGetValue(pid, out var identity)) identities[pid] = identity = Identify(pid, parents);
                            if (identity == null) { Diagnostics.Add("Process identity unavailable: " + pid); continue; }
                            if (!includeHelperBar && Path.GetFileNameWithoutExtension(identity.Key).StartsWith("HelperBar", StringComparison.OrdinalIgnoreCase)) continue;
                            next.Add(new(handle, control, handle as IAudioMeterInformation, handle as ISimpleAudioVolume, identity, endpoint)); handle = null;
                        }
                        catch (Exception ex) when (ex is not OutOfMemoryException) { Diagnostics.Add("Session: " + ex.GetType().Name + " " + ex.Message); }
                        finally { Release(handle); }
                    }
                }
                catch (Exception ex) when (ex is not OutOfMemoryException) { Diagnostics.Add("Endpoint: " + ex.GetType().Name + " " + ex.Message); }
                finally { Release(sessions); Release(manager); Release(device); }
            }
        }
        catch { foreach (var entry in next) Release(entry.Handle); throw; }
        finally { Release(collection); }
        foreach (var entry in entries) Release(entry.Handle);
        entries.Clear(); entries.AddRange(next); lastRefresh = Stopwatch.GetTimestamp();
    }
    public AppAudioState Sample()
    {
        if (lastRefresh == 0 || Stopwatch.GetElapsedTime(lastRefresh).TotalSeconds >= 1) Refresh();
        var values = new List<(Entry Entry, bool Active, float Peak)>();
        var debug = includeHelperBar ? new List<string>() : null;
        foreach (var entry in entries)
        {
            try
            {
                Check(entry.Control.GetState(out var state)); if (state == 2) continue;
                debug?.Add(entry.App.Name + " pid=" + entry.App.Session.Id + " state=" + state + " endpoint=" + entry.Endpoint);
                var peak = 0f;
                if (state == 1 && entry.Meter != null)
                {
                    var peakResult = entry.Meter.GetPeakValue(out peak);
                    if (peakResult < 0) { debug?.Add("Meter error " + peakResult.ToString("X8")); peak = 0; }
                }
                if (entry.Volume != null && entry.Volume.GetMute(out var mute) >= 0 && mute) peak = 0;
                values.Add((entry, state == 1, float.IsFinite(peak) ? Math.Clamp(peak, 0, 1) : 0));
            }
            catch (Exception ex) when (ex is not OutOfMemoryException) { debug?.Add("Session read " + ex.HResult.ToString("X8")); }
        }
        return new(values.GroupBy(x => x.Entry.App.Key, StringComparer.OrdinalIgnoreCase).Select(group =>
        {
            var app = group.First().Entry.App;
            return new AppAudio(app.Key, app.Name, app.Voice, group.Any(x => x.Active), group.Max(x => x.Peak),
                // Windows routes audio-session processes. A browser's UI parent may have no
                // audio identity and reject policy queries with E_INVALIDARG.
                group.Select(x => x.Entry.App.Session).Distinct().ToArray(),
                group.Where(x => x.Active).Select(x => x.Entry.Endpoint).Distinct().ToArray());
        }).OrderBy(a => a.Name).ToArray(), Diagnostics: debug?.ToArray());
    }
    private static Identity? Identify(uint id, Dictionary<uint, uint> parents)
    {
        try
        {
            using var session = Process.GetProcessById((int)id);
            var name = session.ProcessName; var ownerId = id; var ownerStart = session.StartTime.ToUniversalTime().Ticks;
            var path = session.MainModule?.FileName ?? name + ".exe";
            var visited = new HashSet<uint> { id }; var next = id;
            for (var depth = 0; depth < 16 && parents.TryGetValue(next, out var parent) && parent != 0 && visited.Add(parent); depth++)
            {
                try
                {
                    using var ancestor = Process.GetProcessById((int)parent);
                    var ancestorStart = ancestor.StartTime.ToUniversalTime().Ticks;
                    if (ancestorStart > ownerStart) break; // Parent PID was reused.
                    if (ancestor.ProcessName.Equals(name, StringComparison.OrdinalIgnoreCase) ||
                        (name.Equals("msedgewebview2", StringComparison.OrdinalIgnoreCase) && AudioLaneSelection.IsVoiceName(ancestor.ProcessName)))
                    {
                        name = ancestor.ProcessName; ownerId = parent; ownerStart = ancestorStart;
                        path = ancestor.MainModule?.FileName ?? name + ".exe";
                    }
                    next = parent;
                }
                catch { break; } // An inaccessible/exited ancestor does not hide the known audio process.
            }
            return new(path.ToLowerInvariant(), AudioLaneSelection.FriendlyName(name), AudioLaneSelection.IsVoiceName(name), new(id, session.StartTime.ToUniversalTime().Ticks), new(ownerId, ownerStart));
        }
        catch { return null; }
    }
    private static Dictionary<uint, uint> Parents()
    {
        var result = new Dictionary<uint, uint>(); var handle = CreateToolhelp32Snapshot(2, 0);
        if (handle == new IntPtr(-1)) return result;
        try
        {
            var entry = new ProcessEntry { Size = (uint)Marshal.SizeOf<ProcessEntry>(), Exe = "" };
            if (Process32First(handle, ref entry)) do { result[entry.Process] = entry.Parent; } while (Process32Next(handle, ref entry));
            return result;
        }
        finally { CloseHandle(handle); }
    }
    public void Dispose() { foreach (var entry in entries) Release(entry.Handle); entries.Clear(); Release(enumerator); }
    private static void Check(int hr) { if (hr < 0) Marshal.ThrowExceptionForHR(hr); }
    private static void Release(object? value) { if (value != null && Marshal.IsComObject(value)) Marshal.ReleaseComObject(value); }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] private struct ProcessEntry
    { public uint Size, Usage, Process; public IntPtr Heap; public uint Module, Threads, Parent; public int Priority; public uint Flags; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Exe; }
    [DllImport("kernel32.dll")] private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint process);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool Process32First(IntPtr handle, ref ProcessEntry entry);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool Process32Next(IntPtr handle, ref ProcessEntry entry);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)] private interface IMMDeviceEnumerator
    { [PreserveSig] int EnumAudioEndpoints(int flow, uint state, out IMMDeviceCollection devices); }
    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)] private interface IMMDeviceCollection
    { [PreserveSig] int GetCount(out uint count); [PreserveSig] int Item(uint index, out IMMDevice device); }
    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)] private interface IMMDevice
    { [PreserveSig] int Activate(ref Guid iid, uint context, IntPtr parameters, [MarshalAs(UnmanagedType.IUnknown)] out object value); void Slot2(); [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id); }
    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)] private interface IAudioSessionManager2
    { void Slot1(); void Slot2(); [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator sessions); }
    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)] private interface IAudioSessionEnumerator
    { [PreserveSig] int GetCount(out int count); [PreserveSig] int GetSession(int index, [MarshalAs(UnmanagedType.IUnknown)] out object session); }
    [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)] private interface IAudioSessionControl2
    {
        [PreserveSig] int GetState(out int state);
        void Slot2(); void Slot3(); void Slot4(); void Slot5(); void Slot6(); void Slot7(); void Slot8(); void Slot9(); void Slot10(); void Slot11();
        [PreserveSig] int GetProcessId(out uint id); [PreserveSig] int IsSystemSoundsSession();
    }
    [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)] private interface IAudioMeterInformation
    { [PreserveSig] int GetPeakValue(out float peak); }
    [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)] private interface ISimpleAudioVolume
    { void Slot1(); void Slot2(); void Slot3(); [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute); }
}
