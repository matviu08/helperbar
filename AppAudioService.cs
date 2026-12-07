using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace HelperBar;

internal sealed class AppAudioService : IDisposable
{
    private readonly object gate = new();
    private readonly AutoResetEvent wake = new(false);
    private readonly Thread worker;
    private readonly bool includeHelperBar;
    private volatile bool stopped;
    private AppAudioState state = AppAudioState.Empty;
    private (AppAudio App, string? Endpoint, TaskCompletionSource<AppRouteResult> Completion)? pending;
    private bool busy;
    public AppAudioState State => Volatile.Read(ref state);
    public bool Busy { get { lock (gate) return busy; } }
    public AppAudioService(bool includeHelperBar = false)
    {
        this.includeHelperBar = includeHelperBar;
        worker = new Thread(Run) { Name = "HelperBar application audio", IsBackground = true };
        worker.SetApartmentState(ApartmentState.MTA); worker.Start();
    }
    public Task<AppRouteResult> SelectAsync(AppAudio app, string? endpoint)
    {
        lock (gate)
        {
            if (stopped || busy) return Task.FromResult(new AppRouteResult(false, "Дочекайся завершення перемикання."));
            var completion = new TaskCompletionSource<AppRouteResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            pending = (app, endpoint, completion); busy = true; wake.Set(); return completion.Task;
        }
    }
    private void Run()
    {
        var initialized = CoInitializeEx(IntPtr.Zero, 0) >= 0;
        WindowsAppAudio? reader = null; AppAudioPolicy? policy = null;
        try
        {
            while (!stopped)
            {
                (AppAudio App, string? Endpoint, TaskCompletionSource<AppRouteResult> Completion)? request;
                lock (gate) { request = pending; pending = null; }
                try
                {
                    reader ??= new WindowsAppAudio(includeHelperBar);
                    if (request is { } choice)
                    {
                        AppRouteResult result;
                        try
                        {
                            reader.Refresh(); var fresh = reader.Sample().Apps.FirstOrDefault(a => a.Key == choice.App.Key);
                            if (fresh == null || choice.App.Processes.Any(p => !p.Alive())) result = new(false, "Джерело вже закрилося. Вибери актуальний застосунок.");
                            else
                            {
                                using var devices = new WindowsAudioDevices(); policy ??= new AppAudioPolicy();
                                var defaults = Enumerable.Range(0, 3).Select(devices.Default).ToArray();
                                result = AppAudioRouting.Select(fresh, choice.Endpoint, devices.Read().Devices.Select(d => d.Id).ToArray(), policy, p => p.Alive(), defaults, () =>
                                {
                                    // Give an existing (possibly resuming) renderer time to consume
                                    // the requested route before removing the temporary overrides.
                                    for (var attempt = 0; attempt < 12 && !stopped; attempt++)
                                    {
                                        Thread.Sleep(75); reader.Refresh(); var snapshot = reader.Sample();
                                        Volatile.Write(ref state, snapshot);
                                        var observed = snapshot.Apps.FirstOrDefault(a => a.Key == fresh.Key);
                                        if (observed?.OutputIds.Length > 0 && observed.OutputIds.All(id => defaults.Contains(id))) break;
                                    }
                                });
                                if (result.Success)
                                {
                                    var expected = choice.Endpoint == null ? defaults.Where(id => id != null).Select(id => id!).Distinct().ToArray() : new[] { choice.Endpoint };
                                    AppAudio? observed = null;
                                    var confirmedSamples = 0;
                                    for (var attempt = 0; attempt < 20 && !stopped; attempt++)
                                    {
                                        Thread.Sleep(75); reader.Refresh(); var snapshot = reader.Sample(); Volatile.Write(ref state, snapshot);
                                        observed = snapshot.Apps.FirstOrDefault(a => a.Key == fresh.Key);
                                        confirmedSamples = observed?.Active == true && observed.OutputIds.Length > 0 && observed.OutputIds.All(id => expected.Contains(id)) ? confirmedSamples + 1 : 0;
                                        if (confirmedSamples >= 3)
                                        { result = result with { Applied = true, Message = "Звук «" + fresh.Name + "» переключено." }; break; }
                                        if (!fresh.Active && observed?.Active != true && attempt >= 2) break;
                                    }
                                    result = result with { ExpectedOutputs = expected };
                                    if (!result.Applied)
                                        result = result with { Message = !fresh.Active && observed?.Active != true
                                            ? "Вихід збережено. Перевір його після відновлення відтворення."
                                            : observed?.Active != true
                                                ? "Windows зберегла вихід, але відтворення зупинилося. Увімкни його знову в застосунку."
                                                : "Windows зберегла вихід, але застосунок ще грає через інший пристрій. Вибери «За замовчуванням» у його налаштуваннях звуку." };
                                }
                            }
                        }
                        catch (Exception ex) when (ex is not OutOfMemoryException) { result = new(false, "Ця Windows не дозволила перемкнути застосунок. Скористайся мікшером звуку."); }
                        lock (gate) busy = false;
                        choice.Completion.TrySetResult(result);
                    }
                    Volatile.Write(ref state, reader.Sample());
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    Volatile.Write(ref state, new(Array.Empty<AppAudio>(), false, "Не вдалося прочитати звук застосунків."));
                    request?.Completion.TrySetResult(new(false, "Не вдалося прочитати джерело звуку."));
                    lock (gate) busy = false;
                    reader?.Dispose(); reader = null; wake.WaitOne(1000);
                }
                wake.WaitOne(60);
            }
        }
        finally
        {
            reader?.Dispose(); policy?.Dispose();
            lock (gate) { pending?.Completion.TrySetResult(new(false, "HelperBar закривається.")); pending = null; busy = false; }
            if (initialized) CoUninitialize();
            wake.Dispose();
        }
    }
    public void Dispose() { lock (gate) { if (stopped) return; stopped = true; wake.Set(); } worker.Join(700); }
    [DllImport("ole32.dll")] private static extern int CoInitializeEx(IntPtr reserved, uint apartment);
    [DllImport("ole32.dll")] private static extern void CoUninitialize();
}
