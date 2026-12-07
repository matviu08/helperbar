using System;
using System.Collections.Generic;
using System.Linq;

namespace HelperBar;
internal static class AudioLaneTests
{
    public static void Run(Action<bool, string> check)
    {
        var voice = new AppAudio("discord.exe", "Discord", true, true, .7f, new[] { new AudioProcess(101, 1) }, new[] { "headphones" });
        var music = new AppAudio("opera.exe", "Opera", false, true, .2f, new[] { new AudioProcess(102, 2), new AudioProcess(103, 3) }, new[] { "speakers" });
        var track = new MediaTrack { Available = true, Source = "Opera", SourceId = "Opera.browser", Playing = true };
        var model = new AudioLaneSelection();
        var state = new AppAudioState(new[] { voice, music });
        var pair = model.Update(state, track, 1);
        check(pair.Voice == voice && pair.Media == music && pair.Split, "Voice applications stay left and the matching media application stays right");
        check(AudioLaneSelection.IsVoiceName("ms-teams") && AudioLaneSelection.IsVoiceName("DiscordCanary") && !AudioLaneSelection.IsVoiceName("opera"), "Desktop Teams and Discord variants are recognized without treating all browser audio as a call");
        var secondMusic = music with { Key = "spotify.exe", Name = "Spotify", Peak = 1 };
        check(model.Update(new(new[] { voice, music, secondMusic }), track, 2).Media == music, "Louder unrelated audio does not steal the selected media player");
        var silentVoice = voice with { Active = false, Peak = 0 };
        check(model.Update(new(new[] { silentVoice, music }), track, 3).Split, "A brief gap in a voice session does not flicker the split layout");
        check(model.Update(new(new[] { silentVoice, music }), track, 10).Voice == null, "An inactive voice session leaves after the grace period");
        var paused = music with { Active = false, Peak = 0 };
        check(model.Update(new(new[] { paused }), track with { Playing = false }, 11).Media == paused, "Paused media metadata retains its real application and output picker");
        check(!model.Update(AppAudioState.Empty, track, 12).Any, "A reader failure clears application lanes instead of displaying fabricated sources");
        model.Choose(true, music.Key); pair = model.Update(state, track, 13);
        check(pair.Voice == music && pair.Media?.Key != music.Key, "Manual voice assignment never duplicates one application across both lanes");
        model.Choose(true, null); model.Choose(false, voice.Key); pair = model.Update(state, track, 14);
        check(pair.Media == voice && pair.Voice?.Key != voice.Key, "Manual media assignment supports applications outside automatic classification");
        var left = new LaneMeter(); var right = new LaneMeter();
        for (var i = 0; i < 100; i++) { left.Step(voice with { Peak = 0 }, .02, 1, true); right.Step(music, .02, 1, true); }
        check(left.Level == 0 && right.Level > .1 && left.Values.All(v => v == 0), "Silence in one process is independent of audio playing in the other");
        left.Step(voice, .02, 1, false); right.Step(music, .02, 1, false);
        check(left.Values.All(v => v == 0) && right.Values.All(v => v == 0), "Reduced motion and disabled audio reactivity stop both lane meters");
        left.Step(voice with { Peak = float.NaN }, .1, 1, true);
        check(float.IsFinite(left.Level), "Invalid peak values cannot contaminate animation state");
        check(LaneMeter.Response(.2f, 1.33) < LaneMeter.Response(.5f, 1.33) && LaneMeter.Response(.5f, 1.33) < LaneMeter.Response(.8f, 1.33) && LaneMeter.Response(.8f, 1.33) < .95, "The user's elevated sensitivity preserves music dynamics instead of flattening all bars at maximum");
        check(LaneMeter.Response(.0001f, 1.33) == 0 && LaneMeter.Response(.01f, 1.33) > 0 && LaneMeter.Response(.01f, 1.33) < .2, "Near-silence stays quiet while a soft test signal still produces a proportionate response");
        model.Choose(true, voice.Key);
        check(model.Update(new(new[] { silentVoice }), new(), 100).Voice == silentVoice, "An explicitly selected paused application remains accessible in its lane");
        var outputs = new[] { "speakers", "headphones" };
        using var policy = new FakePolicy();
        policy.Values[(999, 1)] = "unrelated";
        var result = AppAudioRouting.Select(music, "headphones", outputs, policy, _ => true);
        check(result.Success && music.Processes.All(p => Enumerable.Range(0, 3).All(r => policy.Read(p.Id, r) == "headphones")), "Routing changes every process in the chosen application for all three playback roles");
        check(policy.Values[(999, 1)] == "unrelated" && policy.Writes.All(w => w.Pid is 102 or 103), "Routing does not modify unrelated applications or system-wide defaults");
        check(AppAudioRouting.Select(music, null, outputs, policy, _ => true).Success && music.Processes.All(p => Enumerable.Range(0, 3).All(r => policy.Read(p.Id, r) == null)), "Reset clears only the chosen application's output preferences");
        var count = policy.Writes.Count;
        check(!AppAudioRouting.Select(music, "missing", outputs, policy, _ => true).Success && count == policy.Writes.Count, "Disconnected destinations are rejected before any routing writes");
        check(!AppAudioRouting.Select(music, "speakers", outputs, policy, p => p.Id != 103).Success && count == policy.Writes.Count, "Closed or reused process identities are rejected before any writes");
        using var partial = new FakePolicy { FailOnceAt = 3 };
        foreach (var process in music.Processes) foreach (var role in Enumerable.Range(0, 3)) partial.Values[(process.Id, role)] = "speakers";
        check(!AppAudioRouting.Select(music, "headphones", outputs, partial, _ => true).Success && music.Processes.All(p => Enumerable.Range(0, 3).All(r => partial.Read(p.Id, r) == "speakers")), "A partial driver failure restores every already changed app role, including the failing write");
        using var ignored = new FakePolicy { IgnoreWrites = true };
        check(!AppAudioRouting.Select(voice, "headphones", outputs, ignored, _ => true).Success, "A silent driver refusal never reports successful routing");
        using var failingRead = new FakePolicy { FailRead = true };
        check(!AppAudioRouting.Select(voice, "headphones", outputs, failingRead, _ => true).Success && failingRead.Writes.Count == 0, "An unreadable previous route prevents an unsafe partial update");
        using var reset = new FakePolicy();
        foreach (var role in Enumerable.Range(0, 3)) reset.Values[(101, role)] = "headphones";
        check(AppAudioRouting.Select(voice, null, outputs, reset, _ => true, new[] { "speakers", "speakers", "headphones" }).Success && reset.Writes.Count == 5 && Enumerable.Range(0, 3).All(r => reset.Read(101, r) == null), "Reset requests the real role defaults before clearing persistent app preferences");
        using var resetFailure = new FakePolicy { FailOnceAt = 2 };
        foreach (var role in Enumerable.Range(0, 3)) resetFailure.Values[(101, role)] = "headphones";
        check(!AppAudioRouting.Select(voice, null, outputs, resetFailure, _ => true, new[] { "speakers", "speakers", "speakers" }).Success && Enumerable.Range(0, 3).All(r => resetFailure.Read(101, r) == "headphones"), "Failed reset rolls back both its temporary default request and its clear operation");
    }
    private sealed class FakePolicy : IAppAudioPolicy
    {
        public Dictionary<(uint Pid, int Role), string?> Values { get; } = new();
        public List<(uint Pid, int Role)> Writes { get; } = new();
        public int FailOnceAt;
        public bool IgnoreWrites, FailRead;
        public string? Read(uint pid, int role) { if (FailRead) throw new InvalidOperationException(); return Values.GetValueOrDefault((pid, role)); }
        public void Write(uint pid, int role, string? endpoint) { Writes.Add((pid, role)); if (!IgnoreWrites) Values[(pid, role)] = endpoint; if (Writes.Count == FailOnceAt) throw new InvalidOperationException(); }
        public void Dispose() { }
    }
}
