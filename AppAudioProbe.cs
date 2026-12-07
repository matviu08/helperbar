using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace HelperBar;
internal static class AppAudioProbe
{
    public static int Run() => Task.Run(() =>
    {
        var directory = Path.Combine(AppContext.BaseDirectory, "qa"); Directory.CreateDirectory(directory);
        try
        {
            using var sessions = new WindowsAppAudio(); using var outputs = new WindowsAudioDevices(); using var policy = new AppAudioPolicy();
            var snapshot = sessions.Sample();
            for (var i = 0; i < 15; i++) { Thread.Sleep(100); var next = sessions.Sample(); snapshot = next with { Apps = next.Apps.Select(a => a with { Peak = Math.Max(a.Peak, snapshot.Apps.FirstOrDefault(p => p.Key == a.Key)?.Peak ?? 0) }).ToArray() }; }
            var devices = outputs.Read();
            object Route(AudioProcess process)
            {
                try { return new { process.Id, Alive = process.Alive(), Routes = Enumerable.Range(0, 3).Select(r => policy.Read(process.Id, r)).ToArray() }; }
                catch (Exception ex) { return new { process.Id, Alive = process.Alive(), Error = ex.GetType().Name, Code = ex.HResult.ToString("X8") }; }
            }
            var report = new { Windows = Environment.OSVersion.VersionString, Diagnostics = sessions.Diagnostics.ToArray(), Devices = devices.Devices.Select(d => new { d.Id, d.Name, d.Headphones }), Apps = snapshot.Apps.Select(a => new { a.Name, a.Voice, a.Active, a.Peak, ProcessCount = a.Processes.Length, Outputs = a.OutputIds.Select(id => devices.Devices.FirstOrDefault(d => d.Id == id)?.Name), Routes = a.Processes.Select(Route) }) };
            File.WriteAllText(Path.Combine(directory, "app-audio-probe.json"), JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true })); return 0;
        }
        catch (Exception ex) { File.WriteAllText(Path.Combine(directory, "app-audio-probe.json"), JsonSerializer.Serialize(new { Error = ex.ToString() })); return 1; }
    }).GetAwaiter().GetResult();
}
