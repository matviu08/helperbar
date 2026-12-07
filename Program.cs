using System;
using System.IO;
using System.Threading;
using System.Windows;

namespace HelperBar;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (Array.IndexOf(args, "--self-test") >= 0) return SelfTests.Run();
        if (Array.IndexOf(args, "--shutdown") >= 0) { Native.StopExisting(); return 0; }
        if (Array.IndexOf(args, "--media-probe") >= 0) return MediaProbe.RunAsync().GetAwaiter().GetResult();
        if (Array.IndexOf(args, "--battery-probe") >= 0) return BatteryProbe.RunAsync().GetAwaiter().GetResult();
        if (Array.IndexOf(args, "--audio-probe") >= 0) return AudioProbe.Run();
        if (Array.IndexOf(args, "--app-audio-probe") >= 0) return AppAudioProbe.Run();
        if (Array.IndexOf(args, "--audio-lane-fixture") >= 0) return AudioLaneNativeTest.PlayFixture(args);
        if (Array.IndexOf(args, "--audio-lane-native-test") >= 0) return AudioLaneNativeTest.Run();
        var audioLaneTest = Array.IndexOf(args, "--audio-lane-test") >= 0 || Array.IndexOf(args, "--audio-lane-live-preview") >= 0;
        var audioOutputTest = Array.IndexOf(args, "--audio-output-test") >= 0;
        var reminderTest = Array.IndexOf(args, "--reminder-test") >= 0;
        var todoTest = Array.IndexOf(args, "--todo-test") >= 0;
        var fileDropTest = Array.IndexOf(args, "--file-drop-test") >= 0;
        var profileTest = Array.IndexOf(args, "--profile-test") >= 0;
        var musicTest = Array.IndexOf(args, "--music-test") >= 0;
        var dailyTest = Array.IndexOf(args, "--daily-test") >= 0;
        var homeTest = Array.IndexOf(args, "--home-test") >= 0;
        var batteryTest = Array.IndexOf(args, "--battery-test") >= 0;
        var fullscreenTest = Array.IndexOf(args, "--fullscreen-test") >= 0;
        var deviceNoticeTest = Array.IndexOf(args, "--device-notice-test") >= 0;
        var testMode = Array.IndexOf(args, "--smoke-test") >= 0 || audioLaneTest || musicTest || dailyTest || homeTest || batteryTest || fullscreenTest || deviceNoticeTest || audioOutputTest || reminderTest || todoTest || fileDropTest || profileTest;
        using var singleInstance = new Mutex(true, "Local\\HelperBar.Personal.Island", out var first);
        if (!first) { if (testMode) return 2; if (Array.IndexOf(args, "--startup") < 0) Native.NotifyExisting(); return 0; }
        var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
        app.DispatcherUnhandledException += (_, e) =>
        {
            try { Directory.CreateDirectory(Settings.DataDirectory); File.AppendAllText(Path.Combine(Settings.DataDirectory, "error.log"), DateTime.Now + " " + e.Exception + Environment.NewLine); } catch { }
            MessageBox.Show("Не вдалося виконати дію. Журнал: " + Path.Combine(Settings.DataDirectory, "error.log") + "\n" + e.Exception.Message, "HelperBar");
            e.Handled = true;
        };
        app.Run(new IslandWindow(testMode, Array.IndexOf(args, "--inspect") >= 0, musicTest, dailyTest, homeTest, batteryTest, fullscreenTest, deviceNoticeTest, audioOutputTest, reminderTest, todoTest, fileDropTest, profileTest, audioLaneTest));
        return Environment.ExitCode;
    }
}
