using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

namespace HelperBar;

internal sealed record AudioProcess(uint Id, long Started)
{
    public bool Alive()
    {
        try { using var process = Process.GetProcessById((int)Id); return !process.HasExited && process.StartTime.ToUniversalTime().Ticks == Started; }
        catch { return false; }
    }
}
internal sealed record AppAudio(string Key, string Name, bool Voice, bool Active, float Peak, AudioProcess[] Processes, string[] OutputIds);
internal sealed record AppAudioState(AppAudio[] Apps, bool Available = true, string? Error = null, string[]? Diagnostics = null)
{
    public static readonly AppAudioState Empty = new(Array.Empty<AppAudio>(), false);
}
internal sealed record AudioLanePair(AppAudio? Voice, AppAudio? Media)
{
    public static readonly AudioLanePair Empty = new(null, null);
    public bool Any => Voice != null || Media != null;
    public bool Split => Voice != null && Media != null;
}
internal sealed class AudioLaneSelection
{
    private readonly Dictionary<string, double> seen = new(StringComparer.OrdinalIgnoreCase);
    private string? lastVoice, lastMedia;
    public string? VoiceChoice { get; private set; }
    public string? MediaChoice { get; private set; }
    public void Choose(bool voice, string? key)
    {
        if (voice) { VoiceChoice = key; if (MediaChoice == key) MediaChoice = null; }
        else { MediaChoice = key; if (VoiceChoice == key) VoiceChoice = null; }
    }
    public AudioLanePair Update(AppAudioState state, MediaTrack track, double now)
    {
        if (!state.Available) { seen.Clear(); return AudioLanePair.Empty; }
        foreach (var app in state.Apps.Where(a => a.Active)) seen[app.Key] = now;
        foreach (var key in seen.Where(p => now - p.Value > 6).Select(p => p.Key).ToArray()) seen.Remove(key);
        var candidates = state.Apps.Where(a => a.Active || seen.ContainsKey(a.Key) || Matches(a, track) || a.Key == VoiceChoice || a.Key == MediaChoice).ToArray();
        AppAudio? Pick(string? key) => candidates.FirstOrDefault(a => a.Key == key);
        var voice = Pick(VoiceChoice) ?? candidates.Where(a => a.Voice && a.Key != MediaChoice)
            .OrderByDescending(a => a.Active).ThenByDescending(a => a.Key == lastVoice).ThenByDescending(a => a.Peak).FirstOrDefault();
        var media = candidates.Where(a => a.Key != voice?.Key && (!a.Voice || a.Key == MediaChoice))
            .OrderByDescending(a => a.Key == MediaChoice).ThenByDescending(a => Matches(a, track))
            .ThenByDescending(a => a.Active).ThenByDescending(a => a.Key == lastMedia).ThenByDescending(a => a.Peak).FirstOrDefault();
        lastVoice = voice?.Key; lastMedia = media?.Key;
        return new(voice, media);
    }
    public static bool Matches(AppAudio app, MediaTrack track) => track.Available &&
        (track.Source.Contains(app.Name, StringComparison.OrdinalIgnoreCase) ||
         track.SourceId.Contains(System.IO.Path.GetFileNameWithoutExtension(app.Key), StringComparison.OrdinalIgnoreCase));
    public static bool IsVoiceName(string name) => name.ToLowerInvariant() is "discord" or "discordcanary" or "discordptb" or "teams" or "ms-teams" or "zoom" or "skype" or "slack" or "telegram" or "whatsapp" or "signal" or "viber";
    public static string FriendlyName(string name) => name.ToLowerInvariant() switch
    {
        "discord" or "discordcanary" or "discordptb" => "Discord", "ms-teams" or "teams" => "Microsoft Teams",
        "msedge" => "Edge", "chrome" => "Chrome", "opera" => "Opera", "firefox" => "Firefox",
        "spotify" => "Spotify", "zoom" => "Zoom", "slack" => "Slack", "telegram" => "Telegram", _ => name
    };
}

// A history of actual application peaks, not a made-up frequency spectrum.
internal sealed class LaneMeter
{
    public float[] Values { get; } = new float[5];
    public float Level { get; private set; }
    private double elapsed;
    private string? key;
    public void Step(AppAudio? app, double dt, double sensitivity, bool enabled)
    {
        if (app?.Key != key) { Array.Clear(Values); Level = 0; key = app?.Key; elapsed = 0; }
        var peak = app?.Peak ?? 0;
        var target = enabled && app?.Active == true ? Response(peak, sensitivity) : 0;
        Level += (float)((target - Level) * (1 - Math.Exp(-Math.Clamp(dt, 0, .2) / (target > Level ? .045 : .14))));
        if (!enabled) { Array.Clear(Values); Level = 0; return; }
        elapsed += dt;
        if (elapsed >= .075) { elapsed %= .075; Array.Copy(Values, 1, Values, 0, Values.Length - 1); Values[^1] = Level; }
    }
    internal static float Response(float peak, double sensitivity) => !float.IsFinite(peak) || peak < .00015f || !double.IsFinite(sensitivity) ? 0 :
        (float)(1 - Math.Exp(-1.8 * Math.Pow(Math.Clamp(peak, 0, 1), .65) * Math.Clamp(sensitivity, 0, 2.4)));
}

internal interface IAppAudioPolicy : IDisposable
{
    string? Read(uint pid, int role);
    void Write(uint pid, int role, string? endpoint);
}
internal sealed record AppRouteResult(bool Success, string Message, bool Applied = false, string[]? ExpectedOutputs = null);
internal static class AppAudioRouting
{
    public static AppRouteResult Select(AppAudio app, string? endpoint, string[] connected, IAppAudioPolicy policy, Func<AudioProcess, bool> alive, string?[]? defaults = null, Action? settleReset = null)
    {
        if (endpoint != null && !connected.Contains(endpoint)) return new(false, "Пристрій уже від’єднано. Вибери інший вихід.");
        if (app.Processes.Length == 0 || app.Processes.Any(p => !alive(p))) return new(false, "Застосунок уже змінився або закрився. Онови список.");
        var before = new List<(AudioProcess Process, int Role, string? Endpoint)>();
        var attempted = new List<(AudioProcess Process, int Role, string? Endpoint, string? Expected)>();
        try
        {
            // Read all values before writing any; never change a system-wide default.
            foreach (var process in app.Processes.Distinct())
                foreach (var role in new[] { 0, 1, 2 }) before.Add((process, role, policy.Read(process.Id, role)));
            // Apply every role before clearing any override: otherwise a paused
            // renderer can reopen using a different role that still points at the old device.
            if (endpoint == null && defaults is { Length: 3 })
            {
                foreach (var previous in before.Where(p => p.Endpoint != null))
                    if (defaults[previous.Role] is { } target && connected.Contains(target))
                        WriteChange(previous.Process, previous.Role, previous.Endpoint, target);
                if (attempted.Count > 0) settleReset?.Invoke();
            }
            foreach (var previous in before)
                WriteChange(previous.Process, previous.Role, policy.Read(previous.Process.Id, previous.Role), endpoint);
            return new(true, "Вихід для «" + app.Name + "» збережено у Windows.");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            var restored = true;
            foreach (var previous in attempted.AsEnumerable().Reverse())
            {
                if (!alive(previous.Process)) continue; // Never write to a recycled PID.
                try
                {
                    if (policy.Read(previous.Process.Id, previous.Role) != previous.Expected) continue;
                    policy.Write(previous.Process.Id, previous.Role, previous.Endpoint);
                    restored &= policy.Read(previous.Process.Id, previous.Role) == previous.Endpoint;
                }
                catch { restored = false; }
            }
            return new(false, restored ? "Windows не дозволила змінити вихід цього застосунку. Відкрий мікшер звуку." : "Вихід змінився частково. Перевір цей застосунок у мікшері Windows.");
        }
        void WriteChange(AudioProcess process, int role, string? old, string? next)
        {
            if (old == next) return;
            if (!alive(process)) throw new InvalidOperationException("Process ended.");
            attempted.Add((process, role, old, next)); policy.Write(process.Id, role, next);
            if (policy.Read(process.Id, role) != next) throw new InvalidOperationException("Policy did not confirm the route.");
        }
    }
}
