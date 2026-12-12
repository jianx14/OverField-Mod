using System.Collections.Concurrent;

namespace Chat.Server;

/// <summary>一个频道（房间）及其成员。</summary>
internal sealed class ChannelRoom(string name)
{
    private readonly ConcurrentDictionary<long, ClientSession> _members = new();
    // Membership and home consent share a gate: a stale broadcast snapshot must not
    // deliver after OFF/LEAVE, or carry consent into a later JOIN of this room.
    private readonly object _homeGate = new();
    private readonly HashSet<long> _homeSubscribers = new();

    public string Name { get; } = name;

    public int Count => _members.Count;

    public bool Add(ClientSession session)
    {
        lock (_homeGate)
        {
            if (!_members.TryAdd(session.Id, session)) return false;
            _homeSubscribers.Remove(session.Id);
            return true;
        }
    }

    public bool Remove(ClientSession session)
    {
        lock (_homeGate)
        {
            _homeSubscribers.Remove(session.Id);
            return _members.TryRemove(session.Id, out _);
        }
    }

    public bool TrySetHomeSubscription(ClientSession session, bool enabled)
    {
        lock (_homeGate)
        {
            if (!_members.ContainsKey(session.Id)) return false;
            if (enabled) _homeSubscribers.Add(session.Id);
            else _homeSubscribers.Remove(session.Id);
            return true;
        }
    }

    // Only explicit consent for this membership authorizes sending or receiving.
    // Keep filtering and enqueue atomic with OFF/LEAVE, including concurrent cleanup.
    public bool TryBroadcastHome(string line, ClientSession sender, out int delivered)
    {
        lock (_homeGate)
        {
            delivered = 0;
            if (!_members.ContainsKey(sender.Id) || !_homeSubscribers.Contains(sender.Id)) return false;
            foreach (ClientSession member in _members.Values)
            {
                if (member.Id != sender.Id && _homeSubscribers.Contains(member.Id) && member.Send(line)) delivered++;
            }
            return true;
        }
    }

    public bool Contains(long sessionId) => _members.ContainsKey(sessionId);

    /// <summary>已握手的成员昵称（按字典序）。</summary>
    public string[] Nicks()
        => [.. _members.Values
            .Where(member => member.Nick is not null)
            .Select(member => member.Nick!)
            .OrderBy(nick => nick, StringComparer.OrdinalIgnoreCase)];

    /// <summary>把一行原文投递到频道内除 <paramref name="exceptSessionId"/> 之外的所有成员，返回成功入队的人数。</summary>
    public int Broadcast(string line, long? exceptSessionId)
    {
        int delivered = 0;

        foreach (ClientSession member in _members.Values)
        {
            if (exceptSessionId == member.Id)
            {
                continue;
            }

            if (member.Send(line))
            {
                delivered++;
            }
        }

        return delivered;
    }
}
