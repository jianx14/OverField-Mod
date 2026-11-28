using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace BilibiliScreenModule
{
    /// <summary>Client-only live FLV to fragmented MP4 bridge. Keep alive while VideoPlayer uses its URL.
    /// No credentials, remote playlist, signed URL, or unbounded disk cache reaches the player.
    /// Each GET starts at the live edge. Dispose, cancellation and a new resolve stop the old playback.</summary>
    public sealed class LiveSource : IDisposable
    {
        private readonly HttpClient http;
        private readonly TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource lifetime = new CancellationTokenSource();
        private readonly SemaphoreSlim resolveGate = new SemaphoreSlim(1, 1);
        private readonly SemaphoreSlim connections = new SemaphoreSlim(8, 8);
        private readonly SemaphoreSlim playerSlot = new SemaphoreSlim(1, 1);
        private readonly SemaphoreSlim sourceSlot = new SemaphoreSlim(1, 1);
        private readonly object gate = new object();
        private readonly string authority;
        private CancellationTokenSource? session;
        private CancellationTokenSource? playback;
        private Uri? upstream;
        private string capability = "";
        private int disposed;
        private int activeProcessId;
        internal int ActiveProcessId => Volatile.Read(ref activeProcessId);
        private void PlaybackStatus(string key, string value, string? failure = null)
        { lock (gate) { if (capability != key) return; status = value; if (failure != null) error = failure; } }
        private string title = "", status = "Idle";
        private string? error;
        private long room;
        public string Title => Volatile.Read(ref title);
        public string Status => Volatile.Read(ref status);
        public string? Error => Volatile.Read(ref error);
        public long RoomId => Interlocked.Read(ref room);

        public LiveSource() : this(CreateHandler()) { }
        // Fixture injection only changes transport; the production URL policy always remains enabled.
        internal LiveSource(HttpMessageHandler handler)
        {
            http = new HttpClient(handler, true) { Timeout = Timeout.InfiniteTimeSpan };
            listener.Start(8);
            authority = "127.0.0.1:" + ((IPEndPoint)listener.LocalEndpoint).Port.ToString(CultureInfo.InvariantCulture);
            _ = AcceptAsync();
        }
        private static HttpMessageHandler CreateHandler() => new SocketsHttpHandler
        {
            AllowAutoRedirect = false, UseCookies = false, UseProxy = false,
            AutomaticDecompression = DecompressionMethods.None, MaxConnectionsPerServer = 3,
            ConnectCallback = async (context, token) =>
            {
                var addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host).WaitAsync(token).ConfigureAwait(false);
                foreach (var address in addresses)
                {
                    if (!PublicAddress(address)) continue;
                    var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
                    try { await socket.ConnectAsync(address, context.DnsEndPoint.Port, token).ConfigureAwait(false); return new NetworkStream(socket, true); }
                    catch { socket.Dispose(); }
                }
                throw new IOException("Live endpoint unavailable.");
            }
        };
        internal static bool PublicAddress(IPAddress address)
        {
            if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
            if (IPAddress.IsLoopback(address)) return false;
            var b = address.GetAddressBytes();
            if (b.Length == 4) return b[0] != 0 && b[0] != 10 && b[0] != 127 && b[0] < 224
                && !(b[0] == 169 && b[1] == 254) && !(b[0] == 172 && b[1] >= 16 && b[1] <= 31)
                && !(b[0] == 192 && b[1] == 168) && !(b[0] == 100 && b[1] >= 64 && b[1] <= 127)
                && !(b[0] == 192 && b[1] == 0) && !(b[0] == 198 && (b[1] == 18 || b[1] == 19));
            // Only global unicast; excludes unspecified, link-local, ULA, multicast and mapped local addresses.
            return b.Length == 16 && (b[0] & 0xe0) == 0x20;
        }
        internal static bool AllowedCdn(Uri uri) => uri.Scheme == "https" && uri.Port == 443
            && uri.UserInfo.Length == 0 && uri.Fragment.Length == 0 && uri.HostNameType == UriHostNameType.Dns
            && new[] { "bilivideo.com", "bilivideo.cn" }.Any(domain => uri.IdnHost.Equals(domain, StringComparison.OrdinalIgnoreCase)
                || uri.IdnHost.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase));

        public async Task<string> ResolveAsync(long roomId, CancellationToken token)
        {
            if (roomId <= 0) throw new ArgumentOutOfRangeException(nameof(roomId));
            if (Volatile.Read(ref disposed) != 0) throw new ObjectDisposedException(nameof(LiveSource));
            using var pending = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime.Token);
            await resolveGate.WaitAsync(pending.Token).ConfigureAwait(false);
            try
            {
                CancellationTokenSource current;
                lock (gate)
                {
                    session?.Cancel(); session?.Dispose();
                    session = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime.Token);
                    current = session; upstream = null; capability = "";
                    error = null; title = ""; room = 0; status = "Resolving";
                }
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(current.Token);
                deadline.CancelAfter(TimeSpan.FromSeconds(30));
                var init = await ApiAsync("room/v1/Room/room_init?id=" + roomId.ToString(CultureInfo.InvariantCulture), deadline.Token).ConfigureAwait(false);
                long real = (long?)init["room_id"] ?? 0;
                if (real <= 0 || (int?)init["live_status"] != 1) throw new IOException("Room is not live.");
                Interlocked.Exchange(ref room, real);
                try { title = (string?)(await ApiAsync("room/v1/Room/get_info?room_id=" + real, deadline.Token).ConfigureAwait(false))["title"] ?? ""; }
                catch (OperationCanceledException) { throw; }
                catch { title = "Live " + real; }
                var data = await ApiAsync("xlive/web-room/v2/index/getRoomPlayInfo?room_id=" + real + "&protocol=0,1&format=0,1,2&codec=0&qn=150&platform=web&ptype=8", deadline.Token).ConfigureAwait(false);
                var selected = SelectFlv(data);
                if (selected == null) throw new IOException("No supported AVC HTTP FLV stream.");
                lock (gate)
                {
                    current.Token.ThrowIfCancellationRequested();
                    upstream = selected;
                    capability = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
                    status = "Ready";
                    return "http://" + authority + "/" + capability + "/live.mp4";
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested || lifetime.IsCancellationRequested)
            { status = "Cancelled"; throw new OperationCanceledException("直播连接已取消", token); }
            catch (IOException ex) when (ex.Message == "Room is not live.")
            { error = "该直播间当前未开播（含轮播状态），开播后可重连"; status = "Offline"; throw new IOException(error); }
            catch { error = "直播连接失败：网络不可用或没有受支持的 AVC 直播流"; status = "Error"; throw new IOException(error); }
            finally { resolveGate.Release(); }
        }
        internal static Uri? SelectFlv(JToken data)
        {
            // HLS requires securely rewriting every nested playlist, key and fragment. Deliberately use
            // the API's actual AVC HTTP-FLV alternative and never let ffmpeg parse a remote playlist.
            foreach (var stream in data.SelectTokens("playurl_info.playurl.stream[*]"))
            {
                if ((string?)stream["protocol_name"] != "http_stream") continue;
                foreach (var format in stream["format"] ?? new JArray())
                {
                    if ((string?)format["format_name"] != "flv") continue;
                    foreach (var codec in format["codec"] ?? new JArray())
                    {
                        if ((string?)codec["codec_name"] != "avc") continue;
                        foreach (var info in codec["url_info"] ?? new JArray())
                        {
                            string value = (string?)info["host"] + (string?)codec["base_url"] + (string?)info["extra"];
                            if (Uri.TryCreate(value, UriKind.Absolute, out var uri) && AllowedCdn(uri)) return uri;
                        }
                    }
                }
            }
            return null;
        }
        private async Task<JToken> ApiAsync(string path, CancellationToken token)
        {
            using var request = Request(new Uri("https://api.live.bilibili.com/" + path));
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            using var input = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            using var output = new MemoryStream();
            var buffer = new byte[8192]; int count;
            while ((count = await ReadAsync(input, buffer, token).ConfigureAwait(false)) != 0)
            { if (output.Length + count > 2 * 1024 * 1024) throw new IOException("API response too large."); output.Write(buffer, 0, count); }
            var json = JObject.Parse(Encoding.UTF8.GetString(output.ToArray()));
            if ((int?)json["code"] != 0 || json["data"] == null) throw new IOException("Live API unavailable.");
            return json["data"]!;
        }
        private static HttpRequestMessage Request(Uri uri)
        {
            var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 BilibiliScreenModule/1.0");
            request.Headers.Referrer = new Uri("https://live.bilibili.com/");
            return request;
        }
        private async Task AcceptAsync()
        {
            try
            {
                while (!lifetime.IsCancellationRequested)
                {
                    var socket = await listener.AcceptTcpClientAsync().ConfigureAwait(false);
                    if (!connections.Wait(0)) { socket.Dispose(); continue; }
                    _ = HandleAsync(socket);
                }
            }
            catch { /* Listener stopped. Never surface socket details or URLs. */ }
        }
        private async Task HandleAsync(TcpClient socket)
        {
            using (socket)
            try
            {
                using var inputTimeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                inputTimeout.CancelAfter(TimeSpan.FromSeconds(5));
                var network = socket.GetStream();
                var bytes = new byte[8192]; int length = 0;
                while (length < bytes.Length)
                {
                    int n = await network.ReadAsync(bytes.AsMemory(length, 1), inputTimeout.Token).ConfigureAwait(false);
                    if (n == 0) return;
                    length += n;
                    if (length >= 4 && Encoding.ASCII.GetString(bytes, length - 4, 4) == "\r\n\r\n") break;
                }
                if (length == bytes.Length) return;
                string[] lines = Encoding.ASCII.GetString(bytes, 0, length).Split(new[] { "\r\n" }, StringSplitOptions.None);
                string[] first = lines[0].Split(' ');
                if (first.Length != 3 || (first[0] != "GET" && first[0] != "HEAD") || first[2] != "HTTP/1.1") { await Reply(network, 405, lifetime.Token); return; }
                var hosts = lines.Where(s => s.StartsWith("Host:", StringComparison.OrdinalIgnoreCase)).ToArray();
                if (hosts.Length != 1 || !hosts[0].Substring(5).Trim().Equals(authority, StringComparison.Ordinal)
                    || !IPAddress.IsLoopback(((IPEndPoint)socket.Client.RemoteEndPoint!).Address)) { await Reply(network, 403, lifetime.Token); return; }
                string key; Uri? source; CancellationToken sessionToken;
                lock (gate) { key = capability; source = upstream; sessionToken = session?.Token ?? lifetime.Token; }
                if (key.Length == 0 || sessionToken.IsCancellationRequested || (first[1] != "/" + key + "/live.mp4" && first[1] != "/" + key + "/source.flv"))
                { await Reply(network, 404, lifetime.Token); return; }
                if (first[0] == "HEAD") { await Header(network, first[1].EndsWith(".flv", StringComparison.Ordinal) ? "video/x-flv" : "video/mp4", sessionToken); return; }
                if (first[1].EndsWith("/source.flv", StringComparison.Ordinal))
                {
                    CancellationTokenSource? active; lock (gate) active = playback;
                    if (active == null || !sourceSlot.Wait(0)) { await Reply(network, 409, sessionToken); return; }
                    try { await ProxyAsync(network, source!, active.Token).ConfigureAwait(false); }
                    finally { sourceSlot.Release(); }
                }
                else
                {
                    if (!playerSlot.Wait(0)) { await Reply(network, 409, sessionToken); return; }
                    using var active = CancellationTokenSource.CreateLinkedTokenSource(sessionToken);
                    lock (gate) playback = active;
                    try { await PlayAsync(network, key, active).ConfigureAwait(false); }
                    finally { active.Cancel(); lock (gate) { if (playback == active) playback = null; } playerSlot.Release(); }
                }
            }
            catch { /* Failed requests are closed; no signed URLs or raw network/process exceptions are logged. */ }
            finally { connections.Release(); }
        }
        private async Task ProxyAsync(Stream target, Uri uri, CancellationToken token)
        {
            for (int redirects = 0; redirects <= 4; redirects++)
            {
                if (!AllowedCdn(uri)) throw new IOException("Rejected live endpoint.");
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token); timeout.CancelAfter(TimeSpan.FromSeconds(30));
                using var request = Request(uri);
                using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
                int code = (int)response.StatusCode;
                if (code >= 300 && code < 400)
                {
                    var next = response.Headers.Location;
                    if (next == null || redirects == 4) throw new IOException("Rejected redirect.");
                    uri = next.IsAbsoluteUri ? next : new Uri(uri, next);
                    continue;
                }
                response.EnsureSuccessStatusCode();
                await Header(target, "video/x-flv", token).ConfigureAwait(false);
                using var input = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
                await PumpAsync(input, target, token).ConfigureAwait(false);
                return;
            }
        }
        private async Task PlayAsync(NetworkStream target, string key, CancellationTokenSource active)
        {
            var token = active.Token;
            using var process = new Process();
            process.StartInfo = new ProcessStartInfo { FileName = BilibiliMediaTools.FfmpegPath, UseShellExecute = false,
                CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (string argument in new[] { "-nostdin", "-hide_banner", "-loglevel", "error", "-protocol_whitelist", "http,tcp", "-f", "flv", "-i",
                "http://" + authority + "/" + key + "/source.flv", "-map", "0:v:0", "-map", "0:a:0?", "-c", "copy",
                "-movflags", "+empty_moov+frag_keyframe+default_base_moof", "-frag_duration", "1000000", "-flush_packets", "1", "-f", "mp4", "pipe:1" })
                process.StartInfo.ArgumentList.Add(argument);
            Task discard = Task.CompletedTask, monitor = Task.CompletedTask;
            using var kill = token.Register(() => Kill(process));
            try
            {
                token.ThrowIfCancellationRequested();
                process.Start();
                Volatile.Write(ref activeProcessId, process.Id);
                if (token.IsCancellationRequested) { Kill(process); token.ThrowIfCancellationRequested(); }
                discard = DiscardAsync(process.StandardError.BaseStream, token);
                monitor = MonitorAsync(target, active);
                PlaybackStatus(key, "Starting");
                var buffer = new byte[65536];
                int n = await ReadAsync(process.StandardOutput.BaseStream, buffer, token).ConfigureAwait(false);
                if (n == 0) throw new IOException("Live remux failed.");
                await Header(target, "video/mp4", token).ConfigureAwait(false);
                PlaybackStatus(key, "Playing");
                await WriteAsync(target, buffer.AsMemory(0, n), token).ConfigureAwait(false);
                await PumpAsync(process.StandardOutput.BaseStream, target, token).ConfigureAwait(false);
                if (process.HasExited && process.ExitCode != 0) throw new IOException("Live remux failed.");
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch { if (!token.IsCancellationRequested) PlaybackStatus(key, "Error", "Live playback failed or timed out."); }
            finally
            {
                active.Cancel(); Kill(process);
                try { await process.WaitForExitAsync().ConfigureAwait(false); } catch { }
                try { await Task.WhenAll(discard, monitor).ConfigureAwait(false); } catch { }
                Volatile.Write(ref activeProcessId, 0);
                lock (gate) { if (capability == key && status != "Error") status = "Stopped"; }
            }
        }
        private static void Kill(Process process) { try { if (!process.HasExited) process.Kill(true); } catch { } }
        private static async Task MonitorAsync(Stream stream, CancellationTokenSource active)
        { try { await stream.ReadAsync(new byte[1], active.Token).ConfigureAwait(false); } catch { } finally { active.Cancel(); } }
        private static async Task DiscardAsync(Stream stream, CancellationToken token)
        { try { var bytes = new byte[4096]; while (await stream.ReadAsync(bytes, token).ConfigureAwait(false) != 0) { } } catch { } }
        private static async Task<int> ReadAsync(Stream stream, byte[] buffer, CancellationToken token)
        { using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token); timeout.CancelAfter(TimeSpan.FromSeconds(30)); return await stream.ReadAsync(buffer, timeout.Token).ConfigureAwait(false); }
        private static async Task WriteAsync(Stream stream, ReadOnlyMemory<byte> buffer, CancellationToken token)
        { using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token); timeout.CancelAfter(TimeSpan.FromSeconds(30)); await stream.WriteAsync(buffer, timeout.Token).ConfigureAwait(false); }
        private static async Task PumpAsync(Stream input, Stream output, CancellationToken token)
        { var bytes = new byte[65536]; int n; while ((n = await ReadAsync(input, bytes, token).ConfigureAwait(false)) != 0) await WriteAsync(output, bytes.AsMemory(0, n), token).ConfigureAwait(false); }
        private static Task Header(Stream stream, string type, CancellationToken token) => WriteAsync(stream,
            Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: " + type + "\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n"), token);
        private static Task Reply(Stream stream, int code, CancellationToken token) => WriteAsync(stream,
            Encoding.ASCII.GetBytes("HTTP/1.1 " + code + " Rejected\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"), token);
        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;
            lifetime.Cancel(); listener.Stop();
            lock (gate) { session?.Cancel(); playback?.Cancel(); }
            http.Dispose();
        }
    }
}
