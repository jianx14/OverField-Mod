using System.Net;
using System.Net.Sockets;
using System.Text;
using DeepSeekClientMod;
using Logic.Network.AI;
using Newtonsoft.Json;

// No game process, production configuration or external service is used.
// Keep generated files inside the build output so execution also works with workspace-scoped permissions.
var temp = Path.Combine(AppContext.BaseDirectory, "verification-runs", Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(Path.Combine(temp, "Mods"));
UnityEngine.Application.dataPath = Path.Combine(temp, "Data");
var listener = new TcpListener(IPAddress.Loopback, 0);
listener.Start();
int port = ((IPEndPoint)listener.LocalEndpoint).Port;
string endpoint = $"http://127.0.0.1:{port}/";
string historyPath = Path.Combine(temp, "Mods", "chat_history.json");
File.WriteAllText(Path.Combine(temp, "Mods", "deepseek_config.json"), JsonConvert.SerializeObject(new
{
    ApiKey = "verification-placeholder-not-a-real-key", BaseUrl = endpoint, Model = "verification-model"
}));

byte[] reply = Encoding.UTF8.GetBytes("{\"choices\":[{\"message\":{\"role\":\"assistant\",\"content\":\"reply\"}}]}");
int passed = 0;
void Check(bool ok, string name)
{
    if (!ok) throw new InvalidOperationException(name);
    Console.WriteLine("PASS " + name);
    passed++;
}
async Task<LoopbackRequest> Receive()
{
    var client = await listener.AcceptTcpClientAsync().WaitAsync(TimeSpan.FromSeconds(5));
    return await LoopbackRequest.Read(client).WaitAsync(TimeSpan.FromSeconds(5));
}
Task Reply(LoopbackRequest context) => context.Reply(reply);
async Task CheckCanceled(Task task, string name)
{
    try { await task.WaitAsync(TimeSpan.FromSeconds(5)); }
    catch (OperationCanceledException) { Check(true, name); return; }
    throw new InvalidOperationException(name);
}

var host = DeepSeekClient.Instance;
try
{
    host.SetSystemMessage("persona");
    using (var cancellation = new CancellationTokenSource())
    {
        var waiting = host.ChatAsync("must-not-send", cancellation.Token);
        cancellation.Cancel();
        await CheckCanceled(waiting, "pre-attach request cancellation completes without a provider");
    }

    DeepSeekModule.Start();
    Check(host.IsInitialized && host.GetHistory().Single().Content == "persona",
        "deferred initial system message and configuration");
    var request = host.ChatAsync("hello");
    var context = await Receive();
    string body = context.Body;
    var payload = Newtonsoft.Json.Linq.JObject.Parse(body);
    Check(body.Contains("persona") && body.Contains("hello") && !body.Contains("must-not-send") &&
        (int?)payload["max_tokens"] == 70 && payload["maxTokens"] == null,
        "request uses max_tokens, restored configuration and no canceled-request replay");
    await Reply(context);
    Check(await request.WaitAsync(TimeSpan.FromSeconds(5)) == "reply", "HTTP response and history API");

    DeepSeekModule.Stop();
    Check(!host.IsInitialized && host.GetHistory().Count == 3, "detach preserves stable history snapshot");
    DeepSeekModule.Start();
    Check(host.GetHistory().Count == 3 && host.GetHistory()[2].Content == "reply", "reload restores unsaved history");

    var pending = host.ChatAsync("slow");
    var slow = await Receive();
    DeepSeekModule.Stop();
    await CheckCanceled(pending, "unload cancels an in-flight HTTP response");
    slow.Dispose();

    host.SetSystemMessage("new-persona");
    host.SaveHistory();
    DeepSeekModule.Start();
    Check(host.GetHistory()[0].Content == "new-persona" && File.ReadAllText(historyPath).Contains("new-persona"),
        "offline local operations apply on reattach");
    host.ClearHistory();
    Check(host.GetHistory().Count == 0, "clear history retained");

    int callbackCount = 0, callbackThread = -1;
    host.ChatAsyncWithCallback("callback", _ =>
    {
        callbackThread = Environment.CurrentManagedThreadId;
        callbackCount++;
    }, error => throw new InvalidOperationException(error));
    await Reply(await Receive());
    for (int attempt = 0; attempt < 200 && host.GetHistory().Count < 2; attempt++) await Task.Delay(5);
    Check(callbackCount == 0, "callback waits for main-thread pump");
    int tickThread = -1;
    for (int attempt = 0; attempt < 200 && callbackCount == 0; attempt++)
    {
        tickThread = Environment.CurrentManagedThreadId;
        DeepSeekModule.Tick();
        await Task.Delay(5);
    }
    DeepSeekModule.Tick();
    Check(callbackCount == 1 && callbackThread == tickThread, "callback delivered exactly once on the Tick caller thread");

    var compression = host.ManualCompressAsync(0);
    await Reply(await Receive());
    await compression.WaitAsync(TimeSpan.FromSeconds(5));
    Check(host.GetHistory().Count == 1 && host.GetHistory()[0].Content.Contains("历史摘要"),
        "manual compression retains summary feature");
    if (passed != 12) throw new InvalidOperationException("Expected twelve checks");
    Console.WriteLine($"PASS {passed}/12 Business AI checks; temporary artifacts: {temp}");
}
finally
{
    DeepSeekModule.Stop();
    host.Dispose();
    listener.Stop();
}

// HTTP/1.1 fixture implemented with plain TCP: no HTTP.sys registration or admin privileges.
sealed class LoopbackRequest : IDisposable
{
    private readonly TcpClient _client;
    public string Body { get; private set; }
    private LoopbackRequest(TcpClient client) { _client = client; }
    public static async Task<LoopbackRequest> Read(TcpClient client)
    {
        try
        {
            var stream = client.GetStream();
            var headers = new List<byte>();
            var one = new byte[1];
            while (headers.Count < 16384)
            {
                if (await stream.ReadAsync(one, 0, 1) == 0) throw new IOException("Truncated request headers");
                headers.Add(one[0]);
                int n = headers.Count;
                if (n >= 4 && headers[n - 4] == 13 && headers[n - 3] == 10 && headers[n - 2] == 13 && headers[n - 1] == 10) break;
            }
            string headerText = Encoding.ASCII.GetString(headers.ToArray());
            string lengthHeader = headerText.Split("\r\n").Single(h => h.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase));
            int length = int.Parse(lengthHeader.Substring(lengthHeader.IndexOf(':') + 1).Trim());
            if (length < 0 || length > 1024 * 1024) throw new IOException("Unbounded request body");
            byte[] body = new byte[length];
            int offset = 0;
            while (offset < length)
            {
                int count = await stream.ReadAsync(body, offset, length - offset);
                if (count == 0) throw new IOException("Truncated request body");
                offset += count;
            }
            return new LoopbackRequest(client) { Body = Encoding.UTF8.GetString(body) };
        }
        catch { client.Dispose(); throw; }
    }
    public async Task Reply(byte[] body)
    {
        try
        {
            var stream = _client.GetStream();
            byte[] header = Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n");
            await stream.WriteAsync(header, 0, header.Length);
            await stream.WriteAsync(body, 0, body.Length);
        }
        finally { Dispose(); }
    }
    public void Dispose() => _client.Dispose();
}
