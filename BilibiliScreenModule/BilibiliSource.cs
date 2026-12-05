using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BilibiliScreenModule
{
    /// <summary>Client-only DASH streaming/remux resolver with progressive MP4 fallback and loopback Range proxy.
    /// DASH reads, including repeated Range reads, share a 2 GiB ingress budget per resolve.
    /// Playback starts after init and a complete moof/mdat; compatibility conversion uses a distinct faststart URL.
    /// Peak output storage is about 4 GiB during conversion; oversized output is terminated and removed.
    /// Keep alive while VideoPlayer uses the returned URL. Resolve again when a progressive CDN URL expires.
    /// No signed upstream URL is exposed to callers or included in exception messages.</summary>
    public sealed partial class BilibiliSource : IDisposable
    {
        private static readonly Regex BvidPattern = new Regex(@"^BV[0-9A-Za-z]{10}$", RegexOptions.CultureInvariant);
        private static readonly Regex RangePattern = new Regex(@"^bytes=([0-9]*)-([0-9]*)$", RegexOptions.CultureInvariant);
        private const string UserAgent = "Mozilla/5.0 BilibiliScreenModule/1.0";
        // Bilibili playurl responses can include many quality tracks and backup URLs.
        // Keep the response bounded while allowing legitimate large metadata payloads.
        internal const int MaxMetadataBytes = 8 * 1024 * 1024;
        private readonly HttpClient client;
        private readonly TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource lifetime = new CancellationTokenSource();
        private readonly SemaphoreSlim resolving = new SemaphoreSlim(1, 1);
        private readonly SemaphoreSlim streams = new SemaphoreSlim(4, 4);
        private readonly string route = "/" + Convert.ToHexString(RandomNumberGenerator.GetBytes(32)) + "/video.mp4";
        private readonly string localUrl;
        private Uri? upstream;
        private Uri[] upstreamCandidates = Array.Empty<Uri>();

        private sealed class MediaFailure : InvalidOperationException
        {
            internal readonly bool RedirectRejected;
            internal MediaFailure(string reason, bool redirectRejected = false) : base(reason) { RedirectRejected = redirectRejected; }
        }
        // Never use exception.Message here: HTTP/process exceptions can contain signed URLs.
        public static string FailureSummary(Exception error) => error switch
        {
            MediaFailure known => known.Message,
            UnauthorizedAccessException => "缓存目录访问被拒绝",
            HttpRequestException http => http.StatusCode.HasValue ? "CDN HTTP " + (int)http.StatusCode.Value : "CDN连接失败",
            IOException => "媒体读写失败（请检查磁盘空间与网络）",
            OperationCanceledException => "下载取消或超时",
            System.ComponentModel.Win32Exception => "本机ffmpeg无法启动",
            _ => "媒体处理失败（" + error.GetType().Name + "）"
        };
        private int disposed;
        private readonly object workersGate = new object();
        private readonly System.Collections.Generic.HashSet<Task> workers = new System.Collections.Generic.HashSet<Task>();
        private readonly Task acceptTask = Task.CompletedTask;

        public BilibiliSource() : this(new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            UseProxy = false,
            AutomaticDecompression = DecompressionMethods.None,
            MaxConnectionsPerServer = 4
        }) { }

        // Injection keeps verification independent of the public Bilibili service.
        internal BilibiliSource(HttpMessageHandler handler, bool startListener = true, Func<string, string, string, CancellationToken, Task>? remux = null)
        {
            remuxOverride = remux;
            client = new HttpClient(handler, true) { Timeout = Timeout.InfiniteTimeSpan };
            if (!startListener) { localUrl = "http://127.0.0.1:1" + route; return; } // Metadata-only offline verification.
            try
            {
                // The OS assigns the port while binding; no port-discovery race or HTTP.sys dependency.
                listener.Start(8);
                int port = ((IPEndPoint)listener.LocalEndpoint).Port;
                localUrl = "http://127.0.0.1:" + port.ToString(CultureInfo.InvariantCulture) + route;
                acceptTask = AcceptAsync();
            }
            catch (Exception ex) { listener.Stop(); client.Dispose(); lifetime.Dispose(); throw new InvalidOperationException("Unable to start the client loopback video proxy (" + ex.GetType().Name + ", error " + (ex is SocketException socketError ? socketError.NativeErrorCode : ex.HResult).ToString(CultureInfo.InvariantCulture) + ")."); }
        }

        private string session = "";
        private string? localMedia;
        private readonly List<string> mediaDirectories = new List<string>();
        private string playbackMode = "None", status = "空闲";
        private readonly Func<string, string, string, CancellationToken, Task>? remuxOverride;
        public string PlaybackMode { get => Volatile.Read(ref playbackMode); private set => Volatile.Write(ref playbackMode, value); }
        public string Status { get => Volatile.Read(ref status); private set => Volatile.Write(ref status, value); }
        public bool IsFfmpegAvailable => BilibiliMediaTools.IsFfmpegAvailable;
        /// <summary>SESSDATA only. Kept in memory; sent solely to the fixed Bilibili API host.</summary>
        public void SetSession(string session)
        {
            ThrowIfDisposed();
            session ??= "";
            if (session.Length > 4096 || session.IndexOfAny(new[] { '\r', '\n', ';' }) >= 0 || System.Linq.Enumerable.Any(session, c => c < 33 || c > 126))
                throw new ArgumentException("Invalid session value.");
            Volatile.Write(ref this.session, session);
        }
        public int ActualQuality { get; private set; }
        public string Title { get; private set; } = "";
        private double durationSeconds;
        /// <summary>Selected page duration from API metadata; zero means unknown, including during a new resolve.</summary>
        public double DurationSeconds => Volatile.Read(ref durationSeconds);
        internal static double ReadDuration(JToken? page, JToken? singleVideoFallback = null)
        {
            foreach (var value in new[] { page?["duration"], singleVideoFallback?["duration"] })
            {
                if (value?.Type != JTokenType.Integer && value?.Type != JTokenType.Float) continue;
                double seconds = value.Value<double>();
                if (double.IsFinite(seconds) && seconds > 0) return seconds;
            }
            return 0;
        }
        public static string QualityLabel(int quality) => quality switch
        { 16 => "360p", 32 => "480p", 64 => "720p", 80 => "1080p", _ => "源画质" };
        private static IEnumerable<int> QualityFallback(int requested)
        {
            foreach (int quality in new[] { 80, 64, 32, 16 })
                if (quality <= requested) yield return quality;
        }

        public async Task<string> ResolveAsync(string bvid, int page, CancellationToken token, int quality = 32)
        {
            ThrowIfDisposed();
            if (quality != 16 && quality != 32 && quality != 64 && quality != 80) throw new ArgumentOutOfRangeException(nameof(quality));
            if (bvid == null || !BvidPattern.IsMatch(bvid)) throw new ArgumentException("A valid BV video identifier is required.", nameof(bvid));
            if (page < 1) throw new ArgumentOutOfRangeException(nameof(page), "Page numbers start at 1.");
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime.Token);
            linked.CancelAfter(TimeSpan.FromMinutes(20));
            await resolving.WaitAsync(linked.Token).ConfigureAwait(false);
            try
            {
                Volatile.Write(ref durationSeconds, 0);
                Volatile.Write(ref playlist, Array.Empty<PlaylistEntry>());
                await StopProgressiveAsync().ConfigureAwait(false);
                var view = await GetApiAsync("https://api.bilibili.com/x/web-interface/view?bvid=" + bvid, linked.Token).ConfigureAwait(false);
                var pages = view["pages"] as JArray;
                if (pages == null || page > pages.Count) throw new InvalidOperationException("The requested video page does not exist.");
                long cid = pages[page - 1]?["cid"]?.Value<long>() ?? 0;
                if (cid <= 0) throw new InvalidOperationException("Bilibili did not provide a valid content ID.");
                Volatile.Write(ref durationSeconds, ReadDuration(pages[page - 1], pages.Count == 1 ? view : null));
                Volatile.Write(ref playlist, ReadPlaylist(view, bvid));
                Status = "正在解析 DASH";
                string fallbackReason = IsFfmpegAvailable || remuxOverride != null ? "没有兼容的 AVC/AAC 音画轨" : "本机未安装 ffmpeg";
                string dashStage = "API";
                try
                {
                    var dashPlay = await GetApiAsync("https://api.bilibili.com/x/player/playurl?bvid=" + bvid + "&cid=" + cid.ToString(CultureInfo.InvariantCulture) + "&qn=" + quality.ToString(CultureInfo.InvariantCulture) + "&fnval=16&fnver=0&fourk=0&prefer_codec_type=7", linked.Token).ConfigureAwait(false);
                    dashStage = "格式";
                    var tracks = DashMedia.Select(dashPlay["dash"] as JObject, quality);
                    if (tracks != null && (IsFfmpegAvailable || remuxOverride != null))
                    {
                        dashStage = "下载";
                        if (remuxOverride == null)
                        {
                            string streamingUrl = await StartProgressiveAsync(tracks, token, linked.Token).ConfigureAwait(false);
                            ActualQuality = tracks.Quality;
                            Title = view["title"]?.Value<string>() ?? bvid;
                            return streamingUrl;
                        }
                        string file = await CacheDashAsync(tracks, linked.Token).ConfigureAwait(false);
                        linked.Token.ThrowIfCancellationRequested();
                        Volatile.Write(ref localMedia, file);
                        Volatile.Write(ref upstream, null);
                        RetireCache(Path.GetDirectoryName(file));
                        ActualQuality = tracks.Quality;
                        Title = view["title"]?.Value<string>() ?? bvid;
                        PlaybackMode = "DashLocal";
                        Status = "就绪：DASH 已完整预缓存并完成本机合流";
                        return localUrl;
                    }
                }
                catch (OperationCanceledException) { Status = "预缓存已取消或超时"; throw; }
                catch (Exception ex) when (ex is InvalidOperationException || ex is HttpRequestException || ex is IOException || ex is UnauthorizedAccessException || ex is System.ComponentModel.Win32Exception || ex is JsonException || ex is FormatException || ex is OverflowException || ex is InvalidCastException)
                {
                    fallbackReason = (dashStage == "API" ? (ex.Message.Contains("API rejected") ? "B站 API 拒绝，可能需要登录或权限" : "DASH API 请求失败")
                        : dashStage == "格式" ? "DASH 音画格式不支持" : Status.Contains("合流") ? "本机 ffmpeg 合流失败" : "本机音画下载失败") + "：" + FailureSummary(ex);
                }
                Status = "正在回退直连 MP4：" + fallbackReason;
                JObject? play = null;
                JArray? parts = null;
                InvalidOperationException? lastUnsupported = null;
                foreach (int candidateQuality in QualityFallback(quality))
                {
                    try
                    {
                        var candidate = await GetApiAsync("https://api.bilibili.com/x/player/playurl?bvid=" + bvid + "&cid=" + cid.ToString(CultureInfo.InvariantCulture) + "&qn=" + candidateQuality.ToString(CultureInfo.InvariantCulture) + "&fnval=1&fnver=0&fourk=0", linked.Token).ConfigureAwait(false);
                        if (candidate["dash"] is JObject || !string.Equals(candidate["format"]?.Value<string>(), "mp4", StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("DASH/FLV streams are unsupported");
                        if ((candidate["video_codecid"]?.Value<int>() ?? 7) != 7) throw new InvalidOperationException("The returned video codec is unsupported");
                        var candidateParts = candidate["durl"] as JArray;
                        if (candidateParts == null || candidateParts.Count == 0) throw new InvalidOperationException("No progressive MP4 stream is available");
                        if (candidateParts.Count != 1) throw new InvalidOperationException("Multi-segment videos are unsupported");
                        play = candidate; parts = candidateParts; break;
                    }
                    catch (InvalidOperationException ex) { lastUnsupported = ex; }
                }
                if (play == null || parts == null) throw new InvalidOperationException("Bilibili did not provide a supported H.264 progressive MP4; " + (lastUnsupported?.Message ?? "lower quality or login may be required."), lastUnsupported);
                var candidates = new System.Collections.Generic.List<string?> { parts[0]?["url"]?.Value<string>() };
                if (parts[0]?["backup_url"] is JArray backups)
                    foreach (var backup in backups) if (backup.Type == JTokenType.String) candidates.Add(backup.Value<string>());
                var trusted = new List<Uri>();
                foreach (string? candidate in candidates)
                    if (Uri.TryCreate(candidate, UriKind.Absolute, out var parsed) && IsAllowedCdn(parsed) && !trusted.Contains(parsed) && trusted.Count < 4) trusted.Add(parsed);
                if (trusted.Count == 0) throw new InvalidOperationException("Bilibili returned only untrusted or non-HTTPS media addresses (primary and backups rejected).");
                Volatile.Write(ref upstreamCandidates, trusted.ToArray());
                var uri = trusted[0];
                linked.Token.ThrowIfCancellationRequested();
                ActualQuality = play["quality"]?.Value<int>() ?? 0;
                Title = view["title"]?.Value<string>() ?? bvid;
                Volatile.Write(ref upstream, uri);
                Volatile.Write(ref localMedia, null);
                RetireCache(null);
                PlaybackMode = "ProgressiveProxy";
                Status = "就绪：直连 MP4 代理（" + fallbackReason + "）";
                return localUrl;
            }
            catch (OperationCanceledException) { throw; }
            catch (InvalidOperationException) { throw; }
            catch (Exception ex) when (ex is HttpRequestException || ex is IOException || ex is JsonException || ex is FormatException || ex is OverflowException || ex is InvalidCastException)
            { throw new InvalidOperationException("Unable to resolve Bilibili video metadata or media information (" + ex.GetType().Name + (ex.InnerException == null ? "" : "/" + ex.InnerException.GetType().Name) + ")."); }
            finally { resolving.Release(); }
        }

        private async Task<JObject> GetApiAsync(string address, CancellationToken token)
        {
            using var request = CreateRequest(HttpMethod.Get, new Uri(address));
            string credential = Volatile.Read(ref session);
            if (credential.Length != 0) request.Headers.Add("Cookie", "SESSDATA=" + credential);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(20));
            token = deadline.Token;
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) throw new InvalidOperationException("Bilibili API request failed (HTTP " + (int)response.StatusCode + ").");
            // Bound metadata independently of Content-Length, including chunked responses.
            using var input = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            using var output = new MemoryStream();
            var buffer = new byte[8192];
            int count;
            while ((count = await input.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false)) != 0)
            {
                if (output.Length + count > MaxMetadataBytes) throw new InvalidOperationException("Bilibili API response exceeded the metadata limit.");
                output.Write(buffer, 0, count);
            }
            var root = JObject.Parse(System.Text.Encoding.UTF8.GetString(output.ToArray()));
            int code = root["code"]?.Value<int>() ?? -1;
            if (code != 0) throw new InvalidOperationException("Bilibili API rejected the video request (code " + code.ToString(CultureInfo.InvariantCulture) + "). The video may be unavailable or require authentication.");
            return root["data"] as JObject ?? throw new InvalidOperationException("Bilibili API returned no video data.");
        }

        internal static bool IsAllowedCdn(Uri uri)
        {
            if (uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort || uri.UserInfo.Length != 0 || uri.Fragment.Length != 0) return false;
            string host = uri.IdnHost;
            return host.Equals("bilibili.com", StringComparison.OrdinalIgnoreCase) || host.EndsWith(".bilibili.com", StringComparison.OrdinalIgnoreCase)
                || host.Equals("bilivideo.com", StringComparison.OrdinalIgnoreCase) || host.EndsWith(".bilivideo.com", StringComparison.OrdinalIgnoreCase);
        }

        private static HttpRequestMessage CreateRequest(HttpMethod method, Uri uri)
        {
            var request = new HttpRequestMessage(method, uri);
            request.Headers.Referrer = new Uri("https://www.bilibili.com/");
            request.Headers.UserAgent.ParseAdd(UserAgent);
            request.Headers.AcceptEncoding.ParseAdd("identity");
            return request;
        }

        private async Task AcceptAsync()
        {
            try
            {
                while (!lifetime.IsCancellationRequested)
                {
                    var connection = await listener.AcceptTcpClientAsync(lifetime.Token).ConfigureAwait(false);
                    if (!streams.Wait(0)) { connection.Dispose(); continue; }
                    var work = HandleConnectionAsync(connection);
                    lock (workersGate) workers.Add(work);
                    _ = work.ContinueWith(completed => { lock (workersGate) workers.Remove(completed); }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                }
            }
            catch (Exception ex) when (ex is SocketException || ex is ObjectDisposedException || ex is OperationCanceledException) { }
        }

        private async Task HandleConnectionAsync(TcpClient connection)
        {
            using (connection)
            using (lifetime.Token.Register(connection.Dispose))
            {
                ProxyResponse? response = null;
                try
                {
                    response = new ProxyResponse(connection.GetStream());
                    using var headerTimeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                    headerTimeout.CancelAfter(TimeSpan.FromSeconds(10));
                    var request = await ReadRequestAsync(connection, headerTimeout.Token).ConfigureAwait(false);
                    await ServeAsync(request, response).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is IOException || ex is SocketException || ex is ObjectDisposedException || ex is OperationCanceledException || ex is FormatException)
                {
                    if (response != null) response.StatusCode = 400;
                }
                finally
                {
                    try { if (response != null) await response.CloseAsync().ConfigureAwait(false); }
                    catch (Exception ex) when (ex is IOException || ex is SocketException || ex is ObjectDisposedException || ex is OperationCanceledException) { }
                    streams.Release();
                }
            }
        }

        private async Task ServeAsync(ProxyRequest request, ProxyResponse response)
        {
            try
            {
                response.Headers["Cache-Control"] = "no-store";
                if (request.RemoteEndPoint == null || !IPAddress.IsLoopback(request.RemoteEndPoint.Address)
                    || request.Headers["Host"] != new Uri(localUrl).Authority)
                { response.StatusCode = 404; return; }
                if (request.HttpMethod != "GET" && request.HttpMethod != "HEAD")
                { response.StatusCode = 405; response.Headers["Allow"] = "GET, HEAD"; return; }
                string? range = request.Headers["Range"];
                if (range != null && !ValidRange(range)) { response.StatusCode = 400; return; }
                if (await ServeProgressiveAsync(request, response, range).ConfigureAwait(false)) return;
                if (request.RawUrl != route) { response.StatusCode = 404; return; }
                string? cached = Volatile.Read(ref localMedia);
                if (cached != null) { await ServeLocalAsync(cached, request, response, range).ConfigureAwait(false); return; }
                var uri = Volatile.Read(ref upstream);
                if (uri == null) { response.StatusCode = 503; return; }
                using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                cancellation.CancelAfter(TimeSpan.FromHours(4));
                using var remote = await SendMediaAsync(uri, request.HttpMethod == "HEAD" ? HttpMethod.Head : HttpMethod.Get, range, request.Headers["If-Range"], cancellation.Token).ConfigureAwait(false);
                if (remote.StatusCode != HttpStatusCode.OK && remote.StatusCode != HttpStatusCode.PartialContent && remote.StatusCode != HttpStatusCode.RequestedRangeNotSatisfiable)
                {
                    // Expired signatures are recoverable by calling ResolveAsync again.
                    response.StatusCode = 502; return;
                }
                response.StatusCode = (int)remote.StatusCode;
                response.ContentType = "video/mp4";
                response.Headers["Accept-Ranges"] = "bytes";
                if (remote.Content.Headers.ContentRange != null) response.Headers["Content-Range"] = remote.Content.Headers.ContentRange.ToString();
                if (remote.Headers.ETag != null) response.Headers["ETag"] = remote.Headers.ETag.ToString();
                if (remote.Content.Headers.LastModified.HasValue) response.Headers["Last-Modified"] = remote.Content.Headers.LastModified.Value.ToString("R", CultureInfo.InvariantCulture);
                if (remote.Content.Headers.ContentLength.HasValue) response.ContentLength64 = remote.Content.Headers.ContentLength.Value;
                // Unknown lengths use HTTP/1.1 close-delimited streaming.
                if (remote.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable) { response.ContentLength64 = 0; return; }
                if (request.HttpMethod == "HEAD") return;
                using var input = await remote.Content.ReadAsStreamAsync(cancellation.Token).ConfigureAwait(false);
                var buffer = new byte[64 * 1024];
                while (true)
                {
                    using var idle = CancellationTokenSource.CreateLinkedTokenSource(cancellation.Token);
                    idle.CancelAfter(TimeSpan.FromSeconds(30));
                    int read = await input.ReadAsync(buffer.AsMemory(), idle.Token).ConfigureAwait(false);
                    if (read == 0) break;
                    await response.WriteAsync(buffer.AsMemory(0, read), idle.Token).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is HttpRequestException || ex is IOException || ex is SocketException || ex is ObjectDisposedException || ex is OperationCanceledException || ex is InvalidOperationException || ex is FormatException)
            {
                response.StatusCode = 502;
                response.AbortIfStarted();
            }
        }

        private void RetireCache(string? keep)
        {
            // Open loopback readers share delete access and can finish their current response.
            for (int i = mediaDirectories.Count - 1; i >= 0; i--)
            {
                string directory = mediaDirectories[i];
                if (string.Equals(directory, keep, StringComparison.Ordinal)) continue;
                DashMedia.DeleteDirectory(directory);
                if (!Directory.Exists(directory)) mediaDirectories.RemoveAt(i);
            }
        }

        private async Task<string> CacheDashAsync(DashMedia tracks, CancellationToken token, long budget = DashMedia.MaxBytes)
        {
            string dataDirectory = BilibiliPaths.DataDirectory ?? throw new InvalidOperationException("本机媒体目录不可用；将尝试直连 MP4");
            string directory = Path.Combine(dataDirectory, "cache", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            bool success = false;
            try
            {
                Status = "正在完整预缓存视频，下载完成后播放";
                string video = Path.Combine(directory, "video.m4s"), audio = Path.Combine(directory, "audio.m4s"), output = Path.Combine(directory, "movie.mp4");
                long used = await DownloadAsync(tracks.Video, video, budget, "视频", token).ConfigureAwait(false);
                Status = "正在完整预缓存音轨，下载完成后播放";
                await DownloadAsync(tracks.Audio, audio, budget - used, "音轨", token).ConfigureAwait(false);
                Status = "正在本机无转码合流";
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromMinutes(5));
                await (remuxOverride ?? BilibiliMediaTools.RemuxAsync)(video, audio, output, timeout.Token).ConfigureAwait(false);
                long size = new FileInfo(output).Length;
                if (size <= 0 || size > DashMedia.MaxBytes) throw new InvalidOperationException("Remux output exceeded the media limit or is empty.");
                File.Delete(video); File.Delete(audio);
                mediaDirectories.Add(directory);
                success = true;
                return output;
            }
            finally { if (!success) DashMedia.DeleteDirectory(directory); }
        }

        private async Task<long> DownloadAsync(Uri uri, string path, long budget, string stage, CancellationToken token, Action<int>? received = null)
        {
            // Initial and redirect destinations are checked; never use default request credentials.
            if (!IsAllowedCdn(uri)) throw new InvalidOperationException("Untrusted DASH media address.");
            if (budget <= 0) throw new InvalidOperationException("DASH ingress budget exhausted.");
            using var response = await SendMediaAsync(uri, HttpMethod.Get, null, null, token).ConfigureAwait(false);
            if (response.StatusCode != HttpStatusCode.OK) throw new MediaFailure(stage + "：CDN HTTP " + (int)response.StatusCode);
            long? advertised = response.Content.Headers.ContentLength;
            if (advertised.HasValue && (advertised.Value <= 0 || advertised.Value > budget)) throw new MediaFailure(stage + "：媒体大小无效或超过剩余2GiB下载额度");
            using var input = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true);
            byte[] buffer = new byte[65536];
            long total = 0;
            var progress = System.Diagnostics.Stopwatch.StartNew();
            void ReportProgress() => Status = "正在完整预缓存" + stage + "：" + (total / 1048576.0).ToString("F1", CultureInfo.InvariantCulture)
                + (advertised.HasValue ? " / " + (advertised.Value / 1048576.0).ToString("F1", CultureInfo.InvariantCulture) : "") + " MiB，下载完成后播放";
            ReportProgress();
            while (true)
            {
                using var idle = CancellationTokenSource.CreateLinkedTokenSource(token);
                idle.CancelAfter(TimeSpan.FromSeconds(30));
                if (total >= budget)
                {
                    if (advertised == total) break;
                    throw new MediaFailure(stage + "：媒体大小无效或超过剩余2GiB下载额度");
                }
                int count = await input.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, budget - total)), idle.Token).ConfigureAwait(false);
                if (count == 0) break;
                if (count > budget - total) throw new MediaFailure(stage + "：媒体大小无效或超过剩余2GiB下载额度");
                received?.Invoke(count);
                await output.WriteAsync(buffer.AsMemory(0, count), idle.Token).ConfigureAwait(false);
                total += count;
                if (progress.ElapsedMilliseconds >= 500) { ReportProgress(); progress.Restart(); }
            }
            ReportProgress();
            if (total == 0 || (advertised.HasValue && total != advertised.Value)) throw new MediaFailure(stage + "：下载为空或长度不完整（已读" + total + "字节）");
            return total;
        }

        private async Task ServeLocalAsync(string path, ProxyRequest request, ProxyResponse response, string? range)
        {
            using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 65536, true);
            long length = input.Length, first = 0, last = length - 1;
            string etag = "\"" + Path.GetFileName(Path.GetDirectoryName(path)) + "\"";
            if (range != null && (request.Headers["If-Range"] == null || request.Headers["If-Range"] == etag))
            {
                var match = RangePattern.Match(range);
                if (match.Groups[1].Length == 0) first = Math.Max(0, length - long.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture));
                else
                {
                    first = long.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
                    if (match.Groups[2].Length != 0) last = Math.Min(last, long.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture));
                }
                if (first >= length) { response.StatusCode = 416; response.Headers["Content-Range"] = "bytes */" + length; response.ContentLength64 = 0; return; }
                response.StatusCode = 206;
                response.Headers["Content-Range"] = "bytes " + first + "-" + last + "/" + length;
            }
            response.ContentType = "video/mp4";
            response.Headers["Accept-Ranges"] = "bytes";
            response.Headers["ETag"] = etag;
            response.ContentLength64 = last - first + 1;
            if (request.HttpMethod == "HEAD") return;
            input.Position = first;
            long remaining = last - first + 1;
            byte[] buffer = new byte[65536];
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            timeout.CancelAfter(TimeSpan.FromHours(4));
            while (remaining > 0)
            {
                int count = await input.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, remaining)), timeout.Token).ConfigureAwait(false);
                if (count == 0) throw new IOException("Incomplete cached media.");
                using var idle = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
                idle.CancelAfter(TimeSpan.FromSeconds(30));
                await response.WriteAsync(buffer.AsMemory(0, count), idle.Token).ConfigureAwait(false);
                remaining -= count;
            }
        }

        private sealed class ProxyRequest
        {
            internal string HttpMethod = "", RawUrl = "";
            internal IPEndPoint? RemoteEndPoint;
            internal readonly System.Collections.Specialized.NameValueCollection Headers = new System.Collections.Specialized.NameValueCollection(StringComparer.OrdinalIgnoreCase);
        }

        private static async Task<ProxyRequest> ReadRequestAsync(TcpClient connection, CancellationToken token)
        {
            // Only one bodyless request per connection; pipelined bytes are never interpreted.
            byte[] bytes = new byte[16 * 1024];
            int length = 0;
            var stream = connection.GetStream();
            while (true)
            {
                if (length == bytes.Length) throw new FormatException("Request headers too large.");
                int read = await stream.ReadAsync(bytes.AsMemory(length, 1), token).ConfigureAwait(false);
                if (read == 0) throw new IOException("Incomplete request headers.");
                byte value = bytes[length++];
                if (value > 126 || (value < 32 && value != 13 && value != 10 && value != 9)) throw new FormatException("Invalid header characters.");
                if (length >= 4 && bytes[length - 4] == 13 && bytes[length - 3] == 10 && bytes[length - 2] == 13 && bytes[length - 1] == 10) break;
            }
            string[] lines = System.Text.Encoding.ASCII.GetString(bytes, 0, length - 4).Split(new[] { "\r\n" }, StringSplitOptions.None);
            string[] first = lines[0].Split(' ');
            if (first.Length != 3 || (first[2] != "HTTP/1.1" && first[2] != "HTTP/1.0") || !first[1].StartsWith("/", StringComparison.Ordinal)) throw new FormatException("Invalid request line.");
            var request = new ProxyRequest { HttpMethod = first[0], RawUrl = first[1], RemoteEndPoint = connection.Client.RemoteEndPoint as IPEndPoint };
            for (int i = 1; i < lines.Length; i++)
            {
                int colon = lines[i].IndexOf(':');
                if (colon <= 0) throw new FormatException("Invalid header.");
                string name = lines[i].Substring(0, colon);
                // RFC 9110 tchar includes dots: Windows Media Foundation sends
                // GetContentFeatures.DLNA.ORG when probing an HTTP video source.
                foreach (char c in name) if (!(c >= 'A' && c <= 'Z') && !(c >= 'a' && c <= 'z') && !(c >= '0' && c <= '9') && "!#$%&'*+-.^_`|~".IndexOf(c) < 0) throw new FormatException("Invalid header name.");
                string value = lines[i].Substring(colon + 1).Trim(' ', '\t');
                if (value.IndexOf('\r') >= 0 || value.IndexOf('\n') >= 0 || request.Headers[name] != null) throw new FormatException("Duplicate or malformed header.");
                request.Headers.Add(name, value);
            }
            if (request.Headers["Host"] == null || request.Headers["Transfer-Encoding"] != null || (request.Headers["Content-Length"] != null && request.Headers["Content-Length"] != "0")) throw new FormatException("Only bodyless requests are accepted.");
            return request;
        }

        private sealed class ProxyResponse
        {
            private readonly NetworkStream output;
            private bool started, aborted;
            internal int StatusCode = 200;
            internal string? ContentType;
            internal long? ContentLength64;
            internal readonly System.Collections.Generic.Dictionary<string, string> Headers = new System.Collections.Generic.Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            internal ProxyResponse(NetworkStream output) { this.output = output; }

            private async Task StartAsync(CancellationToken token)
            {
                if (started || aborted) return;
                started = true;
                string reason = StatusCode switch { 200 => "OK", 206 => "Partial Content", 400 => "Bad Request", 404 => "Not Found", 405 => "Method Not Allowed", 416 => "Range Not Satisfiable", 502 => "Bad Gateway", 503 => "Service Unavailable", _ => "Error" };
                var text = new System.Text.StringBuilder("HTTP/1.1 " + StatusCode.ToString(CultureInfo.InvariantCulture) + " " + reason + "\r\nConnection: close\r\n");
                if (ContentLength64.HasValue) text.Append("Content-Length: ").Append(ContentLength64.Value.ToString(CultureInfo.InvariantCulture)).Append("\r\n");
                if (ContentType != null) text.Append("Content-Type: ").Append(ContentType).Append("\r\n");
                foreach (var header in Headers)
                {
                    if (header.Value.IndexOf('\r') >= 0 || header.Value.IndexOf('\n') >= 0) throw new IOException("Unsafe upstream response header.");
                    text.Append(header.Key).Append(": ").Append(header.Value).Append("\r\n");
                }
                text.Append("\r\n");
                await output.WriteAsync(System.Text.Encoding.ASCII.GetBytes(text.ToString()).AsMemory(), token).ConfigureAwait(false);
            }

            internal async Task WriteAsync(ReadOnlyMemory<byte> bytes, CancellationToken token)
            {
                await StartAsync(token).ConfigureAwait(false);
                await output.WriteAsync(bytes, token).ConfigureAwait(false);
            }

            internal void AbortIfStarted() { if (started) { aborted = true; output.Dispose(); } }

            internal async Task CloseAsync()
            {
                if (aborted) return;
                if (!started && !ContentLength64.HasValue) ContentLength64 = 0;
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await StartAsync(timeout.Token).ConfigureAwait(false);
            }
        }

        internal async Task<HttpResponseMessage> SendMediaAsync(Uri uri, HttpMethod method, string? range, string? ifRange, CancellationToken token)
        {
            try { return await SendMediaCoreAsync(uri, method, range, ifRange, token).ConfigureAwait(false); }
            catch (MediaFailure ex) when (ex.RedirectRejected && IsAllowedCdn(uri)
                && uri.IdnHost.StartsWith("upos-", StringComparison.OrdinalIgnoreCase)
                && uri.IdnHost.EndsWith(".bilivideo.com", StringComparison.OrdinalIgnoreCase)
                && uri.AbsolutePath.StartsWith("/upgcxcode/", StringComparison.Ordinal))
            {
                // Some UPOS hosts redirect to third-party nodes. Keep the original signed
                // object path/query and retry fixed bilivideo mirrors; never follow that target.
                string failure = ex.Message;
                foreach (string host in new[] { "upos-sz-mirrorcos.bilivideo.com", "upos-sz-mirrorali.bilivideo.com" })
                {
                    if (host.Equals(uri.IdnHost, StringComparison.OrdinalIgnoreCase)) continue;
                    token.ThrowIfCancellationRequested();
                    var mirror = new UriBuilder(uri) { Host = host }.Uri;
                    try
                    {
                        var response = await SendMediaCoreAsync(mirror, method, range, ifRange, token).ConfigureAwait(false);
                        if (response.StatusCode == HttpStatusCode.OK || response.StatusCode == HttpStatusCode.PartialContent || response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable) return response;
                        failure = "固定CDN HTTP " + (int)response.StatusCode;
                        response.Dispose();
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                    catch (Exception error) when (error is MediaFailure || error is HttpRequestException || error is OperationCanceledException || error is IOException)
                    { failure = FailureSummary(error); }
                }
                throw new MediaFailure("CDN重定向被拒绝，固定CDN回退失败：" + failure);
            }
        }

        private async Task<HttpResponseMessage> SendMediaCoreAsync(Uri uri, HttpMethod method, string? range, string? ifRange, CancellationToken token)
        {
            if (!IsAllowedCdn(uri)) throw new MediaFailure("媒体地址未通过安全校验");
            for (int redirects = 0; redirects <= 3; redirects++)
            {
                using var request = CreateRequest(method, uri);
                if (range != null) request.Headers.Range = RangeHeaderValue.Parse(range);
                if (range != null && ifRange != null && ifRange.Length <= 256 && RangeConditionHeaderValue.TryParse(ifRange, out var condition)) request.Headers.IfRange = condition;
                using var headerTimeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                headerTimeout.CancelAfter(TimeSpan.FromSeconds(20));
                var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, headerTimeout.Token).ConfigureAwait(false);
                int status = (int)response.StatusCode;
                if (status != 301 && status != 302 && status != 303 && status != 307 && status != 308) return response;
                var location = response.Headers.Location;
                response.Dispose();
                if (location == null || redirects == 3) throw new MediaFailure("CDN重定向缺少目标或超过3次上限");
                uri = location.IsAbsoluteUri ? location : new Uri(uri, location);
                if (!IsAllowedCdn(uri)) throw new MediaFailure("CDN重定向目标未通过HTTPS域名或端口校验", true);
            }
            throw new MediaFailure("CDN重定向缺少目标或超过3次上限");
        }

        internal static bool ValidRange(string range)
        {
            if (range.Length > 64) return false;
            var match = RangePattern.Match(range);
            if (!match.Success) return false;
            string start = match.Groups[1].Value, end = match.Groups[2].Value;
            if (start.Length == 0) return long.TryParse(end, NumberStyles.None, CultureInfo.InvariantCulture, out long suffix) && suffix > 0;
            if (!long.TryParse(start, NumberStyles.None, CultureInfo.InvariantCulture, out long first)) return false;
            return end.Length == 0 || (long.TryParse(end, NumberStyles.None, CultureInfo.InvariantCulture, out long last) && last >= first);
        }

        private void ThrowIfDisposed()
        {
            if (Volatile.Read(ref disposed) != 0) throw new ObjectDisposedException(nameof(BilibiliSource));
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;
            lifetime.Cancel();
            Volatile.Write(ref session, "");
            Status = "已卸载";
            listener.Stop();
            client.Dispose();
            _ = ReleaseResourcesAsync();
        }

        private async Task ReleaseResourcesAsync()
        {
            try
            {
                await StopProgressiveAsync().ConfigureAwait(false);
                await acceptTask.ConfigureAwait(false);
                Task[] pending;
                lock (workersGate) { pending = new Task[workers.Count]; workers.CopyTo(pending); }
                await Task.WhenAll(pending).ConfigureAwait(false);
                await resolving.WaitAsync().ConfigureAwait(false);
                // No semaphore WaitHandle is used; leave resolving valid for already-cancelled waiters.
                resolving.Release();
            }
            finally
            {
                foreach (string directory in mediaDirectories) DashMedia.DeleteDirectory(directory);
                streams.Dispose(); lifetime.Dispose();
            }
        }
    }
}
