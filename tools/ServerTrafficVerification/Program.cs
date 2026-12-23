using System.Text.Json;
using ServerTraffic;

string temp = Path.Combine(Path.GetTempPath(), "traffic-verify-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(temp);
Environment.SetEnvironmentVariable("TRAFFIC_LOG_INTERVAL_SECONDS", "1");
int checks = 0;
void Check(bool ok, string message) { if (!ok) throw new Exception(message); checks++; Console.WriteLine("PASS " + message); }
JsonElement[] Records(string dir) => Directory.GetFiles(dir, "*.jsonl").SelectMany(File.ReadAllLines).Select(line => JsonDocument.Parse(line).RootElement.Clone()).ToArray();
try
{
    using (var log = new TrafficLog("Verify", 1, temp))
    {
        using var input = new MemoryStream(new byte[50]);
        using (Stream s = log.Wrap(input, "clients"))
        {
            Check(s.Read(new byte[4], 0, 4) == 4, "array sync read");
            Check(s.Read(new Span<byte>(new byte[5])) == 5, "span sync read");
            Check(await s.ReadAsync(new byte[6], 0, 6) == 6, "array async read");
            Check(await s.ReadAsync(new byte[7].AsMemory()) == 7, "memory async read");
            Check(s.ReadByte() == 0, "ReadByte fallback counted once");
        }
        Check(input.CanRead, "leaveOpen retains underlying stream");
        using (Stream s = log.Wrap(new MemoryStream(), "clients", false))
        {
            s.Write(new byte[4], 0, 4); s.Write(new byte[5].AsSpan());
            await s.WriteAsync(new byte[6], 0, 6); await s.WriteAsync(new byte[7].AsMemory()); s.WriteByte(1);
        }
        using (Stream s = log.Wrap(new BrokenWrite(), "clients"))
        {
            try { await s.WriteAsync(new byte[100].AsMemory()); throw new Exception("expected failure"); }
            catch (IOException) { }
        }
        await Task.WhenAll(Enumerable.Range(0, 20).Select(async _ =>
        {
            await using Stream s = log.Wrap(new MemoryStream(), "upstream", false);
            for (int i = 0; i < 100; i++) await s.WriteAsync(new byte[10].AsMemory());
        }));
        await Task.Delay(1200);
    }
    var rows = Records(temp); var end = rows.Last();
    Check(rows.First().GetProperty("kind").GetString() == "start", "startup record");
    Check(rows.Any(x => x.GetProperty("kind").GetString() == "interval"), "periodic record");
    Check(end.GetProperty("kind").GetString() == "stop", "final record");
    Check(end.GetProperty("receivedBytes").GetInt64() == 23, "all read overloads exact");
    Check(end.GetProperty("sentBytes").GetInt64() == 20023, "concurrent writes and overloads exact; failed write excluded");
    Check(rows.Sum(x => x.GetProperty("periodReceivedBytes").GetInt64()) == 23 && rows.Sum(x => x.GetProperty("periodSentBytes").GetInt64()) == 20023, "period deltas sum to totals");
    Check(end.GetProperty("categories").GetArrayLength() == 2, "separate client and upstream counters");
    string blocked = Path.Combine(temp, "blocked"); File.WriteAllText(blocked, "not a directory");
    using (var log = new TrafficLog("Recovery", 2, blocked))
    {
        using Stream s = log.Wrap(new MemoryStream(), "clients"); s.WriteByte(1);
        File.Delete(blocked); Directory.CreateDirectory(blocked);
        await Task.Delay(1200);
    }
    Check(Records(blocked).Last().GetProperty("sentBytes").GetInt64() == 1, "file logging recovers after failure without losing total");
    string idle = Path.Combine(temp, "idle");
    var console = Console.Out;
    using var captured = new StringWriter();
    try
    {
        Console.SetOut(captured);
        using (var log = new TrafficLog("Idle", 3, idle))
        {
            await Task.Delay(2200);
            Check(Records(idle).Length == 1, "idle checks do not write file records");
            using Stream s = log.Wrap(new MemoryStream(), "clients");
            s.WriteByte(1);
            await Task.Delay(1200);
            var active = Records(idle);
            Check(active.Length == 2 && active.Last().GetProperty("periodSentBytes").GetInt64() == 1, "traffic resumes periodic reporting");
            Check(active.Last().GetProperty("periodSeconds").GetDouble() < 2, "rate period excludes skipped idle checks");
            await Task.Delay(2200);
            Check(Records(idle).Length == 2, "idle after traffic remains silent");
        }
    }
    finally { Console.SetOut(console); }
    Check(!captured.ToString().Contains("[流量]"), "traffic records stay in files without console output");
    Check(Records(idle).Last().GetProperty("kind").GetString() == "stop", "idle shutdown still records final summary");
    Console.WriteLine($"PASS {checks} shared traffic checks");
}
finally { Directory.Delete(temp, true); }

sealed class BrokenWrite : MemoryStream
{
    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) => ValueTask.FromException(new IOException("intentional failure"));
}
