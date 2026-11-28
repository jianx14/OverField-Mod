using Newtonsoft.Json.Linq;

namespace BilibiliScreenModule;

public sealed record PlaylistEntry(string Bvid, int Page, string Title);

public sealed partial class BilibiliSource
{
    private IReadOnlyList<PlaylistEntry> playlist = Array.Empty<PlaylistEntry>();
    public IReadOnlyList<PlaylistEntry> Playlist => Volatile.Read(ref playlist);

    // Season order is provided by Bilibili. Invalid optional metadata cannot block playback.
    internal static IReadOnlyList<PlaylistEntry> ReadPlaylist(JObject view, string bvid)
    {
        var entries = new List<PlaylistEntry>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        if (view["ugc_season"] is JObject season && season["sections"] is JArray sections)
        {
            foreach (var section in sections.Take(200).OfType<JObject>())
            {
                if (section["episodes"] is not JArray episodes) continue;
                foreach (var episode in episodes.Take(200).OfType<JObject>())
                {
                    string? id = episode["bvid"]?.Type == JTokenType.String ? episode["bvid"]!.Value<string>() : null;
                    if (id == null || !BvidPattern.IsMatch(id) || !seen.Add(id)) continue;
                    var title = episode["title"];
                    entries.Add(new PlaylistEntry(id, 1, title?.Type == JTokenType.String ? title.Value<string>() ?? id : id));
                    if (entries.Count == 200) break;
                }
                if (entries.Count == 200) break;
            }
        }
        // A season that excludes the selected video is not a usable queue for this screen.
        if (entries.Count > 0 && entries.Any(e => e.Bvid == bvid)) return entries.AsReadOnly();
        entries.Clear();
        if (view["pages"] is JArray pages)
        {
            foreach (var page in pages.Take(200).Select((value, index) => (value, index)))
            {
                if (page.value is not JObject part) continue;
                var title = part["part"];
                entries.Add(new PlaylistEntry(bvid, page.index + 1, title?.Type == JTokenType.String ? title.Value<string>() ?? bvid : bvid));
            }
        }
        return entries.AsReadOnly();
    }
}
