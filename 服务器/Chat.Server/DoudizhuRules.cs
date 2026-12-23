using Chat.Protocol;

namespace Chat.Server;

internal enum DoudizhuKind { Invalid, Single, Pair, Triple, TripleSingle, TriplePair, Straight, PairSequence, Airplane, AirplaneSingle, AirplanePair, FourTwo, Bomb, Rocket }

internal readonly record struct DoudizhuPattern(DoudizhuKind Kind, int Main, int Length)
{
    public bool IsBomb => Kind is DoudizhuKind.Bomb or DoudizhuKind.Rocket;
}

internal static class DoudizhuRules
{
    public static int Rank(int card) => card < 52 ? card / 4 + 3 : card == 52 ? 16 : card == 53 ? 17 : -1;

    public static bool TryPattern(IReadOnlyList<int> cards, out DoudizhuPattern pattern)
    {
        pattern = default;
        if (cards.Count == 0 || cards.Any(c => c is < 0 or > 53) || cards.Distinct().Count() != cards.Count) return false;
        int[] ranks = cards.Select(Rank).OrderBy(x => x).ToArray();
        var groups = ranks.GroupBy(x => x).Select(g => (Rank: g.Key, Count: g.Count())).OrderBy(x => x.Rank).ToArray();
        int n = cards.Count;
        if (n == 2 && ranks.SequenceEqual(new[] { 16, 17 })) { pattern = new(DoudizhuKind.Rocket, 17, 1); return true; }
        if (groups.Length == 1)
        {
            if (n == 1) pattern = new(DoudizhuKind.Single, ranks[0], 1);
            else if (n == 2) pattern = new(DoudizhuKind.Pair, ranks[0], 1);
            else if (n == 3) pattern = new(DoudizhuKind.Triple, ranks[0], 1);
            else if (n == 4) pattern = new(DoudizhuKind.Bomb, ranks[0], 1);
            else return false;
            return true;
        }
        if (n == 4 && groups.Length == 2 && groups.Any(g => g.Count == 3) && groups.Any(g => g.Count == 1))
        { pattern = new(DoudizhuKind.TripleSingle, groups.Single(g => g.Count == 3).Rank, 1); return true; }
        if (n == 5 && groups.Length == 2 && groups.Any(g => g.Count == 3) && groups.Any(g => g.Count == 2))
        { pattern = new(DoudizhuKind.TriplePair, groups.Single(g => g.Count == 3).Rank, 1); return true; }
        if (n >= 5 && groups.All(g => g.Count == 1) && groups.Length == n && groups[^1].Rank < 15 && Consecutive(groups.Select(g => g.Rank)))
        { pattern = new(DoudizhuKind.Straight, groups[0].Rank, n); return true; }
        if (n >= 6 && n % 2 == 0 && groups.All(g => g.Count == 2) && groups[^1].Rank < 15 && Consecutive(groups.Select(g => g.Rank)))
        { pattern = new(DoudizhuKind.PairSequence, groups[0].Rank, groups.Length); return true; }
        if (groups.Length >= 2 && groups.All(g => g.Count == 3) && groups[^1].Rank < 15 && Consecutive(groups.Select(g => g.Rank)))
        { pattern = new(DoudizhuKind.Airplane, groups[0].Rank, groups.Length); return true; }
        // Wings cannot reuse a body rank. Single wings may include a pair;
        // pair wings must consist of distinct complete pairs.
        foreach (int width in new[] { 4, 5 })
        {
            if (n % width != 0 || n / width < 2) continue;
            int triples = n / width;
            foreach (int start in groups.Where(g => g.Count == 3 && g.Rank + triples - 1 < 15).Select(g => g.Rank))
            {
                if (!Enumerable.Range(start, triples).All(rank => groups.Any(g => g.Rank == rank && g.Count == 3))) continue;
                var wings = groups.Where(g => g.Rank < start || g.Rank >= start + triples).ToArray();
                if (width == 4 && wings.Sum(g => g.Count) == triples && wings.All(g => g.Count <= 2))
                { pattern = new(DoudizhuKind.AirplaneSingle, start, triples); return true; }
                if (width == 5 && wings.Length == triples && wings.All(g => g.Count == 2))
                { pattern = new(DoudizhuKind.AirplanePair, start, triples); return true; }
            }
        }
        if (groups.Count(g => g.Count == 4) == 1)
        {
            if (n == 6 && groups.Where(g => g.Count is 1 or 2).Sum(g => g.Count) == 2)
            { pattern = new(DoudizhuKind.FourTwo, groups.Single(g => g.Count == 4).Rank, 1); return true; }
            if (n == 8 && groups.Count(g => g.Count == 2) == 2)
            { pattern = new(DoudizhuKind.FourTwo, groups.Single(g => g.Count == 4).Rank, 2); return true; }
        }
        return false;
    }

    private static bool Consecutive(IEnumerable<int> source)
    {
        int[] values = source.ToArray();
        return values.Length > 0 && values[^1] - values[0] + 1 == values.Length && values.Zip(values.Skip(1), (a, b) => b == a + 1).All(x => x);
    }

    public static bool Beats(DoudizhuPattern candidate, DoudizhuPattern previous)
    {
        if (candidate.Kind == DoudizhuKind.Rocket) return previous.Kind != DoudizhuKind.Rocket;
        if (previous.Kind == DoudizhuKind.Rocket) return false;
        if (candidate.Kind == DoudizhuKind.Bomb && previous.Kind != DoudizhuKind.Bomb) return true;
        if (candidate.Kind != previous.Kind || candidate.Length != previous.Length) return false;
        return candidate.Main > previous.Main;
    }

    public static JsonValue Cards(IEnumerable<int> cards) => JsonValue.Array(cards.Select(c => JsonValue.Of(c)).ToArray());
}
