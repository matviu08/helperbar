using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

namespace HelperBar;

// Each source owns its capture. Changing the Windows output does not change the source.
internal sealed class AppSpectrum : IDisposable
{
    private readonly Dictionary<AudioProcess, AudioSpectrum> captures = new();
    private AppAudio? app;
    private readonly bool processLoopback = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 20348);
    internal int CaptureCount => captures.Count;
    public bool Available => app != null && (!processLoopback || captures.Values.Any(c => c.Available));
    public string Status => app == null ? "Очікуємо джерело музики" : !processLoopback ? "Рівень звуку застосунку" : captures.Values.FirstOrDefault()?.Status ?? "Очікуємо звуковий потік";
    public void Follow(AppAudio? source)
    {
        app = source;
        var wanted = source?.Processes ?? Array.Empty<AudioProcess>();
        foreach (var process in captures.Keys.Where(p => !wanted.Contains(p)).ToArray())
        { captures[process].Dispose(); captures.Remove(process); }
        if (processLoopback)
            foreach (var process in wanted.Distinct())
                if (!captures.ContainsKey(process) && process.Alive()) captures.Add(process, new AudioSpectrum(process));
    }
    public SpectrumFrame Snapshot
    {
        get
        {
            if (app?.Active != true || app.Peak <= .00015f) return SpectrumFrame.Silent;
            if (!processLoopback)
            {
                var level = SpectrumAnalyzer.Normalize(app.Peak);
                return new(Enumerable.Repeat(level, SpectrumAnalyzer.BandCount).ToArray(), level, level, Stopwatch.GetTimestamp());
            }
            var bands = new float[SpectrumAnalyzer.BandCount]; float volume = 0, bass = 0; long timestamp = 0;
            foreach (var capture in captures.Values)
            {
                var frame = capture.Snapshot;
                volume = Math.Max(volume, frame.Level); bass = Math.Max(bass, frame.Bass); timestamp = Math.Max(timestamp, frame.Timestamp);
                for (var i = 0; i < bands.Length; i++) bands[i] = Math.Max(bands[i], frame.Bands[i]);
            }
            return new(bands, volume, bass, timestamp);
        }
    }
    public void Dispose() { foreach (var capture in captures.Values) capture.Dispose(); captures.Clear(); app = null; }
}
