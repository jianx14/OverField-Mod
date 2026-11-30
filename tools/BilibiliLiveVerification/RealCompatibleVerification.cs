using System.Diagnostics;
using System.Text;
using BilibiliScreenModule;

internal static class RealCompatibleVerification
{
    internal static async Task Run(string executable, long room)
    {
        BilibiliMediaTools.FfmpegPath = executable;
        using var live = new LiveSource();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(55));
        using var http = new HttpClient();
        var files = new List<string>();
        try
        {
            var watch = Stopwatch.StartNew();
            string url = await live.ResolveCompatibleAsync(room, timeout.Token);
            if (live.CompletedSegmentCount < 1) throw new Exception("ResolveCompatibleAsync returned before a subsequent segment was completed");
            string firstUrl = url;
            for (int i = 0; i < 2; i++)
            {
                byte[] data = await http.GetByteArrayAsync(url, timeout.Token);
                string boxes = Encoding.Latin1.GetString(data);
                if (!boxes.Contains("ftyp") || !boxes.Contains("moov") || boxes.Contains("moof")) throw new Exception("Not sealed ordinary MP4");
                string file = Path.Combine(AppContext.BaseDirectory, "real-live-" + Guid.NewGuid().ToString("N") + ".mp4");
                files.Add(file); await File.WriteAllBytesAsync(file, data, timeout.Token);
                var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true };
                foreach (var a in new[] { "-hide_banner", "-loglevel", "error", "-i", file, "-f", "null", "-" }) start.ArgumentList.Add(a);
                using var process = Process.Start(start)!; var err = process.StandardError.ReadToEndAsync(); var output = process.StandardOutput.ReadToEndAsync();
                await process.WaitForExitAsync(timeout.Token); await err; await output;
                if (process.ExitCode != 0) throw new Exception("Decoder rejected sealed MP4");
                Console.WriteLine("PASS real compatible room=" + room + " segment=" + (i + 1) + " bytes=" + data.Length + " decoded=true elapsed=" + watch.Elapsed.TotalSeconds.ToString("F1"));
                if (i == 0)
                {
                    while (!live.TryTakeNext(out url)) await Task.Delay(100, timeout.Token);
                    if (url == firstUrl) throw new Exception("first compatible segment was replayed");
                }
            }
        }
        catch { Console.WriteLine("FAIL real compatible status=" + live.Status + " reason=" + (live.Error ?? "test failed")); throw; }
        finally { live.Dispose(); foreach (string file in files) if (File.Exists(file)) File.Delete(file); }
    }
}
