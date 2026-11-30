using System.Reflection;
using BilibiliScreenModule;

internal static class CompatibleBounds
{
    internal static int Run()
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        using var live = new LiveSource();
        var directory = Path.Combine(AppContext.BaseDirectory, "bounds-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        int checks = 0;
        try
        {
            typeof(LiveSource).GetField("compatibleDirectory", flags)!.SetValue(live, directory);
            var publish = typeof(LiveSource).GetMethod("PublishClosedSegments", flags)!;
            var list = Path.Combine(directory, "segments.csv");
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < 100; i++)
            {
                var path = Path.Combine(directory, "segment-" + i.ToString("D5") + ".mp4");
                File.WriteAllBytes(path, new byte[2048]);
                File.WriteAllLines(list, Enumerable.Range(Math.Max(0, i - 11), Math.Min(12, i + 1)).Select(n => "segment-" + n.ToString("D5") + ".mp4,0,4"));
                publish.Invoke(live, new object[] { "test", directory, list, seen });
                if (live.CompletedSegmentCount > 8 || Directory.GetFiles(directory, "*.mp4").Length > 8 || seen.Count > 12) throw new Exception("Bounded ring/list regression");
                checks++;
            }
            string oversized = Path.Combine(directory, "segment-00100.mp4");
            using (var output = new FileStream(oversized, FileMode.Create)) output.SetLength(64L * 1024 * 1024 + 1);
            File.WriteAllText(list, "segment-00100.mp4,0,4\n");
            publish.Invoke(live, new object[] { "test", directory, list, seen });
            if (File.Exists(oversized)) throw new Exception("Oversized completed segment retained"); checks++;
            Console.WriteLine("PASS compatibility ring/metadata/oversize: " + checks + " assertions");
            return checks;
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }
}
