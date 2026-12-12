using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Chat.Protocol;
#if LOGIC_NETWORK_TRANSPORT
#nullable enable
namespace Logic.Network.Transport
#else
namespace Chat.Client
#endif
{
    public sealed class ArcadePlayer
    {
        public string Id { get; internal set; } = "";
        public string Nick { get; internal set; } = "";
        public bool Alive { get; internal set; }
        public int Rank { get; internal set; }
        public int DanceIndex { get; internal set; }
        public string Reason { get; internal set; } = "";
    }
    public sealed class ArcadeSnapshot
    {
        public string Type { get; internal set; } = "";
        public bool Exists { get; internal set; }
        public string Channel { get; internal set; } = "";
        public string MatchId { get; internal set; } = "";
        public string Phase { get; internal set; } = "idle";
        public string HostId { get; internal set; } = "";
        public int Seed { get; internal set; }
        public long StartAtMs { get; internal set; }
        public long ServerNowMs { get; internal set; }
        public long PodiumUntilMs { get; internal set; }
        public long Version { get; internal set; }
        /// <summary>Current lobby beacon metadata, or null after clearing or on older servers.</summary>
        public ArcadeBeacon? Beacon { get; internal set; }
        public IReadOnlyList<ArcadePlayer> Players { get; internal set; } = new ArcadePlayer[0];
        public IReadOnlyList<ArcadePlayer> Ranking { get; internal set; } = new ArcadePlayer[0];
    }
    public sealed partial class ChatClient
    {
        /// <summary>Full channel state on the receive thread. Queue before touching Unity.</summary>
        public event Action<ArcadeSnapshot>? ArcadeChanged;
        public async Task<ArcadeSnapshot> ArcadeAsync(string channel, string action, string? matchId = null,
            CancellationToken cancellationToken = default(CancellationToken))
        {
            var fields = new List<(string, JsonValue)> { ("channel",channel), ("action",action) };
            if (matchId != null) fields.Add(("matchId",matchId));
            JsonValue reply = await RequestAsync(ArcadeProtocol.Command, fields, cancellationToken).ConfigureAwait(false);
            JsonValue state;
            if (!reply.TryGetProperty("arcade", out state)) throw new InvalidOperationException("Missing arcade snapshot");
            return ParseArcade(state, "");
        }
        /// <summary>Publish complete beacon metadata as the current lobby host.</summary>
        public async Task<ArcadeSnapshot> SetArcadeBeaconAsync(string channel, string matchId, ArcadeBeacon beacon,
            CancellationToken cancellationToken = default(CancellationToken))
        {
            if (beacon == null) throw new ArgumentNullException(nameof(beacon));
            JsonValue reply = await RequestAsync(ArcadeProtocol.Command, new List<(string, JsonValue)> {
                ("channel", channel), ("action", "beacon"), ("matchId", matchId), ("beacon", beacon.ToJson()) }, cancellationToken).ConfigureAwait(false);
            if (!reply.TryGetProperty("arcade", out JsonValue state)) throw new InvalidOperationException("Missing arcade snapshot");
            return ParseArcade(state, "");
        }
        private void HandleArcadeLine(JsonValue payload)
        {
            JsonValue state;
            if (payload.TryGetProperty("arcade", out state)) Raise(ArcadeChanged, ParseArcade(state, payload.GetString("type") ?? ""));
        }
        private static ArcadeSnapshot ParseArcade(JsonValue value, string type)
        {
            ArcadeBeacon? beacon = null;
            if (value.TryGetProperty("beacon", out JsonValue metadata)) ArcadeBeacon.TryParse(metadata, out beacon);
            return new ArcadeSnapshot { Type=type, Exists=value.GetBoolean("exists") ?? false, Beacon=beacon,
                Channel=value.GetString("channel") ?? "", MatchId=value.GetString("matchId") ?? "",
                Phase=value.GetString("phase") ?? "idle", HostId=value.GetString("hostId") ?? "",
                Seed=ToInt32(value.GetInt64("seed")), StartAtMs=value.GetInt64("startAtMs") ?? 0,
                ServerNowMs=value.GetInt64("serverNowMs") ?? 0, PodiumUntilMs=value.GetInt64("podiumUntilMs") ?? 0,
                Version=value.GetInt64("version") ?? 0, Players=ParseArcadePlayers(value,"players"), Ranking=ParseArcadePlayers(value,"ranking") };
        }
        private static IReadOnlyList<ArcadePlayer> ParseArcadePlayers(JsonValue value,string key)
        {
            var players=new List<ArcadePlayer>(); JsonValue list;
            if (value.TryGetProperty(key,out list)) foreach(JsonValue p in list.Items)
                players.Add(new ArcadePlayer { Id=p.GetString("id") ?? "", Nick=p.GetString("nick") ?? "",
                    Alive=p.GetBoolean("alive") ?? false, Rank=ToInt32(p.GetInt64("rank")),
                    DanceIndex=ToInt32(p.GetInt64("danceIndex")), Reason=p.GetString("reason") ?? "" });
            return players.AsReadOnly();
        }
    }
}
