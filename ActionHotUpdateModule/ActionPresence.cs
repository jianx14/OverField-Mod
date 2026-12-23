using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using mod.Network;

namespace ActionHotUpdateModule;

internal sealed record SharedPlayback(string ActionId, string ResourceHash, long StartedAtUtcMs, long? LeaderId);

internal sealed class ActionPresence : IDisposable
{
    private const long FreshnessMs = 4000;
    private static readonly Regex ActionIdPattern = new("^[a-z0-9_-]{1,32}$", RegexOptions.CultureInvariant);
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly Dictionary<long, SharedPlayback> _players = new();
    private IBusinessConnection? _connection;
    private CancellationTokenSource? _requestLifetime;
    private Task<Snapshot>? _request;
    private string? _scope;
    private long _actorId;
    private (string Scope, long ActorId)? _published;
    private SharedPlayback? _desired;
    private long _nextRequest;
    private long _lastSeen = -FreshnessMs;
    private long _offset;
    private long _lastEstimatedTime;
    private string? _lastError;

    internal string RelayStatus => _connection == null ? "未连接" : _lastError ?? (ServerTime.HasValue ? "已收到快照" : "等待快照");

    internal long? ServerTime
    {
        get
        {
            long now = _clock.ElapsedMilliseconds;
            if (now - _lastSeen >= FreshnessMs) return null;
            // Network jitter can move the clock estimate backward. Hold playback until it catches up.
            return _lastEstimatedTime = Math.Max(_lastEstimatedTime, now + _offset);
        }
    }

    internal bool TryGet(long actorId, out SharedPlayback playback)
    {
        playback = null!;
        return ServerTime.HasValue && _players.TryGetValue(actorId, out playback!);
    }

    internal IEnumerable<KeyValuePair<long, SharedPlayback>> Players => ServerTime.HasValue
        ? _players : Enumerable.Empty<KeyValuePair<long, SharedPlayback>>();

    internal void Update(IBusinessConnection? connection, string? scope, long actorId, SharedPlayback? playback)
    {
        if (connection?.IsConnected != true) connection = null;
        if (!ReferenceEquals(connection, _connection))
        {
            ResetRequest();
            _connection = connection;
            _published = null;
            ClearSnapshot();
        }
        if (_scope != scope || _actorId != actorId)
        {
            _scope = scope;
            _actorId = actorId;
            ClearSnapshot();
        }
        if (_desired != playback)
        {
            _desired = playback;
            _nextRequest = 0;
        }
        if (connection == null) return;

        if (_request is { IsCompleted: true } complete)
        {
            _request = null;
            _requestLifetime?.Dispose();
            _requestLifetime = null;
            try
            {
                var snapshot = complete.GetAwaiter().GetResult();
                if (snapshot.Scope == scope)
                {
                    _lastError = null;
                    _offset = snapshot.ServerUtcMs - snapshot.SampleTime;
                    _lastSeen = snapshot.SampleTime;
                    _players.Clear();
                    foreach (var entry in snapshot.Players) _players.Add(entry.Key, entry.Value);
                }
            }
            catch (Exception ex)
            {
                // Old relay versions, disconnects, and timeouts leave local playback usable.
                _lastError = ex is OperationCanceledException ? "请求超时" : $"请求失败（{ex.GetBaseException().Message}）";
                _nextRequest = _clock.ElapsedMilliseconds + 3000;
            }
        }

        if (_request != null || _clock.ElapsedMilliseconds < _nextRequest) return;
        bool clear = _published.HasValue && (_published != (scope, actorId) || playback == null);
        if (!clear && scope == null) return;
        var target = clear ? _published!.Value : (Scope: scope!, ActorId: actorId);
        if (clear) _published = null; // If the clear cannot be delivered, the server lease expires.
        else if (playback != null) _published = target;
        _requestLifetime = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        _nextRequest = _clock.ElapsedMilliseconds + (clear ? 0 : 1000);
        _request = Exchange(connection, target.Scope, target.ActorId, clear, clear ? null : playback, _requestLifetime.Token);
    }

    private async Task<Snapshot> Exchange(IBusinessConnection connection, string scope, long actorId, bool clear,
        SharedPlayback? playback, CancellationToken token)
    {
        static string FormatId(long id) => id.ToString(CultureInfo.InvariantCulture);
        object fields = clear || playback != null
            ? new { scope, actorKey = FormatId(actorId), playback = playback == null ? null : new
                {
                    actionId = playback.ActionId, resourceHash = playback.ResourceHash,
                    startedAtUtcMs = playback.StartedAtUtcMs,
                    leaderActorKey = playback.LeaderId is long sourceId ? FormatId(sourceId) : null
                } }
            : new { scope };
        long sent = _clock.ElapsedMilliseconds;
        string json = await connection.RequestJsonAsync("ACTION_STATE", JsonSerializer.Serialize(fields), token).ConfigureAwait(false);
        long midpoint = (sent + _clock.ElapsedMilliseconds) / 2;
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 6 });
        var root = doc.RootElement;
        long serverTime = root.GetProperty("serverUtcMs").GetInt64();
        if (serverTime is < 1_000_000_000_000 or > 10_000_000_000_000) throw new InvalidDataException("Invalid server time");
        var states = root.GetProperty("states");
        if (states.GetArrayLength() > 32) throw new InvalidDataException("Too many player states");
        var players = new Dictionary<long, SharedPlayback>();
        foreach (var state in states.EnumerateArray())
        {
            if (!TryActorId(state.GetProperty("actorKey").GetString(), out long playerId)) continue;
            var value = state.GetProperty("playback");
            string? id = value.GetProperty("actionId").GetString();
            string? hash = value.GetProperty("resourceHash").GetString();
            long started = value.GetProperty("startedAtUtcMs").GetInt64();
            if (id == null || !ActionIdPattern.IsMatch(id) || hash is not { Length: 64 } || !hash.All(Uri.IsHexDigit) ||
                started < serverTime - 1_200_000 || started > serverTime + 2000) continue;
            long? leaderId = null;
            if (value.TryGetProperty("leaderActorKey", out var leaderKey) && leaderKey.ValueKind != JsonValueKind.Null)
            {
                if (!TryActorId(leaderKey.GetString(), out long leader) || leader == playerId) continue;
                leaderId = leader;
            }
            players.TryAdd(playerId, new SharedPlayback(id, hash.ToUpperInvariant(), started, leaderId));
        }
        return new Snapshot(scope, serverTime, midpoint, players);
    }

    private static bool TryActorId(string? text, out long id) =>
        long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out id) && id > 0;

    private void ClearSnapshot()
    {
        _players.Clear();
        _lastSeen = -FreshnessMs;
        _lastEstimatedTime = 0;
        _nextRequest = 0;
        _lastError = null;
    }

    private void ResetRequest()
    {
        _requestLifetime?.Cancel();
        _requestLifetime?.Dispose();
        _requestLifetime = null;
        if (_request is { } abandoned)
            _ = abandoned.ContinueWith(task => { _ = task.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
        _request = null;
    }

    public void Dispose()
    {
        ResetRequest();
        _connection = null;
        _published = null;
        ClearSnapshot();
    }

    private sealed record Snapshot(string Scope, long ServerUtcMs, long SampleTime,
        Dictionary<long, SharedPlayback> Players);
}
