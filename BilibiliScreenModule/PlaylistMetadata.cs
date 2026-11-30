using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BilibiliScreenModule;

/// <summary>Bounded client-only Bilibili view API lookup. Credentials stay in memory and never enter entries/presets.</summary>
public sealed class PlaylistMetadata : IDisposable
{
    private static readonly Regex BvidPattern = new(@"\ABV[0-9A-Za-z]{10}\z", RegexOptions.CultureInvariant);
    internal const int MaxResponseBytes = 1024 * 1024;
    private readonly HttpClient client;
    private readonly CancellationTokenSource lifetime = new();
    private string session = "";
    private int disposed;
    public PlaylistMetadata() : this(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false, UseProxy = false }) { }
    internal PlaylistMetadata(HttpMessageHandler handler) => client = new HttpClient(handler, true) { Timeout = Timeout.InfiniteTimeSpan };

    public void SetSession(string? value)
    {
        ThrowIfDisposed();
        if (string.IsNullOrEmpty(value)) { Volatile.Write(ref session, ""); return; }
        if (!LocalBilibiliAuth.TryParse(value, out var parsed)) throw new ArgumentException("本地授权格式无效。");
        Volatile.Write(ref session, parsed!);
    }
    /// <summary>Accepts a BV identifier or fixed-host HTTPS video URL. URL ?p= wins over page;
    /// the supplied page must still be in 1..1000. To override URL selection, pass canonical BV plus page.</summary>
    public static bool TryParseInput(string? input, int page, out string bvid, out int selectedPage)
    {
        bvid = ""; selectedPage = 0;
        if (page < 1 || page > 1000 || string.IsNullOrWhiteSpace(input) || input.Length > 2048) return false;
        input = input.Trim();
        if (BvidPattern.IsMatch(input)) { bvid = input; selectedPage = page; return true; }
        if (!Uri.TryCreate(input, UriKind.Absolute, out var uri) || uri.Scheme != "https" || !uri.IsDefaultPort || uri.UserInfo.Length != 0 ||
            !(uri.IdnHost.Equals("www.bilibili.com", StringComparison.OrdinalIgnoreCase) || uri.IdnHost.Equals("bilibili.com", StringComparison.OrdinalIgnoreCase) || uri.IdnHost.Equals("m.bilibili.com", StringComparison.OrdinalIgnoreCase))) return false;
        string[] parts = uri.AbsolutePath.TrimEnd('/').Split('/');
        if (parts.Length != 3 || parts[1] != "video" || !BvidPattern.IsMatch(parts[2])) return false;
        bool found = false;
        try
        {
            foreach (string component in uri.Query.TrimStart('?').Split('&'))
            {
                string[] pair = component.Split(new[] { '=' }, 2);
                if (Uri.UnescapeDataString(pair[0]) != "p") continue;
                if (found || pair.Length != 2 || !int.TryParse(Uri.UnescapeDataString(pair[1]), NumberStyles.None, CultureInfo.InvariantCulture, out page) || page < 1 || page > 1000) return false;
                found = true;
            }
        }
        catch (UriFormatException) { return false; }
        bvid = parts[2]; selectedPage = page; return true;
    }
    public async Task<PlaylistEntry> ResolveAsync(string input, int page = 1, CancellationToken token = default)
    {
        ThrowIfDisposed(); token.ThrowIfCancellationRequested();
        if (!TryParseInput(input, page, out var bvid, out int selectedPage)) throw new ArgumentException("请输入有效 BV 号或 B站视频链接及 1–1000 的分P。");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime.Token);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.bilibili.com/x/web-interface/view?bvid=" + bvid);
            request.Headers.Referrer = new Uri("https://www.bilibili.com/");
            request.Headers.UserAgent.ParseAdd("Mozilla/5.0 BilibiliScreenModule/1.0");
            string credential = Volatile.Read(ref session);
            if (credential.Length != 0) request.Headers.Add("Cookie", "SESSDATA=" + credential);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) throw new InvalidOperationException("B站视频信息请求失败（HTTP " + (int)response.StatusCode + "）。");
            using var stream = await response.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false);
            using var output = new MemoryStream();
            byte[] buffer = new byte[8192]; int count;
            while ((count = await stream.ReadAsync(buffer.AsMemory(), deadline.Token).ConfigureAwait(false)) != 0)
            {
                if (output.Length + count > MaxResponseBytes) throw new InvalidDataException("B站视频信息超过容量上限。");
                output.Write(buffer, 0, count);
            }
            deadline.Token.ThrowIfCancellationRequested();
            using var reader = new JsonTextReader(new StringReader(new UTF8Encoding(false, true).GetString(output.ToArray()))) { MaxDepth = 32, DateParseHandling = DateParseHandling.None };
            var root = JObject.Load(reader, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
            if (reader.Read()) throw new InvalidDataException("B站视频信息含额外数据。");
            if (root["code"]?.Type != JTokenType.Integer || root["code"]!.ToString() != "0") throw new InvalidOperationException("B站未提供该视频信息，请检查视频可用性和本地授权。");
            if (root["data"] is not JObject data) throw new InvalidDataException("B站视频信息缺失。");
            return ReadEntry(data, bvid, selectedPage);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is HttpRequestException || ex is JsonException || ex is DecoderFallbackException || ex is FormatException || ex is OverflowException)
        { throw new InvalidOperationException("无法读取 B站视频信息。请检查网络或稍后重试。"); }
    }
    internal static PlaylistEntry ReadEntry(JObject data, string bvid, int page)
    {
        if (data["bvid"] != null && (data["bvid"]!.Type != JTokenType.String || (string?)data["bvid"] != bvid)) throw new InvalidDataException("B站视频标识不匹配。");
        if (data["pages"] is not JArray pages || pages.Count < 1 || pages.Count > 1000 || page < 1 || page > pages.Count)
            throw new InvalidDataException("选择的分P不存在，请检查该视频实际分P数。");
        if (pages[page - 1] is not JObject part) throw new InvalidDataException("B站分P信息无效。");
        if (part["page"] != null && (part["page"]!.Type != JTokenType.Integer || part["page"]!.ToString() != page.ToString(CultureInfo.InvariantCulture))) throw new InvalidDataException("B站分P编号无效。");
        string title = CleanTitle(data["title"], bvid);
        string name = CleanTitle(part["part"], "");
        if (pages.Count > 1) title += " · P" + page.ToString(CultureInfo.InvariantCulture) + (name.Length == 0 ? "" : " " + name);
        else if (name.Length != 0 && name != title) title += " · " + name;
        if (title.Length > PlaylistLibrary.MaxTitleLength) title = title.Substring(0, PlaylistLibrary.MaxTitleLength - 1) + "…";
        // Avoid cutting a UTF-16 surrogate pair at the title limit.
        if (title.Length > 1 && char.IsHighSurrogate(title[title.Length - 2]) && title[title.Length - 1] == '…') title = title.Substring(0, title.Length - 2) + "…";
        return new PlaylistEntry(bvid, page, title);
    }
    private static string CleanTitle(JToken? token, string fallback)
    {
        if (token == null || token.Type == JTokenType.Null) return fallback;
        if (token.Type != JTokenType.String) throw new InvalidDataException("B站标题格式无效。");
        string value = WebUtility.HtmlDecode((string?)token ?? "");
        value = Regex.Replace(new string(value.Select(c => char.IsControl(c) ? ' ' : c).ToArray()), @"\s+", " ").Trim();
        return value.Length == 0 ? fallback : value;
    }
    private void ThrowIfDisposed() { if (Volatile.Read(ref disposed) != 0) throw new ObjectDisposedException(nameof(PlaylistMetadata)); }
    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        Volatile.Write(ref session, ""); lifetime.Cancel(); client.Dispose();
        // Keep the CTS valid for calls already entering ResolveAsync concurrently with teardown.
    }
}
