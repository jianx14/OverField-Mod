using System;
using System.IO;
using System.Net;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace TcpFileServer
{
    internal sealed class MirrorSettings
    {
        public string? RootServer { get; set; }
        public int SyncIntervalSeconds { get; set; } = 60;
        public int SyncTimeoutSeconds { get; set; } = 30;
    }

    // One loop owns synchronization; commands cancel the current attempt and wake this loop.
    internal sealed class MirrorService : IDisposable
    {
        private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true, WriteIndented = true };
        private readonly object _state = new();
        private readonly SemaphoreSlim _wake = new(0, 1);
        private readonly MirrorSync _sync;
        private readonly string _configPath;
        private readonly int _port;
        private MirrorSettings _settings;
        private CancellationTokenSource? _attempt;
        private string _status = "尚未同步";
        private DateTime? _lastSuccess;

        public MirrorService(MirrorSync sync, string configPath, string root, int port)
        {
            _sync = sync; _port = port;
            _configPath = Path.GetFullPath(configPath);
            string rootPrefix = Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar;
            if (_configPath.Equals(root, StringComparison.OrdinalIgnoreCase) || _configPath.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("同步配置必须放在服务根目录之外，避免被下载或被同步覆盖");
            _settings = File.Exists(_configPath)
                ? JsonSerializer.Deserialize<MirrorSettings>(File.ReadAllText(_configPath), Json) ?? throw new InvalidDataException("同步配置为空")
                : new MirrorSettings();
            Validate(_settings);
            if (!File.Exists(_configPath)) Save(_settings);
            Console.WriteLine($"[同步] 配置: {_configPath}");
        }

        internal static (string Host, int Port) ParseEndpoint(string endpoint)
        {
            if (string.IsNullOrWhiteSpace(endpoint) || !Uri.TryCreate("tcp://" + endpoint.Trim(), UriKind.Absolute, out var uri) ||
                uri.Host.Length == 0 || uri.Port < 1 || uri.Port > 65535 || uri.UserInfo.Length != 0 ||
                uri.AbsolutePath != "/" || uri.Query.Length != 0 || uri.Fragment.Length != 0)
                throw new ArgumentException("根服务器格式应为 host:port，IPv6 使用 [地址]:端口");
            return (uri.Host.Trim('[', ']'), uri.Port);
        }
        private void Validate(MirrorSettings settings)
        {
            if (settings.SyncIntervalSeconds < 1 || settings.SyncIntervalSeconds > 86400 ||
                settings.SyncTimeoutSeconds < 1 || settings.SyncTimeoutSeconds > 3600)
                throw new ArgumentException("同步周期范围 1–86400 秒；单请求超时范围 1–3600 秒");
            if (!string.IsNullOrWhiteSpace(settings.RootServer))
            {
                var endpoint = ParseEndpoint(settings.RootServer);
                if (endpoint.Port == _port && (endpoint.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
                    endpoint.Host.Equals(Dns.GetHostName(), StringComparison.OrdinalIgnoreCase) ||
                    (IPAddress.TryParse(endpoint.Host, out var ip) && (IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any)))))
                    throw new ArgumentException("根服务器不能指向自身监听地址");
            }
        }
        private void Save(MirrorSettings settings)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_configPath)!);
            string temp = _configPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try { File.WriteAllText(temp, JsonSerializer.Serialize(settings, Json)); File.Move(temp, _configPath, true); }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
        private void Wake() { try { _wake.Release(); } catch (SemaphoreFullException) { } }
        public void Command(string line)
        {
            string[] words = line.Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0) return;
            if (words[0].Equals("status", StringComparison.OrdinalIgnoreCase)) { PrintStatus(); return; }
            if (words[0].Equals("sync", StringComparison.OrdinalIgnoreCase) && words.Length == 1)
            {
                lock (_state)
                {
                    if (string.IsNullOrWhiteSpace(_settings.RootServer)) { Console.WriteLine("[同步] 未设置根服务器，请先输入 root host:port"); return; }
                }
                Wake(); Console.WriteLine("[同步] 已安排同步（正在同步时将在当前轮结束后再检查一次）"); return;
            }
            lock (_state)
            {
                var next = new MirrorSettings { RootServer = _settings.RootServer, SyncIntervalSeconds = _settings.SyncIntervalSeconds, SyncTimeoutSeconds = _settings.SyncTimeoutSeconds };
                if (words[0].Equals("root", StringComparison.OrdinalIgnoreCase) && words.Length == 2)
                    next.RootServer = words[1].Equals("off", StringComparison.OrdinalIgnoreCase) ? null : words[1];
                else if (words[0].Equals("interval", StringComparison.OrdinalIgnoreCase) && words.Length == 2 && int.TryParse(words[1], out int seconds))
                    next.SyncIntervalSeconds = seconds;
                else { Console.WriteLine("命令: root host:port | root off | interval 秒数 | sync | status | stop"); return; }
                Validate(next); Save(next); _settings = next;
                _attempt?.Cancel();
                _status = string.IsNullOrWhiteSpace(next.RootServer) ? "根服务器模式（未设置上游）" : "配置已更新，等待同步";
            }
            Wake(); PrintStatus();
        }
        public void PrintStatus()
        {
            lock (_state) Console.WriteLine($"[同步] 上游: {_settings.RootServer ?? "无（根服务器）"}; 周期: {_settings.SyncIntervalSeconds}s; 状态: {_status}; 最近成功(UTC): {_lastSuccess:O}");
        }
        public async Task RunAsync(CancellationToken shutdown)
        {
            while (!shutdown.IsCancellationRequested)
            {
                MirrorSettings settings;
                using var attempt = CancellationTokenSource.CreateLinkedTokenSource(shutdown);
                lock (_state) { settings = _settings; _attempt = attempt; }
                try
                {
                    if (!string.IsNullOrWhiteSpace(settings.RootServer))
                    {
                        lock (_state) _status = "正在同步";
                        var endpoint = ParseEndpoint(settings.RootServer);
                        // Resolve aliases too, so a mirror cannot recursively synchronize itself.
                        if (endpoint.Port == _port)
                        {
                            var upstream = await Dns.GetHostAddressesAsync(endpoint.Host).WaitAsync(attempt.Token);
                            var local = await Dns.GetHostAddressesAsync(Dns.GetHostName()).WaitAsync(attempt.Token);
                            if (upstream.Any(ip => IPAddress.IsLoopback(ip) || local.Contains(ip))) throw new InvalidDataException("根服务器解析为本机监听地址");
                        }
                        await _sync.SyncOnceAsync(endpoint.Host, endpoint.Port, TimeSpan.FromSeconds(settings.SyncTimeoutSeconds), attempt.Token);
                        lock (_state) { _lastSuccess = DateTime.UtcNow; _status = "同步成功"; }
                    }
                }
                catch (OperationCanceledException) when (attempt.IsCancellationRequested) { }
                catch (Exception ex)
                {
                    lock (_state) _status = "同步失败: " + ex.Message;
                    Console.WriteLine("[同步] 失败，保留本地文件，下个周期重试: " + ex.Message);
                }
                finally { lock (_state) { if (ReferenceEquals(_attempt, attempt)) _attempt = null; } }
                try { await _wake.WaitAsync(TimeSpan.FromSeconds(settings.SyncIntervalSeconds), shutdown); }
                catch (OperationCanceledException) when (shutdown.IsCancellationRequested) { break; }
            }
        }
        public void Dispose() { _wake.Dispose(); }
    }
}
