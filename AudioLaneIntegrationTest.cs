using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace HelperBar;

public sealed partial class IslandWindow
{
    private async Task RunAudioLaneIntegrationTest()
    {
        var folder = Path.Combine(AppContext.BaseDirectory, "qa"); Directory.CreateDirectory(folder);
        var report = new List<string>();
        void Check(bool condition, string label) { if (!condition) throw new InvalidOperationException(label); report.Add("PASS " + label); }
        void CaptureMenu(string name)
        {
            var view = (FrameworkElement)appAudioPopup!.Child; view.UpdateLayout();
            var bitmap = new RenderTargetBitmap((int)Math.Ceiling(view.ActualWidth), (int)Math.Ceiling(view.ActualHeight), 96, 96, PixelFormats.Pbgra32); bitmap.Render(view);
            var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap)); using var file = File.Create(Path.Combine(folder, name)); encoder.Save(file);
        }
        Rect ButtonBounds(Button button) => new(Canvas.GetLeft(button), Canvas.GetTop(button), button.ActualWidth, button.ActualHeight);
        void Preview(string name)
        {
            var bitmap = new RenderTargetBitmap(600, 96, 96, 96, PixelFormats.Pbgra32); bitmap.Render(stage);
            var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap)); using var file = File.Create(Path.Combine(folder, name)); encoder.Save(file);
        }
        try
        {
            settings.OpenOnHover = false; settings.ReducedMotion = false; Ui.ReducedMotion = false; settings.AudioReactive = true;
            settings.AudioSensitivity = 1.33; settings.Body = "#1E1728"; settings.Accent = "#BCACFF";
            SetPosition(); StartAudioControls();
            for (var i = 0; i < 60 && outputService!.State.Loading; i++) await Task.Delay(100);
            Check(!outputService!.State.Loading && outputService.State.Error == null, "Real connected output list is available to both lane menus");
            await RunLiveLaneUiScenario(folder, Check, line => report.Add("INFO " + line));
            var endpoint = outputService.State.DefaultId ?? "fixture-output";
            var voice = new AppAudio("discord.exe", "Discord", true, true, .19f, Array.Empty<AudioProcess>(), new[] { endpoint });
            var music = new AppAudio("opera.exe", "Opera", false, true, .08f, Array.Empty<AudioProcess>(), new[] { endpoint });
            appAudioFixture = new(new[] { voice, music });
            surface.Media = new MediaTrack { Available = true, Playing = true, Source = "Opera", SourceId = "opera.browser", Title = "Local waves · тест", Artist = "HelperBar" };
            await Task.Delay(900); Capture(Path.Combine(folder, "audio-lanes-dual.png"));
            Preview("audio-lanes-dual-preview.png");
            Check(surface.AudioLanes.Split && surface.VoiceBounds.Right < surface.MediaBounds.Left, "Voice is left, media is right, with a separate capsule for each");
            Check(voiceRouteButton!.IsVisible && mediaRouteButton!.IsVisible && surface.VoiceBounds.Contains(ButtonBounds(voiceRouteButton)) && surface.MediaBounds.Contains(ButtonBounds(mediaRouteButton)), "Both route buttons fit completely inside their own capsules");
            var gap = new Point((surface.VoiceBounds.Right + surface.MediaBounds.Left) / 2, 42);
            Check(!IsInside(gap) && IsInside(new Point(surface.VoiceBounds.X + 65, 42)), "The gap between capsules is click-through while each capsule remains interactive");
            Check(surface.VoiceMeter.Level > .1 && surface.MediaMeter.Level > .1, "Both per-application meters animate while their sources play");
            appAudioFixture = new(new[] { voice with { Peak = 0 }, music });
            await Task.Delay(1300);
            Check(surface.VoiceMeter.Level < .01 && surface.MediaMeter.Level > .1, "The displayed voice meter settles to silence without stopping the music meter");
            Check(surface.EyeAudioLevel < .01 && surface.EyeAudioBass < .01, "Voice eyes stay quiet when only music plays");
            appAudioFixture = new(new[] { voice, music });
            voiceRouteButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await Task.Delay(200);
            Check(appAudioPopup?.IsOpen == true && !surface.Expanded && appPickerKey == voice.Key, "The left compact button opens only the voice routing menu without expanding the island");
            Check(appAudioRows!.Children.OfType<Button>().Count() == outputService.State.Devices.Count + 1, "Picker lists every connected endpoint and a reset-to-Windows option");
            Check(appAudioRows.Children.OfType<Button>().Count(b => System.Windows.Automation.AutomationProperties.GetItemStatus(b) == "Фактичний вихід") == 1, "Only the observed physical endpoint is marked as the current output");
            CaptureMenu("audio-lanes-voice-picker.png");
            var twoOutputs = outputService.State.Devices.Take(2).Select(d => d.Id).ToArray();
            appAudioFixture = new(new[] { voice with { OutputIds = twoOutputs }, music }); RenderAppAudioRows(true);
            Check(twoOutputs.Length == 2 && appAudioRows.Children.OfType<Button>().All(b => System.Windows.Automation.AutomationProperties.GetItemStatus(b) != "Фактичний вихід") && appAudioHint!.Text.Contains("кількох"), "Two active streams show an explanation instead of two selected output checkmarks");
            CaptureMenu("audio-lanes-multiple-streams.png");
            appAudioFixture = new(new[] { voice, music }); RenderAppAudioRows(true);
            appAudioSource!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await Task.Delay(100);
            Check(appPickerSources && appAudioRows.Children.OfType<Button>().Count() == 4, "Manual application selection includes moving lanes, automatic selection and both active sources");
            CaptureMenu("audio-lanes-source-picker.png");
            appAudioRows.Children.OfType<Button>().First(b => Equals(b.Tag, music.Key)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await Task.Delay(200);
            Check(surface.AudioLanes.Voice?.Key == music.Key && surface.AudioLanes.Media?.Key != music.Key, "Manually assigned application is never duplicated across both lanes");
            CloseAppAudioPicker(); laneSelection.Choose(true, null);
            await Task.Delay(500); mediaRouteButton!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await Task.Delay(150);
            Check(appPickerKey == music.Key && appAudioPopup?.IsOpen == true, "The right compact button targets the media application");
            appPickerMessage = "Пристрій уже від’єднано. Вибери інший вихід."; RenderAppAudioRows(true); await Task.Delay(100);
            Check(appAudioHint!.Text == appPickerMessage, "A failed route remains visible alongside available alternatives");
            CaptureMenu("audio-lanes-error-picker.png");
            SetExpanded(true); await Task.Delay(600);
            Check(appAudioPopup == null && !voiceRouteButton.IsVisible && !mediaRouteButton.IsVisible, "Expanding closes the detached popup and hides compact controls");
            SetExpanded(false); appAudioFixture = new(new[] { music }); await Task.Delay(650);
            Check(!surface.AudioLanes.Split && mediaRouteButton.IsVisible && !voiceRouteButton.IsVisible && Math.Abs(surface.IslandWidth.Target - 388) < 1 && Math.Abs(surface.IslandHeight.Target - 50) < 1, "Ending the voice application restores a compact 388 by 50 music capsule");
            Capture(Path.Combine(folder, "audio-lanes-single.png"));
            Preview("audio-lanes-single-preview.png");
            var width = surface.IslandWidth.Target;
            surface.Pointer(new Point(surface.MediaBounds.Right - 22, 41), true); surface.Step(.03);
            Check(surface.IslandWidth.Target == width && surface.IslandHeight.Target == 50, "Hovering the small route button does not move or enlarge its hit target");
            surface.Media = new(); appAudioFixture = new(new[] { voice }); await Task.Delay(650);
            Check(surface.AudioLanes.Voice != null && surface.AudioLanes.Media == null && voiceRouteButton.IsVisible && !mediaRouteButton.IsVisible, "A voice call also works when no music is playing");
            Capture(Path.Combine(folder, "audio-lanes-voice-only.png"));
            appAudioFixture = new(new[] { voice with { Name = new string('W', 90) }, music with { Name = new string('M', 90) } });
            surface.Media = new MediaTrack { Available = true, SourceId = "opera", Title = new string('W', 200), Playing = true };
            await Task.Delay(600); Capture(Path.Combine(folder, "audio-lanes-long-titles.png"));
            Check(surface.VoiceBounds.Contains(ButtonBounds(voiceRouteButton)) && surface.MediaBounds.Contains(ButtonBounds(mediaRouteButton)), "Long application and track names preserve both button hit areas");
            settings.ReducedMotion = true; Ui.ReducedMotion = true; await Task.Delay(200);
            Check(surface.VoiceMeter.Level == 0 && surface.MediaMeter.Level == 0, "Reduced motion disables both animated meters");
            surface.PetOnly = true; await Task.Delay(200);
            Check(surface.Mode == IslandMode.Pet && !voiceRouteButton.IsVisible && !mediaRouteButton.IsVisible, "Pet mode keeps priority over audio lanes");
            surface.PetOnly = false; surface.Notify("Тестове нагадування", "happy"); await Task.Delay(200);
            Check(surface.Mode == IslandMode.Notification && !voiceRouteButton.IsVisible && !mediaRouteButton.IsVisible, "Notification cards keep priority and hide audio controls");
            report.Add("INFO Native UI routing writes target only owned test players; appearance cases use private fixtures.");
        }
        catch (Exception ex) { report.Add("FAIL " + ex); Environment.ExitCode = 1; }
        finally { File.WriteAllLines(Path.Combine(folder, "audio-lane-integration.txt"), report); Close(); }
    }

    private async Task RunLiveLaneUiScenario(string folder, Action<bool, string> check, Action<string> info)
    {
        var players = new List<(Process Process, string Control)>();
        using var policy = new AppAudioPolicy();
        var originals = new List<(AudioProcess Process, int Role, string? Endpoint)>();
        var trace = new List<string>();
        void Trace(string label)
        {
            var state = appAudio?.State.Apps.FirstOrDefault(a => players.Count > 0 && a.Processes.Any(p => p.Id == players[0].Process.Id));
            trace.Add(label + " | menu=" + appPickerMessage + " | hint=" + appAudioHint?.Text + " | busy=" + appAudio?.Busy + " | popup=" + appAudioPopup?.IsOpen + " | outputs=" + string.Join(",", state?.OutputIds ?? Array.Empty<string>()) + " | policy=" + (players.Count == 0 ? "" : string.Join(",", Enumerable.Range(0, 3).Select(r => policy.Read((uint)players[0].Process.Id, r) ?? "default"))));
            trace.AddRange(appAudio?.State.Diagnostics ?? Array.Empty<string>());
            File.WriteAllLines(Path.Combine(folder, "audio-ui-routing-trace.txt"), trace);
        }
        async Task WaitFor(Func<bool> predicate, string label)
        {
            for (var i = 0; i < 100 && !predicate(); i++) await Task.Delay(80);
            if (!predicate())
            {
                var lines = new List<string> { label, "menu=" + appPickerKey + " " + appPickerMessage,
                    "media=" + surface.AudioLanes.Media?.Key + " fft=" + musicMotion.Level + " " + mediaAudio.Status + " captures=" + mediaAudio.CaptureCount };
                foreach (var a in ApplicationAudio.Apps)
                    lines.Add(a.Name + " active=" + a.Active + " peak=" + a.Peak + " outputs=" + string.Join(",", a.OutputIds) + " policy=" + string.Join(",", a.Processes.Select(p => policy.Read(p.Id, 1) ?? "default")));
                File.WriteAllLines(Path.Combine(folder, "audio-ui-failure-state.txt"), lines);
            }
            check(predicate(), label);
        }
        try
        {
            foreach (var name in new[] { "Voice", "Music" })
            {
                var executable = Path.Combine(AppContext.BaseDirectory, "HelperBar.Ui" + name + "Fixture.exe");
                File.Copy(Environment.ProcessPath!, executable, true);
                var control = Path.Combine(folder, "ui-" + name + "-control.txt"); File.WriteAllText(control, "play");
                var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden };
                start.ArgumentList.Add("--audio-lane-fixture"); start.ArgumentList.Add(control);
                players.Add((Process.Start(start)!, control));
            }
            appAudio = new AppAudioService(true);
            AppAudio? Find(int pid) => appAudio.State.Apps.FirstOrDefault(a => a.Processes.Any(p => p.Id == pid));
            async Task RecoverStoppedFixture(int index)
            {
                // Windows MediaPlayer can stop its renderer while changing its output,
                // even though PlaybackState stays Playing. Test the reported limitation
                // honestly, then imitate the user resuming only our owned fixture.
                for (var i = 0; i < 60 && (appAudio.Busy || appPickerMessage == null); i++) await Task.Delay(80);
                if (Find(players[index].Process.Id)?.Active != false) return;
                RenderAppAudioRows(true);
                check(appAudioHint?.Text.Contains("Віднови відтворення") == true || appAudioHint?.Text.Contains("відтворення зупинилося") == true || appAudioHint?.Text.Contains("після відновлення") == true,
                    "A stopped renderer is reported as awaiting playback, never as a successful live switch");
                info("Windows MediaPlayer stopped its renderer during routing; explicitly paused/resumed only the owned test player.");
                File.WriteAllText(players[index].Control, "pause");
                await WaitFor(() => AudioLaneNativeTest.ReadFixtureControl(players[index].Control + ".status") == "Paused", "The owned renderer acknowledges the recovery pause");
                File.WriteAllText(players[index].Control, "play");
            }
            await WaitFor(() => players.All(p => Find(p.Process.Id)?.Peak > 0), "Real UI discovers two independently playing test processes");
            var voice = Find(players[0].Process.Id)!; var music = Find(players[1].Process.Id)!;
            foreach (var app in new[] { voice, music }) foreach (var process in app.Processes) foreach (var role in Enumerable.Range(0, 3)) originals.Add((process, role, policy.Read(process.Id, role)));
            laneSelection.Choose(true, voice.Key); laneSelection.Choose(false, music.Key);
            surface.Media = new MediaTrack { Available = true, Playing = true, Source = music.Name, SourceId = music.Key, Title = "Музика · тестовий звук" };
            await WaitFor(() => surface.AudioLanes.Split && voiceRouteButton!.IsVisible, "Both live audio sessions reach the visible compact controls");
            await Task.Delay(500);
            await WaitFor(() => mediaAudio.Available && musicMotion.Level > .02, "The full player receives the selected application's process spectrum");
            SwitchPage("Музика"); SetExpanded(true); await Task.Delay(600);
            check(ReferenceEquals(musicSpectrum!.Motion, musicMotion) && musicMotion.Level > .02, "Expanded music visualizer uses the application spectrum instead of the default device");
            Capture(Path.Combine(folder, "audio-lanes-full-player.png"));
            SetExpanded(false); await Task.Delay(600);
            if (Array.IndexOf(Environment.GetCommandLineArgs(), "--audio-lane-live-preview") >= 0)
            {
                var marker = Path.Combine(folder, "audio-preview-finish.flag"); if (File.Exists(marker)) File.Delete(marker);
                File.WriteAllText(Path.Combine(folder, "audio-preview-ready.txt"), "Ready for native mouse/keyboard verification with owned players.");
                for (var i = 0; i < 75 && !File.Exists(marker); i++) await Task.Delay(1000);
            }
            CloseAppAudioPicker();
            var beforeMusic = Find(players[1].Process.Id)!.OutputIds;
            var target = outputService!.State.Devices.FirstOrDefault(d => !Find(players[0].Process.Id)!.OutputIds.Contains(d.Id));
            check(target != null, "Two connected outputs are available for the real UI switch");
            voiceRouteButton!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Trace("Before switch to " + target!.Id);
            appAudioRows!.Children.OfType<Button>().First(b => Equals(b.Tag, target!.Id)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            try { await WaitFor(() => !appAudio.Busy && Find(players[0].Process.Id)!.OutputIds.Contains(target!.Id), "The real menu click moves only the voice test session to the requested endpoint"); }
            finally { Trace("After switch"); }
            check(Find(players[1].Process.Id)!.OutputIds.SequenceEqual(beforeMusic), "The music endpoint is unchanged after using the voice menu");
            RenderAppAudioRows(true);
            check(System.Windows.Automation.AutomationProperties.GetItemStatus(appAudioRows!.Children.OfType<Button>().First(b => Equals(b.Tag, target!.Id))) == "Фактичний вихід", "The real menu checkmark follows the observed output after the switch");
            File.WriteAllText(players[0].Control, "pause");
            await WaitFor(() => surface.VoiceMeter.Level < .01 && surface.MediaMeter.Level > .02, "Pausing the real voice signal settles only the left on-screen meter");
            check(surface.EyeAudioLevel < .01 && musicMotion.Level > .02, "Music animates the full player while the silent voice eyes remain still");
            File.WriteAllText(players[0].Control, "play"); File.WriteAllText(players[1].Control, "pause");
            await WaitFor(() => surface.VoiceMeter.Level > .02 && musicMotion.Level < .01, "The full player stays quiet when music is paused and voice keeps playing");
            File.WriteAllText(players[1].Control, "play");
            await WaitFor(() => Find(players[0].Process.Id)?.Active == true && Find(players[1].Process.Id)?.Active == true && musicMotion.Level > .02,
                "Both real renderers acknowledge resume before changing another output");
            Trace("Before reset to " + outputService.State.DefaultId);
            appAudioRows.Children.OfType<Button>().First(b => Equals(b.Tag, "default")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await RecoverStoppedFixture(0);
            try { await WaitFor(() => !appAudio.Busy && Find(players[0].Process.Id)!.OutputIds.Contains(outputService.State.DefaultId!), "The real reset menu returns the source to the default endpoint after pause/resume"); }
            catch
            {
                File.WriteAllText(Path.Combine(folder, "audio-reset-diagnostic.txt"), "Menu: " + appPickerMessage + "\nDefault: " + outputService.State.DefaultId + "\nActual: " + string.Join(",", Find(players[0].Process.Id)?.OutputIds ?? Array.Empty<string>()) + "\nPolicy: " + string.Join(",", Enumerable.Range(0, 3).Select(r => policy.Read((uint)players[0].Process.Id, r) ?? "default")));
                throw;
            }
            finally { Trace("After reset"); }
            CloseAppAudioPicker(); mediaRouteButton!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            appAudioRows!.Children.OfType<Button>().First(b => Equals(b.Tag, target!.Id)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await RecoverStoppedFixture(1);
            await WaitFor(() => !appAudio.Busy && Find(players[1].Process.Id)!.OutputIds.Contains(target!.Id) && musicMotion.Level > .02,
                "Routing the music player to a nondefault device keeps its full visualizer alive");
            appAudioRows.Children.OfType<Button>().First(b => Equals(b.Tag, "default")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await RecoverStoppedFixture(1);
            await WaitFor(() => !appAudio.Busy && Find(players[1].Process.Id)!.OutputIds.Contains(outputService.State.DefaultId!) && musicMotion.Level > .02,
                "Returning music to the Windows output also preserves its visualizer");
            settings.AudioReactive = false;
            await WaitFor(() => mediaAudio.CaptureCount == 0 && musicMotion.Level < .01, "Disabling audio reactions releases process captures and silences the full player");
            settings.AudioReactive = true;
            await WaitFor(() => mediaAudio.Available && musicMotion.Level > .02, "Re-enabling reactions resumes the selected source without restarting the app");
            CloseAppAudioPicker(); voiceRouteButton!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            foreach (var original in originals.Where(p => p.Process.Id == players[0].Process.Id)) policy.Write(original.Process.Id, original.Role, original.Endpoint);
            File.WriteAllText(players[0].Control, "stop");
            await WaitFor(() => !appAudio.State.Apps.Any(a => a.Key == voice.Key) && surface.AudioLanes.Voice?.Key != voice.Key, "Closing the real voice process removes its source without leaving a stale lane");
            check(surface.AudioLanes.Media?.Key == music.Key && Find(players[1].Process.Id)?.Active == true, "Music keeps playing when the voice source closes");
            RenderAppAudioRows(true);
            check(appPickerKey == voice.Key && appAudioRows!.Children.OfType<Button>().Count() == 0, "A menu for a closed source cannot accidentally reroute the replacement application");
        }
        finally
        {
            CloseAppAudioPicker(); appAudio?.Dispose(); appAudio = null;
            var restored = true;
            foreach (var original in originals)
                try { if (original.Process.Alive()) policy.Write(original.Process.Id, original.Role, original.Endpoint); }
                catch { restored = false; }
            foreach (var player in players)
            {
                File.WriteAllText(player.Control, "stop");
                await Task.WhenAny(player.Process.WaitForExitAsync(), Task.Delay(5000));
                if (!player.Process.HasExited)
                { player.Process.Kill(); restored = false; }
                player.Process.Dispose();
            }
            laneSelection.Choose(true, null); laneSelection.Choose(false, null); surface.Media = new();
            check(restored, "Owned test processes stop and restore their routes even if a scenario fails");
        }
    }
}
