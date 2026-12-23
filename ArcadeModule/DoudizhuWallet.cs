using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ArcadeModule;

/// <summary>
/// Local arcade coins. Observe accepts the inner arcade snapshot, never an envelope.
/// One file contains the balance and the complete transaction ledger. All instances
/// in this loaded assembly share a lock and reread before writing. Multiple processes
/// (or independently loaded copies of this assembly) must not share a wallet file.
/// Corrupt/missing previously observed files fail closed; they are never reset.
/// </summary>
internal sealed class DoudizhuWallet
{
    private const long InitialGrant = 10000;
    private const int BaseScore = 100;
    internal const int ScratchPrice = 100;
    // Room start requires a positive balance for each player. Scratch purchases
    // reserve the last coin so an unlucky ticket cannot lock the player out.
    internal static bool CanBuyScratch(long balance) => balance > ScratchPrice;
    internal readonly record struct ScratchTicket(string Id, int Roll)
    {
        public int Prize => Roll switch { < 5500 => 0, < 8500 => 100, < 9700 => 250, < 9950 => 800, _ => 2000 };
    }
    internal readonly record struct ScratchState(long Balance, bool Available, string? TicketId);
    internal enum ScratchResult { Success, Unavailable, InsufficientCoins, TicketPending, TicketChanged }
    private static readonly object ProcessLock = new();
    private readonly string _path = "";
    private readonly bool _validPath;
    private bool _seenStorage;
    private WalletData? _data;
    private string _error = "";

    public DoudizhuWallet(string path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("Wallet path is empty.");
            _path = Path.GetFullPath(path);
            _validPath = true;
            lock (ProcessLock)
            {
                var data = Read(out bool create);
                if (create) Save(data);
                _data = data;
            }
        }
        catch (Exception ex) { _error = ex.Message; }
    }

    /// <summary>
    /// Settle only finished/empty_hand three-player doudizhu games for this player.
    /// Each farmer's unit is capped at half the server's frozen settlementCap;
    /// the landlord wins/loses two units. Losses are also capped at the available
    /// local balance; reaching zero immediately grants
    /// 10000 again. delta reports the actual win/loss, refill reports that grant.
    /// Invalid snapshots are ignored. Storage errors are visible in Diagnostics;
    /// no in-memory balance or deduplication record changes on a failed write.
    /// </summary>
    public void Observe(JObject? state, string selfId)
    {
        if (!_validPath) return;
        try
        {
            bool canSettle = TryOutcome(state, selfId, out var outcome);
            lock (ProcessLock)
            {
                // Snapshot polling can recover initial/transient storage failures
                // before a game finishes, so the UI can report opening beans.
                // Healthy non-finished snapshots perform no file IO.
                if (!canSettle && _data != null && _error.Length == 0) return;
                var next = Read(out bool create);
                if (canSettle && !next.Keys.Contains(Key(outcome.Channel, outcome.MatchId)))
                {
                    long stake = Stake(outcome);
                    outcome.Delta = outcome.Won ? stake : -Math.Min(next.Balance, stake);
                    next.Balance = checked(next.Balance + outcome.Delta);
                    outcome.Refill = next.Balance == 0 ? InitialGrant : 0;
                    next.Balance = checked(next.Balance + outcome.Refill);
                    outcome.Balance = next.Balance;
                    next.Settlements.Add(outcome);
                    next.Keys.Add(Key(outcome.Channel, outcome.MatchId));
                    next.Transactions.Add(outcome.Json());
                    Save(next);
                }
                else if (create) Save(next);
                _data = next;
                _error = "";
            }
        }
        catch (Exception ex)
        {
            lock (ProcessLock) _error = ex.Message;
        }
    }

    /// <summary>matchId filters the latest settlement, so a new table cannot show an old result.</summary>
    public JObject Diagnostics(string matchId = "")
    {
        lock (ProcessLock)
        {
            var last = _data?.Settlements.LastOrDefault();
            return new JObject
            {
                ["balance"] = _data?.Balance ?? 0,
                ["initialGrant"] = InitialGrant,
                ["baseScore"] = BaseScore,
                ["refillAmount"] = InitialGrant,
                ["lastSettlement"] = last != null && (string.IsNullOrEmpty(matchId) || last.MatchId == matchId)
                    ? last.Json() : JValue.CreateNull(),
                ["error"] = _error,
                ["storagePath"] = _path,
                ["multiProcessSupported"] = false
            };
        }
    }

    internal ScratchState ScratchStatus()
    {
        lock (ProcessLock) return new(_data?.Balance ?? 0, _data != null && _error.Length == 0, _data?.PendingTicket?.Id);
    }

    internal void RefreshScratch()
    {
        lock (ProcessLock)
        {
            if (!_validPath) return;
            try { LoadScratch(); }
            catch (Exception ex) { _error = ex.Message; }
        }
    }

    private WalletData LoadScratch()
    {
        var latest = Read(out bool create);
        if (create) Save(latest);
        _data = latest;
        _error = "";
        return latest;
    }

    internal ScratchResult BuyScratch()
    {
        lock (ProcessLock)
        {
            if (!_validPath) return ScratchResult.Unavailable;
            try
            {
                var next = LoadScratch();
                if (next.PendingTicket.HasValue) return ScratchResult.TicketPending;
                if (!CanBuyScratch(next.Balance)) return ScratchResult.InsufficientCoins;
                var ticket = new ScratchTicket(Guid.NewGuid().ToString("N"), RandomNumberGenerator.GetInt32(10000));
                // Replay the same validations used for storage. Never mutate the committed view before saving.
                CommitScratch(next, new JObject { ["kind"] = "scratch_buy", ["id"] = ticket.Id, ["roll"] = ticket.Roll, ["balance"] = next.Balance - ScratchPrice });
                return ScratchResult.Success;
            }
            catch (Exception ex) { _error = ex.Message; return ScratchResult.Unavailable; }
        }
    }

    internal ScratchResult ClaimScratch(string ticketId, out int prize)
    {
        prize = 0;
        lock (ProcessLock)
        {
            if (!_validPath) return ScratchResult.Unavailable;
            try
            {
                var next = LoadScratch();
                if (next.PendingTicket is not { } ticket || ticket.Id != ticketId) return ScratchResult.TicketChanged;
                CommitScratch(next, new JObject { ["kind"] = "scratch_claim", ["id"] = ticket.Id, ["balance"] = checked(next.Balance + ticket.Prize) });
                prize = ticket.Prize;
                return ScratchResult.Success;
            }
            catch (Exception ex) { _error = ex.Message; return ScratchResult.Unavailable; }
        }
    }

    private void CommitScratch(WalletData next, JObject transaction)
    {
        // LoadScratch handed this object to _data. Keep it intact if the commit fails.
        var committed = next.Copy();
        ReplayScratch(committed, transaction);
        Save(committed);
        _data = committed;
    }

    private static void ReplayScratch(WalletData data, JObject entry)
    {
        var id = Text(entry["id"]);
        if (!Guid.TryParseExact(id, "N", out _) || !Integer(entry["balance"], out long balance))
            throw new InvalidDataException("Invalid scratch ticket entry.");
        switch (Text(entry["kind"]))
        {
            case "scratch_buy":
                if (data.PendingTicket.HasValue || !data.TicketIds.Add(id) || !CanBuyScratch(data.Balance) ||
                    balance != data.Balance - ScratchPrice || !Integer(entry["roll"], out long roll) || roll < 0 || roll >= 10000)
                    throw new InvalidDataException("Scratch purchase does not reconcile.");
                data.PendingTicket = new ScratchTicket(id, (int)roll);
                break;
            case "scratch_claim":
                if (data.PendingTicket is not { } ticket || ticket.Id != id || balance != checked(data.Balance + ticket.Prize))
                    throw new InvalidDataException("Scratch prize does not reconcile.");
                data.PendingTicket = null;
                break;
            default:
                throw new InvalidDataException("Unknown wallet transaction.");
        }
        data.Version = 2;
        data.Balance = balance;
        data.Transactions.Add(entry);
    }

    private static bool TryOutcome(JObject? state, string selfId, out Settlement result)
    {
        result = new Settlement();
        if (state == null || string.IsNullOrWhiteSpace(selfId) ||
            state["exists"]?.Type != JTokenType.Boolean || state["exists"]!.Value<bool>() != true ||
            Text(state["gameType"]) != "doudizhu" || Text(state["phase"]) != "finished" ||
            state["ddz"] is not JObject ddz || Text(ddz["reason"]) != "empty_hand" ||
            state["players"] is not JArray players || players.Count != 3) return false;

        string channel = Text(state["channel"]), match = Text(state["matchId"]);
        if (string.IsNullOrWhiteSpace(channel) || string.IsNullOrWhiteSpace(match)) return false;
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var player in players)
        {
            if (player is not JObject person) return false;
            string id = Text(person["id"]);
            if (string.IsNullOrWhiteSpace(id) || !ids.Add(id)) return false;
        }
        string landlord = Text(ddz["landlordId"]), winner = Text(ddz["winnerSide"]);
        if (!ids.Contains(selfId) || !ids.Contains(landlord) || winner is not ("landlord" or "farmers") ||
            ddz["bids"] is not JArray bids || bids.Count == 0 || bids.Count > 3) return false;

        int highest = 0;
        var bidders = new HashSet<string>(StringComparer.Ordinal);
        foreach (var token in bids)
        {
            if (token is not JObject bid || !ids.Contains(Text(bid["id"])) ||
                !bidders.Add(Text(bid["id"])) || !Integer(bid["value"], out long value) || value < 0 || value > 3)
                return false;
            highest = Math.Max(highest, (int)value);
        }
        if (highest == 0 || !TryMultiplier(ddz, out int bombCount, out int multiplier) ||
            !Integer(ddz["settlementCap"], out long cap) || cap <= 0) return false;
        result.Channel = channel;
        result.MatchId = match;
        result.Bid = highest;
        result.BombCount = bombCount;
        result.Multiplier = multiplier;
        result.SettlementCap = cap;
        result.Landlord = selfId == landlord;
        result.Won = result.Landlord == (winner == "landlord");
        return true;
    }

    private WalletData Read(out bool create)
    {
        create = false;
        string json;
        try
        {
            // Open directly: File.Exists would hide access errors as "missing".
            using var stream = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.Read);
            _seenStorage = true;
            using var reader = new StreamReader(stream, new UTF8Encoding(false, true), true);
            json = reader.ReadToEnd();
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            if (_seenStorage) throw new IOException("Previously observed wallet file is missing; refusing to reset it.", ex);
            create = true;
            return new WalletData();
        }

        using var text = new StringReader(json);
        using var jsonReader = new JsonTextReader(text) { DateParseHandling = DateParseHandling.None };
        var root = JObject.Load(jsonReader, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
        if (jsonReader.Read()) throw new InvalidDataException("Unexpected trailing wallet content; original file has been preserved.");
        if (!Integer(root["version"], out long version) || version is not (1 or 2) ||
            !Integer(root["balance"], out long balance) || balance <= 0 ||
            root[version == 1 ? "settlements" : "transactions"] is not JArray ledger)
            throw new InvalidDataException("Invalid wallet format; original file has been preserved.");

        // Reconcile every ledger entry as well as its unique key. A partially edited
        // or damaged document must not quietly discard deduplication information.
        var data = new WalletData { Version = (int)version };
        foreach (var entry in ledger)
        {
            if (entry is not JObject item) throw new InvalidDataException("Invalid wallet transaction.");
            if (version == 2 && item.Property("kind") != null)
            {
                ReplayScratch(data, item);
                continue;
            }
            var settlement = Settlement.Parse(item);
            long stake = Stake(settlement);
            long expectedDelta = settlement.Won ? stake : -Math.Min(data.Balance, stake);
            long after = checked(data.Balance + expectedDelta);
            long expectedRefill = after == 0 ? InitialGrant : 0;
            after = checked(after + expectedRefill);
            if (!data.Keys.Add(Key(settlement.Channel, settlement.MatchId)) || settlement.Delta != expectedDelta ||
                settlement.Refill != expectedRefill || settlement.Balance != after)
                throw new InvalidDataException("Wallet ledger does not reconcile; original file has been preserved.");
            data.Balance = after;
            data.Settlements.Add(settlement);
            data.Transactions.Add(settlement.Json());
        }
        if (data.Balance != balance) throw new InvalidDataException("Wallet balance does not reconcile; original file has been preserved.");
        return data;
    }

    private void Save(WalletData data)
    {
        string directory = Path.GetDirectoryName(_path)!;
        Directory.CreateDirectory(directory);
        string temp = Path.Combine(directory, "." + Path.GetFileName(_path) + "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            var document = new JObject
            {
                ["version"] = data.Version,
                ["balance"] = data.Balance,
                [data.Version == 1 ? "settlements" : "transactions"] = new JArray(data.Transactions)
            };
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                using (var writer = new StreamWriter(stream, new UTF8Encoding(false), 4096, true))
                {
                    writer.Write(document.ToString(Formatting.None));
                    writer.Flush();
                }
                stream.Flush(true);
            }
            if (File.Exists(_path)) File.Replace(temp, _path, null);
            else File.Move(temp, _path);
            _seenStorage = true;
        }
        finally
        {
            // A failed commit leaves the original intact. Best-effort temp cleanup
            // must not turn a successful atomic replacement into an apparent failure.
            try { if (File.Exists(temp)) File.Delete(temp); } catch { }
        }
    }

    private static string Text(JToken? value) => value?.Type == JTokenType.String ? value.Value<string>() ?? "" : "";
    private static bool Integer(JToken? value, out long result)
    {
        result = 0;
        if (value?.Type != JTokenType.Integer) return false;
        return long.TryParse(value.ToString(Formatting.None), System.Globalization.NumberStyles.Integer,
            System.Globalization.CultureInfo.InvariantCulture, out result);
    }

    private static bool TryMultiplier(JObject source, out int bombCount, out int multiplier)
    {
        bombCount = 0;
        multiplier = 1;
        // Legacy servers/ledger entries omit both fields. Once either is present,
        // require an exact, integral pair; never guess from cards or spring flags.
        if (source.Property("bombCount") == null && source.Property("multiplier") == null) return true;
        if (!Integer(source["bombCount"], out long bombs) || bombs < 0 || bombs > 14 ||
            !Integer(source["multiplier"], out long multiple) || multiple != (1L << (int)bombs)) return false;
        bombCount = (int)bombs;
        multiplier = (int)multiple;
        return true;
    }

    private static long Stake(Settlement settlement)
    {
        long unit = Math.Min(BaseScore * (long)settlement.Bid * settlement.Multiplier, settlement.SettlementCap / 2);
        return unit * (settlement.Landlord ? 2L : 1L);
    }

    // Channel matching follows the runtime's case-insensitive channel identity;
    // the tuple avoids delimiter collisions between channel and matchId.
    private static (string, string) Key(string channel, string matchId) => (channel.ToUpperInvariant(), matchId);

    private sealed class WalletData
    {
        public int Version = 1;
        public long Balance = InitialGrant;
        public readonly List<Settlement> Settlements = new();
        public readonly HashSet<(string, string)> Keys = new();
        public readonly List<JObject> Transactions = new();
        public readonly HashSet<string> TicketIds = new(StringComparer.Ordinal);
        public ScratchTicket? PendingTicket;

        public WalletData Copy()
        {
            var copy = new WalletData { Version = Version, Balance = Balance, PendingTicket = PendingTicket };
            copy.Settlements.AddRange(Settlements);
            copy.Keys.UnionWith(Keys);
            copy.Transactions.AddRange(Transactions);
            copy.TicketIds.UnionWith(TicketIds);
            return copy;
        }
    }

    private sealed class Settlement
    {
        public string Channel = "", MatchId = "";
        public long Delta, Refill, Balance, SettlementCap;
        public int Bid, BombCount, Multiplier = 1;
        public bool Landlord, Won;

        public JObject Json() => new()
        {
            ["channel"] = Channel, ["matchId"] = MatchId, ["delta"] = Delta,
            ["refill"] = Refill, ["balance"] = Balance, ["bid"] = Bid,
            ["bombCount"] = BombCount, ["multiplier"] = Multiplier,
            ["settlementCap"] = SettlementCap,
            ["landlord"] = Landlord, ["won"] = Won
        };

        public static Settlement Parse(JObject item)
        {
            string channel = Text(item["channel"]), match = Text(item["matchId"]);
            if (string.IsNullOrWhiteSpace(channel) || string.IsNullOrWhiteSpace(match) ||
                !Integer(item["delta"], out long delta) || !Integer(item["refill"], out long refill) ||
                !Integer(item["balance"], out long balance) || !Integer(item["bid"], out long bid) || bid < 1 || bid > 3 ||
                !Integer(item["settlementCap"], out long cap) || cap <= 0 ||
                item["landlord"]?.Type != JTokenType.Boolean || item["won"]?.Type != JTokenType.Boolean ||
                !TryMultiplier(item, out int bombCount, out int multiplier))
                throw new InvalidDataException("Invalid wallet settlement; original file has been preserved.");
            return new Settlement
            {
                Channel = channel, MatchId = match, Delta = delta, Refill = refill, Balance = balance,
                SettlementCap = cap,
                Bid = (int)bid, BombCount = bombCount, Multiplier = multiplier,
                Landlord = item["landlord"]!.Value<bool>(), Won = item["won"]!.Value<bool>()
            };
        }
    }
}
