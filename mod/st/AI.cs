using System.Collections.Concurrent;
using mod.Network.AI;

namespace DeepSeekClientMod
{
    /// <summary>Stable host facade. HTTP, configuration and history I/O belong to Logic.</summary>
    public sealed class DeepSeekClient : IDisposable
    {
        private static readonly Lazy<DeepSeekClient> _instance = new(() => new DeepSeekClient());
        public static DeepSeekClient Instance => _instance.Value;
        private readonly object _gate = new();
        private IDeepSeekProvider _provider;
        private TaskCompletionSource<IDeepSeekProvider> _available = NewWaiter();
        private readonly List<(string Kind, string Value)> _pending = new();
        private readonly ConcurrentQueue<Action> _callbacks = new();
        private List<Message> _history;
        private bool _disposed;
        private int _generation;
        private string _lastError;
        private DeepSeekClient() { }
        private static TaskCompletionSource<IDeepSeekProvider> NewWaiter() => new(TaskCreationOptions.RunContinuationsAsynchronously);
        private static List<Message> Copy(IReadOnlyList<Message> source) => source.Select(m => new Message { Role = m.Role, Content = m.Content }).ToList();
        public bool IsInitialized { get { lock (_gate) return _provider?.IsInitialized == true; } }
        public string LastError { get { lock (_gate) return _provider?.LastError ?? _lastError; } }

        public void Attach(IDeepSeekProvider provider)
        {
            if (provider == null) throw new ArgumentNullException(nameof(provider));
            lock (_gate)
            {
                if (_disposed) throw new ObjectDisposedException(nameof(DeepSeekClient));
                if (_provider != null) throw new InvalidOperationException("DeepSeek provider already attached");
                if (_history != null) provider.RestoreHistory(_history);
                foreach (var operation in _pending) Apply(provider, operation.Kind, operation.Value);
                _pending.Clear();
                _provider = provider;
                _lastError = null;
                _available.TrySetResult(provider);
            }
        }
        public void Detach(IDeepSeekProvider provider)
        {
            lock (_gate)
            {
                if (!ReferenceEquals(_provider, provider)) return;
                // Provider cancellation must precede capture so old requests cannot mutate history afterwards.
                provider.Dispose();
                _history = Copy(provider.GetHistory());
                _provider = null;
                _generation++;
                _available.TrySetCanceled();
                _available = NewWaiter();
                while (_callbacks.TryDequeue(out _)) { }
            }
        }
        public async Task<string> ChatAsync(string userMessage, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(userMessage)) throw new ArgumentException("消息不能为空", nameof(userMessage));
            Task<IDeepSeekProvider> ready;
            lock (_gate)
            {
                if (_disposed) throw new ObjectDisposedException(nameof(DeepSeekClient));
                ready = _available.Task;
            }
            var provider = await ready.WaitAsync(cancellationToken).ConfigureAwait(false);
            // A request belongs to this provider generation; never replay it after reload.
            lock (_gate)
                if (!ReferenceEquals(provider, _provider)) throw new OperationCanceledException("DeepSeek Logic 已卸载");
            return await provider.ChatAsync(userMessage, cancellationToken).ConfigureAwait(false);
        }
        public void ChatAsyncWithCallback(string userMessage, Action<string> onSuccess, Action<string> onError = null)
        {
            int generation;
            lock (_gate) generation = _generation;
            _ = Deliver();
            async Task Deliver()
            {
                string result = null, error = null;
                try { result = await ChatAsync(userMessage).ConfigureAwait(false); error = LastError; }
                catch (OperationCanceledException) { return; }
                catch (Exception e) { error = e.Message; }
                lock (_gate)
                {
                    if (_disposed || generation != _generation) return;
                    _callbacks.Enqueue(() =>
                    {
                        lock (_gate) if (_disposed || generation != _generation) return;
                        if (!string.IsNullOrEmpty(result)) onSuccess?.Invoke(result);
                        else onError?.Invoke(error ?? "未知错误");
                    });
                }
            }
        }
        // Called on the Unity main thread by the Logic entry, never by an HTTP continuation.
        public void Tick()
        {
            for (int i = 0; i < 256 && _callbacks.TryDequeue(out var callback); i++)
                try { callback(); } catch (Exception e) { MelonLoader.MelonLogger.Warning("DeepSeek 回调异常: " + e.Message); }
        }
        public async Task ManualCompressAsync(int keepCount = 20)
        {
            Task<IDeepSeekProvider> ready;
            lock (_gate)
            {
                if (_disposed) throw new ObjectDisposedException(nameof(DeepSeekClient));
                ready = _available.Task;
            }
            var provider = await ready.ConfigureAwait(false);
            lock (_gate)
                if (!ReferenceEquals(provider, _provider)) throw new OperationCanceledException("DeepSeek Logic 已卸载");
            await provider.ManualCompressAsync(keepCount).ConfigureAwait(false);
        }
        private static void Apply(IDeepSeekProvider provider, string kind, string value)
        {
            switch (kind)
            {
                case "system": provider.SetSystemMessage(value); break;
                case "clear": provider.ClearHistory(); break;
                case "load": provider.LoadHistory(value); break;
                case "save": provider.SaveHistory(value); break;
            }
        }
        private void Local(string kind, string value = null)
        {
            lock (_gate)
            {
                if (_disposed) throw new ObjectDisposedException(nameof(DeepSeekClient));
                if (_provider != null) Apply(_provider, kind, value);
                else _pending.Add((kind, value));
            }
        }
        public void ClearHistory() => Local("clear");
        public void SetSystemMessage(string content) => Local("system", content);
        public void SaveHistory(string filePath = null) => Local("save", filePath);
        public void LoadHistory(string filePath = null) => Local("load", filePath);
        public IReadOnlyList<Message> GetHistory()
        {
            lock (_gate) return Copy(_provider?.GetHistory() ?? _history ?? new List<Message>()).AsReadOnly();
        }
        public void Dispose()
        {
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
                _generation++;
                _available.TrySetCanceled();
                _provider?.Dispose();
                _provider = null;
                _pending.Clear();
                while (_callbacks.TryDequeue(out _)) { }
            }
        }
    }
    public class Message
    {
        public string Role { get; set; }
        public string Content { get; set; }
        public static Message NewUserMessage(string content) => new() { Role = "user", Content = content };
        public static Message NewAssistantMessage(string content) => new() { Role = "assistant", Content = content };
        public static Message NewSystemMessage(string content) => new() { Role = "system", Content = content };
    }
    public class ChatRequest
    {
        public string Model { get; set; }
        public List<Message> Messages { get; set; }
        public int? MaxTokens { get; set; }
        public double? Temperature { get; set; }
    }
    public class ChatResponse { public List<Choice> Choices { get; set; } }
    public class Choice
    {
        public int Index { get; set; }
        public Message Message { get; set; }
        public string FinishReason { get; set; }
    }
}
