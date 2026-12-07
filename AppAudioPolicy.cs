using System;
using System.Runtime.InteropServices;

namespace HelperBar;

// The per-application endpoint ABI is undocumented. Isolated from the supported Core Audio reader.
// ABI references (not an application dependency):
// https://github.com/File-New-Project/EarTrumpet/blob/master/EarTrumpet/Interop/MMDeviceAPI/IAudioPolicyConfigFactoryVariantFor21H2.cs
// https://github.com/File-New-Project/EarTrumpet/blob/master/EarTrumpet/Interop/MMDeviceAPI/IAudioPolicyConfigFactoryVariantForDownlevel.cs
internal sealed class AppAudioPolicy : IAppAudioPolicy
{
    private const string Prefix = @"\\?\SWD#MMDEVAPI#", Suffix = "#{e6327cad-dcec-4949-ae8a-991e976a79d2}";
    private IntPtr factory;
    private readonly ReadEndpoint read;
    private readonly WriteEndpoint write;
    public AppAudioPolicy()
    {
        var name = HString("Windows.Media.Internal.AudioPolicyConfig");
        try
        {
            var current = new Guid("ab3d4648-e242-459f-b02f-541c70306324");
            var hr = RoGetActivationFactory(name, ref current, out factory);
            if (hr < 0)
            {
                var older = new Guid("2a59116d-6c4f-45e0-a74f-707e3fef9258");
                Check(RoGetActivationFactory(name, ref older, out factory));
            }
            // IUnknown (3), IInspectable (3), 19 preceding audio-policy methods.
            var table = Marshal.ReadIntPtr(factory);
            write = Marshal.GetDelegateForFunctionPointer<WriteEndpoint>(Marshal.ReadIntPtr(table, 25 * IntPtr.Size));
            read = Marshal.GetDelegateForFunctionPointer<ReadEndpoint>(Marshal.ReadIntPtr(table, 26 * IntPtr.Size));
        }
        catch { if (factory != IntPtr.Zero) Marshal.Release(factory); factory = IntPtr.Zero; throw; }
        finally { WindowsDeleteString(name); }
    }
    public string? Read(uint pid, int role)
    {
        IntPtr value = IntPtr.Zero;
        try
        {
            Check(read(factory, pid, 0, role, out value));
            var pointer = WindowsGetStringRawBuffer(value, out var length);
            var result = length == 0 ? null : Marshal.PtrToStringUni(pointer, checked((int)length));
            if (result == null) return null;
            if (result.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)) result = result[Prefix.Length..];
            if (result.EndsWith(Suffix, StringComparison.OrdinalIgnoreCase)) result = result[..^Suffix.Length];
            return result;
        }
        finally { WindowsDeleteString(value); }
    }
    public void Write(uint pid, int role, string? endpoint)
    {
        var value = endpoint == null ? IntPtr.Zero : HString(Prefix + endpoint + Suffix);
        try { Check(write(factory, pid, 0, role, value)); }
        finally { WindowsDeleteString(value); }
    }
    public void Dispose() { if (factory != IntPtr.Zero) { Marshal.Release(factory); factory = IntPtr.Zero; } }
    private static IntPtr HString(string value) { Check(WindowsCreateString(value, (uint)value.Length, out var pointer)); return pointer; }
    private static void Check(int result) { if (result < 0) Marshal.ThrowExceptionForHR(result); }
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int ReadEndpoint(IntPtr self, uint pid, int flow, int role, out IntPtr value);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int WriteEndpoint(IntPtr self, uint pid, int flow, int role, IntPtr value);
    [DllImport("combase.dll", CharSet = CharSet.Unicode)] private static extern int WindowsCreateString(string value, uint length, out IntPtr result);
    [DllImport("combase.dll")] private static extern int WindowsDeleteString(IntPtr value);
    [DllImport("combase.dll")] private static extern IntPtr WindowsGetStringRawBuffer(IntPtr value, out uint length);
    [DllImport("combase.dll")] private static extern int RoGetActivationFactory(IntPtr name, ref Guid iid, out IntPtr factory);
}
