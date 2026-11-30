using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DeepSeekClientMod;
using MelonLoader;
using mod.Network.AI;
using Newtonsoft.Json;
using Newtonsoft.Json.Serialization;
using UnityEngine;

namespace Logic.Network.AI
{
    /// <summary>One Logic generation owns HTTP and all configuration/history behavior.</summary>
    public sealed class DeepSeekRuntime : IDeepSeekProvider
    {
        private readonly HttpClient _http = new HttpClient();
        private readonly CancellationTokenSource _lifetime = new CancellationTokenSource();
        private readonly CancellationToken _token;
        private readonly object _gate = new object();
        private readonly List<Message> _history = new List<Message>();
        private readonly string _modsDirectory;
        private string _baseUrl, _model;
        private bool _disposed, _compressing;
        private int _revision;
        private string _lastError;
        public bool IsInitialized { get; private set; }
        public string LastError { get { lock (_gate) return _lastError; } }
        public DeepSeekRuntime()
        {
            _token = _lifetime.Token;
            _modsDirectory = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Mods"));
            try
            {
                Config config = null;
                string path = Path.Combine(_modsDirectory, "deepseek_config.json");
                if (File.Exists(path))
                {
                    try { config = JsonConvert.DeserializeObject<Config>(File.ReadAllText(path)); }
                    catch (Exception e) { MelonLogger.Warning("读取配置文件失败: " + e.Message); }
                }
                string apiKey = config?.ApiKey;
                if (string.IsNullOrEmpty(apiKey)) apiKey = Environment.GetEnvironmentVariable("DEEPSEEK_API_KEY");
                _baseUrl = string.IsNullOrEmpty(config?.BaseUrl) ? "https://api.deepseek.com/chat/completions" : config.BaseUrl;
                _model = string.IsNullOrEmpty(config?.Model) ? "deepseek-v4-flash" : config.Model;
                if (!string.IsNullOrEmpty(apiKey))
                {
                    _http.DefaultRequestHeaders.Add("Authorization", "Bearer " + apiKey);
                    _http.DefaultRequestHeaders.Accept.ParseAdd("application/json");
                    _http.Timeout = TimeSpan.FromSeconds(120);
                    IsInitialized = true;
                }
                else
                {
                    _lastError = "DeepSeek API Key 未配置，请设置 DEEPSEEK_API_KEY 或 Mods/deepseek_config.json。";
                    MelonLogger.Warning(_lastError);
                }
                LoadHistory(null);
            }
            catch { Dispose(); throw; }
        }
        private void CheckActive() { _token.ThrowIfCancellationRequested(); }
        private static List<Message> Copy(IEnumerable<Message> history) => history.Select(m => new Message { Role = m.Role, Content = m.Content }).ToList();
        private static JsonSerializerSettings Settings(bool indented = false) => new JsonSerializerSettings
        {
            ContractResolver = new DefaultContractResolver { NamingStrategy = new SnakeCaseNamingStrategy() },
            NullValueHandling = NullValueHandling.Ignore,
            Formatting = indented ? Formatting.Indented : Formatting.None
        };
        private async Task<string> RequestAsync(List<Message> messages, int tokens, double temperature, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            string json = JsonConvert.SerializeObject(new ChatRequest { Model = _model, Messages = messages, MaxTokens = tokens, Temperature = temperature }, Settings());
            using (var content = new StringContent(json, Encoding.UTF8, "application/json"))
            using (var response = await _http.PostAsync(_baseUrl, content, token).ConfigureAwait(false))
            {
                string body = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                if (!response.IsSuccessStatusCode) throw new InvalidOperationException("HTTP " + (int)response.StatusCode + ": " + body);
                var result = JsonConvert.DeserializeObject<ChatResponse>(body);
                string reply = result?.Choices?.FirstOrDefault()?.Message?.Content;
                if (string.IsNullOrEmpty(reply)) throw new InvalidOperationException("AI 回复内容为空或响应未包含选项");
                return reply;
            }
        }
        public async Task<string> ChatAsync(string message, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(message)) throw new ArgumentException("消息不能为空", nameof(message));
            using (var linked = CancellationTokenSource.CreateLinkedTokenSource(_token, cancellationToken))
            {
                List<Message> request;
                lock (_gate)
                {
                    CheckActive();
                    if (!IsInitialized) throw new InvalidOperationException(_lastError ?? "DeepSeek 客户端未初始化");
                    _history.Add(Message.NewUserMessage(message));
                    _revision++;
                    request = Copy(_history);
                }
                try
                {
                    string reply = await RequestAsync(request, 70, 0.7, linked.Token).ConfigureAwait(false);
                    bool compress;
                    lock (_gate)
                    {
                        linked.Token.ThrowIfCancellationRequested();
                        _history.Add(Message.NewAssistantMessage(reply));
                        _revision++;
                        _lastError = null;
                        compress = _history.Count > 40 && !_compressing;
                    }
                    if (compress) _ = ManualCompressAsync(20);
                    return reply;
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception e)
                {
                    linked.Token.ThrowIfCancellationRequested();
                    lock (_gate) { CheckActive(); _lastError = "请求异常: " + e.Message; }
                    MelonLogger.Error("DeepSeek 请求异常: " + e.Message);
                    return null;
                }
            }
        }
        public async Task ManualCompressAsync(int keepCount = 20)
        {
            if (keepCount < 0) throw new ArgumentOutOfRangeException(nameof(keepCount));
            int start, count, revision;
            List<Message> toCompress;
            lock (_gate)
            {
                CheckActive();
                if (_compressing || !IsInitialized) return;
                start = _history.Count > 0 && _history[0].Role == "system" ? 1 : 0;
                count = _history.Count - start - keepCount;
                if (count <= 0) return;
                toCompress = Copy(_history.GetRange(start, count));
                revision = _revision;
                _compressing = true;
            }
            try
            {
                string text = string.Join("\n", toCompress.Select(m => m.Role + ": " + m.Content));
                string summary = await RequestAsync(new List<Message>
                {
                    Message.NewSystemMessage("请用简洁的段落总结以下对话内容，保留角色关系、关键事件和重要情节，不超过200字："),
                    Message.NewUserMessage(text)
                }, 200, 0.3, _token).ConfigureAwait(false);
                lock (_gate)
                {
                    CheckActive();
                    // A concurrent chat/history edit must not have unsummarized messages removed.
                    if (_revision != revision) return;
                    _history.RemoveRange(start, count);
                    _history.Insert(start, Message.NewSystemMessage("【历史摘要】" + summary));
                    _revision++;
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception e) { MelonLogger.Warning("压缩历史异常: " + e.Message); }
            finally { lock (_gate) _compressing = false; }
        }
        public void ClearHistory()
        {
            lock (_gate) { CheckActive(); _history.Clear(); _revision++; }
        }
        public void SetSystemMessage(string content)
        {
            lock (_gate)
            {
                CheckActive();
                _history.RemoveAll(m => m.Role == "system");
                if (!string.IsNullOrEmpty(content)) _history.Insert(0, Message.NewSystemMessage(content));
                _revision++;
            }
        }
        // Snapshot remains readable after Dispose for host state transfer, without retaining Logic types.
        public IReadOnlyList<Message> GetHistory() { lock (_gate) return Copy(_history).AsReadOnly(); }
        public void RestoreHistory(IReadOnlyList<Message> history)
        {
            lock (_gate) { CheckActive(); _history.Clear(); _history.AddRange(Copy(history)); _revision++; }
        }
        public void SaveHistory(string filePath = null)
        {
            lock (_gate)
            {
                CheckActive();
                string path = string.IsNullOrEmpty(filePath) ? Path.Combine(_modsDirectory, "chat_history.json") : filePath;
                File.WriteAllText(path, JsonConvert.SerializeObject(_history, Settings(true)));
            }
        }
        public void LoadHistory(string filePath = null)
        {
            lock (_gate)
            {
                CheckActive();
                string path = string.IsNullOrEmpty(filePath) ? Path.Combine(_modsDirectory, "chat_history.json") : filePath;
                if (!File.Exists(path)) return;
                var history = JsonConvert.DeserializeObject<List<Message>>(File.ReadAllText(path), Settings());
                if (history == null) return;
                _history.Clear(); _history.AddRange(Copy(history)); _revision++;
            }
        }
        public void Dispose()
        {
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
                IsInitialized = false;
                _lifetime.Cancel();
            }
            _http.Dispose();
            _lifetime.Dispose();
        }
        private sealed class Config
        {
            public string ApiKey { get; set; }
            public string BaseUrl { get; set; }
            public string Model { get; set; }
        }
    }
    public static class DeepSeekModule
    {
        private static DeepSeekRuntime _runtime;
        public static void Start()
        {
            if (_runtime != null) return;
            var runtime = new DeepSeekRuntime();
            try { DeepSeekClient.Instance.Attach(runtime); _runtime = runtime; }
            catch { runtime.Dispose(); throw; }
        }
        public static void Tick() => DeepSeekClient.Instance.Tick();
        public static void Stop()
        {
            var runtime = _runtime;
            _runtime = null;
            if (runtime == null) return;
            try { DeepSeekClient.Instance.Detach(runtime); }
            finally { runtime.Dispose(); }
        }
    }
}
