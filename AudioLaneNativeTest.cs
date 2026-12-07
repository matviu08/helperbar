using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage;

namespace HelperBar;

// Two separate, quiet, local players. They never publish media metadata or touch user apps.
internal static class AudioLaneNativeTest
{
    internal static string ReadFixtureControl(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream); return reader.ReadToEnd().Trim();
        }
        catch (IOException) { return ""; }
    }
    public static int PlayFixture(string[] args) => Task.Run(() => PlayFixtureCore(args)).GetAwaiter().GetResult();
    // Console fixtures have no dispatcher. Keep WinRT playback in MTA so endpoint
    // notifications never depend on a blocked STA message loop.
    private static int PlayFixtureCore(string[] args)
    {
        var control = args[Array.IndexOf(args, "--audio-lane-fixture") + 1];
        try
        {
            var wave = control + ".wav";
            using (var writer = new BinaryWriter(File.Create(wave)))
            {
                const int rate = 48000, samples = rate * 4, bytes = samples * 4;
                writer.Write(System.Text.Encoding.ASCII.GetBytes("RIFF")); writer.Write(bytes + 36);
                writer.Write(System.Text.Encoding.ASCII.GetBytes("WAVEfmt ")); writer.Write(16); writer.Write((short)1); writer.Write((short)2);
                writer.Write(rate); writer.Write(rate * 4); writer.Write((short)4); writer.Write((short)16);
                writer.Write(System.Text.Encoding.ASCII.GetBytes("data")); writer.Write(bytes);
                for (var i = 0; i < samples; i++)
                {
                    var t = i / (double)rate;
                    var sample = (short)(short.MaxValue * .4 * Math.Sin(t * Math.PI * 440) * (.5 + .5 * Math.Sin(t * Math.PI * 3)));
                    writer.Write(sample); writer.Write(sample);
                }
            }
            using var player = new MediaPlayer();
            player.MediaFailed += (_, e) => File.AppendAllText(control + ".failure", e.Error + " " + e.ExtendedErrorCode.HResult.ToString("X8") + " " + e.ErrorMessage + Environment.NewLine);
            player.CommandManager.IsEnabled = false; player.SystemMediaTransportControls.IsEnabled = false;
            player.Volume = .025; player.IsLoopingEnabled = true;
            player.Source = MediaSource.CreateFromStorageFile(StorageFile.GetFileFromPathAsync(wave).AsTask().GetAwaiter().GetResult());
            player.Play(); var clock = Stopwatch.StartNew(); var previous = "play"; var previousState = "";
            while (clock.Elapsed.TotalSeconds < 100)
            {
                var command = previous;
                // File.WriteAllText briefly truncates the control file. A partial read
                // must never become an extra Play() during an endpoint handoff.
                command = ReadFixtureControl(control);
                if (command is not ("play" or "pause" or "stop")) command = previous;
                if (command == "stop") break;
                if (command != previous) { if (command == "pause") player.Pause(); else player.Play(); previous = command; }
                var state = player.PlaybackSession.PlaybackState.ToString();
                if (state != previousState) { File.WriteAllText(control + ".status", state); previousState = state; }
                Thread.Sleep(70);
            }
            player.Pause(); return 0;
        }
        catch (Exception ex) { File.WriteAllText(control + ".error", ex.ToString()); return 1; }
    }
    public static int Run() => Task.Run(RunCore).GetAwaiter().GetResult();
    private static int RunCore()
    {
        var folder = Path.Combine(AppContext.BaseDirectory, "qa"); Directory.CreateDirectory(folder);
        var report = new List<string>(); var players = new List<(Process Process, string Control)>();
        var before = new List<(uint Pid, int Role, string? Endpoint)>();
        using var devices = new WindowsAudioDevices(); using var policy = new AppAudioPolicy(); using var reader = new WindowsAppAudio(true);
        using var service = new AppAudioService(true);
        var defaults = Enumerable.Range(0, 3).Select(devices.Default).ToArray();
        var exit = 0;
        void Check(bool condition, string label) { if (!condition) throw new InvalidOperationException(label); report.Add("PASS " + label); }
        AppAudio? Find(int pid) => reader.Sample().Apps.FirstOrDefault(a => a.Processes.Any(p => p.Id == pid));
        void Wait(Func<bool> predicate, string label)
        {
            var timeout = Stopwatch.StartNew(); while (timeout.Elapsed.TotalSeconds < 12) { if (predicate()) { report.Add("PASS " + label); return; } Thread.Sleep(90); }
            throw new TimeoutException(label);
        }
        void RecoverStoppedFixture(AppRouteResult result, (Process Process, string Control) player)
        {
            reader.Refresh();
            if (Find(player.Process.Id)?.Active != false) return;
            Check(!result.Applied && (result.Message.Contains("відтворення зупинилося") || result.Message.Contains("після відновлення")),
                "A renderer stopped by Windows is not reported as a successful live switch");
            report.Add("INFO Windows MediaPlayer required an explicit pause/resume after routing; only the owned fixture was resumed.");
            File.WriteAllText(player.Control, "pause");
            Wait(() => ReadFixtureControl(player.Control + ".status") == "Paused", "The owned renderer acknowledges a recovery pause");
            File.WriteAllText(player.Control, "play");
        }
        try
        {
            foreach (var name in new[] { "Voice", "Music" })
            {
                var executable = Path.Combine(AppContext.BaseDirectory, "HelperBar." + name + "Fixture.exe");
                File.Copy(Environment.ProcessPath!, executable, true);
                var control = Path.Combine(folder, name + "-fixture-control.txt"); File.WriteAllText(control, "play");
                var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden };
                start.ArgumentList.Add("--audio-lane-fixture"); start.ArgumentList.Add(control);
                players.Add((Process.Start(start)!, control));
            }
            var voice = players[0]; var music = players[1];
            Wait(() => Find(voice.Process.Id)?.Peak > .0001 && Find(music.Process.Id)?.Peak > .0001, "Two native application sessions expose independent nonzero peaks");
            Check(Find(voice.Process.Id)!.Key != Find(music.Process.Id)!.Key, "Distinct player processes remain separate application groups");
            using var voiceSpectrum = new AudioSpectrum(Find(voice.Process.Id)!.Processes.Single());
            using var musicSpectrum = new AudioSpectrum(Find(music.Process.Id)!.Processes.Single());
            Wait(() => voiceSpectrum.Snapshot.Level > .02 && musicSpectrum.Snapshot.Level > .02,
                "Both process loopback FFTs receive live PCM from their own player");
            File.WriteAllText(voice.Control, "pause");
            Wait(() => Find(voice.Process.Id)?.Peak == 0 && Find(music.Process.Id)?.Peak > .0001, "Pausing voice produces silence only in the left source");
            Wait(() => voiceSpectrum.Snapshot.Level == 0 && musicSpectrum.Snapshot.Level > .02,
                "Music on the same endpoint does not enter the paused voice FFT");
            File.WriteAllText(voice.Control, "play"); File.WriteAllText(music.Control, "pause");
            Wait(() => Find(music.Process.Id)?.Peak == 0 && Find(voice.Process.Id)?.Peak > .0001, "Pausing music produces silence only in the right source");
            Wait(() => musicSpectrum.Snapshot.Level == 0 && voiceSpectrum.Snapshot.Level > .02,
                "Voice on the same endpoint does not enter the paused music FFT");
            File.WriteAllText(music.Control, "play");
            Wait(() => Find(music.Process.Id)?.Peak > .0001, "Both players resume without stealing system media controls");
            var targetApp = Find(voice.Process.Id)!; var otherApp = Find(music.Process.Id)!;
            var otherOutputs = otherApp.OutputIds;
            foreach (var app in new[] { targetApp, otherApp }) foreach (var process in app.Processes) foreach (var role in new[] { 0, 1, 2 })
                before.Add((process.Id, role, policy.Read(process.Id, role)));
            var target = devices.Read().Devices.FirstOrDefault(d => !targetApp.OutputIds.Contains(d.Id));
            if (target == null) throw new InvalidOperationException("A second connected endpoint is required for this native routing test.");
            Wait(() => service.State.Apps.Any(a => a.Key == targetApp.Key), "The production audio worker discovers the live test application");
            var result = service.SelectAsync(targetApp, target.Id).GetAwaiter().GetResult();
            Check(result.Success && (result.Applied || !result.Message.Contains("переключено")), "The worker distinguishes a confirmed switch from a saved choice awaiting playback");
            RecoverStoppedFixture(result, voice);
            Wait(() => { reader.Refresh(); var app = Find(voice.Process.Id); return app?.OutputIds.Contains(target.Id) == true && app.Peak > .0001; }, "Voice actually plays through the chosen alternate endpoint");
            Wait(() => voiceSpectrum.Snapshot.Level > .02 && musicSpectrum.Snapshot.Level > .02,
                "Process FFT follows the nondefault output while the other source keeps its own FFT");
            Check(Find(music.Process.Id)!.OutputIds.SequenceEqual(otherOutputs), "Music continues through its original physical endpoint");
            Check(before.Where(x => otherApp.Processes.Any(p => p.Id == x.Pid)).All(x => policy.Read(x.Pid, x.Role) == x.Endpoint), "The other application's routing preferences are unchanged");
            Check(Enumerable.Range(0, 3).All(role => devices.Default(role) == defaults[role]), "System defaults and the communication default are unchanged");
            File.WriteAllText(voice.Control, "pause");
            Wait(() => Find(voice.Process.Id)?.Active == false, "The alternate-output renderer acknowledges pause before reset");
            File.WriteAllText(voice.Control, "play");
            Wait(() => Find(voice.Process.Id)?.Active == true && Find(voice.Process.Id)?.Peak > .0001, "The alternate-output renderer resumes before reset");
            result = service.SelectAsync(targetApp, null).GetAwaiter().GetResult();
            Check(result.Success && targetApp.Processes.All(p => Enumerable.Range(0, 3).All(role => policy.Read(p.Id, role) == null)), "Default Windows clears only the selected application's override");
            RecoverStoppedFixture(result, voice);
            Wait(() => { reader.Refresh(); return Find(voice.Process.Id)?.OutputIds.Contains(defaults[1]!) == true; }, "Clearing the override returns the test source to the real default output");
            Check(!service.SelectAsync(targetApp, "disconnected-test-endpoint").GetAwaiter().GetResult().Success, "The production worker rejects a disconnected endpoint");
            Check(!service.SelectAsync(targetApp with { Processes = new[] { new AudioProcess(uint.MaxValue, 0) } }, target.Id).GetAwaiter().GetResult().Success, "The production worker rejects stale process identities before changing audio");
        }
        catch (Exception ex) { report.Add("FAIL " + ex); exit = 1; }
        finally
        {
            foreach (var original in before)
                try { policy.Write(original.Pid, original.Role, original.Endpoint); }
                catch (Exception ex) { report.Add("FAIL Restore test-player route: " + ex.Message); exit = 1; }
            foreach (var player in players)
            {
                File.WriteAllText(player.Control, "stop");
                if (!player.Process.WaitForExit(5000)) { player.Process.Kill(); report.Add("FAIL Test player did not stop gracefully"); exit = 1; }
                player.Process.Dispose();
            }
            if (!Enumerable.Range(0, 3).All(role => devices.Default(role) == defaults[role])) { report.Add("FAIL Windows defaults changed"); exit = 1; }
            report.Add("INFO Only owned test-player routes were written; original per-player policies restored.");
            File.WriteAllLines(Path.Combine(folder, "audio-lane-native.txt"), report);
        }
        return exit;
    }
}
