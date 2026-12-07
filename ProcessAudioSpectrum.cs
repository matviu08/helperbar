using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace HelperBar;

public sealed partial class AudioSpectrum
{
    // ABI: Windows SDK mmdeviceapi.h / audioclientactivationparams.h.
    // https://learn.microsoft.com/windows/win32/api/mmdeviceapi/nf-mmdeviceapi-activateaudiointerfaceasync
    private static IAudioClient ActivateProcess(uint pid)
    {
        using var completion = new ActivationCompletion(pid);
        IActivationOperation? operation = null;
        try
        {
            var iid = typeof(IAudioClient).GUID;
            var hr = ActivateAudioInterfaceAsync("VAD\\Process_Loopback", ref iid, completion.Variant, completion, out operation);
            if (hr < 0) { completion.FailedToStart(); Check(hr); }
            return completion.Take();
        }
        finally { Release(operation); }
    }

    [ComVisible(true), Guid("41D949AB-9862-444A-80F6-C261334DA5EB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IActivationCompletion
    { [PreserveSig] int ActivateCompleted(IActivationOperation operation); }

    [ComImport, Guid("72A22D78-CDE4-431D-B8CC-843A71199B6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IActivationOperation
    { [PreserveSig] int GetActivateResult(out int result, [MarshalAs(UnmanagedType.IUnknown)] out object? activated); }

    // A managed COM callable wrapper created in MTA is free threaded. Keep the blob
    // alive until completion, including a late callback after timeout/disposal.
    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    private sealed class ActivationCompletion : IActivationCompletion, IDisposable
    {
        private readonly object gate = new();
        private IntPtr parameters;
        public IntPtr Variant { get; private set; }
        private object? result;
        private int error;
        private bool done, abandoned;
        public ActivationCompletion(uint pid)
        {
            parameters = Marshal.AllocCoTaskMem(12);
            Marshal.WriteInt32(parameters, 1); Marshal.WriteInt32(parameters, 4, unchecked((int)pid)); Marshal.WriteInt32(parameters, 8, 0);
            Variant = Marshal.AllocCoTaskMem(24); Marshal.Copy(new byte[24], 0, Variant, 24);
            Marshal.WriteInt16(Variant, 65); Marshal.WriteInt32(Variant, 8, 12);
            Marshal.WriteIntPtr(Variant, IntPtr.Size == 8 ? 16 : 12, parameters);
        }
        public int ActivateCompleted(IActivationOperation operation)
        {
            lock (gate)
            {
                try
                {
                    error = operation.GetActivateResult(out var activationError, out result);
                    if (error >= 0) error = activationError;
                    if (abandoned) { Release(result); result = null; }
                }
                catch (Exception ex) { error = ex.HResult; }
                finally { FreeParameters(); done = true; Monitor.PulseAll(gate); }
            }
            return 0;
        }
        public IAudioClient Take()
        {
            lock (gate)
            {
                if (!done && !Monitor.Wait(gate, 5000)) throw new TimeoutException("Audio activation timed out.");
                Check(error);
                var client = result as IAudioClient ?? throw new InvalidOperationException("Audio activation returned no client.");
                result = null; return client;
            }
        }
        public void FailedToStart() { lock (gate) FreeParameters(); }
        private void FreeParameters()
        {
            if (parameters != IntPtr.Zero) { Marshal.FreeCoTaskMem(parameters); parameters = IntPtr.Zero; }
            if (Variant != IntPtr.Zero) { Marshal.FreeCoTaskMem(Variant); Variant = IntPtr.Zero; }
        }
        public void Dispose() { lock (gate) { abandoned = true; Release(result); result = null; } }
    }
    [DllImport("Mmdevapi.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int ActivateAudioInterfaceAsync(string device, ref Guid iid, IntPtr parameters,
        IActivationCompletion completion, out IActivationOperation operation);
}
