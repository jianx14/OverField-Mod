# Bilibili playlist verification (.NET 6)

Run from repository root:

```powershell
dotnet run --project tools/BilibiliPlaylistVerification/Verify.csproj -c Release
```

The console source-links production PlaylistLibrary.cs, PlaylistMetadata.cs, MediaPlaylist.cs and LocalBilibiliAuth.cs. SourceStub.cs only supplies the private regex used by unchanged MediaPlaylist; no player, Unity, mod server or public network is instantiated. HTTP view responses use an injected HttpMessageHandler, including cancellation fixtures. Local data is isolated below the executable's verification-runs/<random> directory.

## Frozen UI API

```csharp
var library = new PlaylistLibrary(BilibiliPaths.DataDirectory);
library.Reload(); // missing file -> empty; invalid store -> exception + write lockout
using var metadata = new PlaylistMetadata();
metadata.SetSession(auth.Current); // optional SESSDATA; memory only
PlaylistEntry entry = await metadata.ResolveAsync(input, page, token);
library.Add(entry); // automatic atomic save
library.RemoveAt(index);
library.Move(index, index - 1); // or index + 1; endpoints must exist
library.Clear();
library.SavePreset("name"); // upsert, case-insensitive name identity
library.LoadPreset("name"); // replaces current queue with independent copy
library.DeletePreset("name");
var rows = library.Entries; // snapshot, not mutable backing collection
var names = library.PresetNames;
```

Persisted storage is fixed UserData/BilibiliScreen/playlists.json when called with BilibiliPaths.DataDirectory. Limits: 200 queue entries, 20 named presets (each at most 200 entries), 48-character names, 256-character titles, page 1..1000, 4 MiB serialized file. Duplicate BV/page entries intentionally remain to preserve user-defined repeat order. Every successful mutation persists both queue and presets with same-directory temporary write + flush + File.Replace/File.Move, then commits memory. Oversized values, unknown schema fields, duplicate JSON properties, invalid UTF-8, redirected paths and external file changes are refused. Errors leave original bytes intact; a corrupt store locks writes until the user repairs or moves the store and explicitly Reloads/restarts. External modification check is optimistic and does not promise multi-process transaction isolation.

Metadata accepts BV identifiers or HTTPS www.bilibili.com/bilibili.com/m.bilibili.com video URLs. URL ?p= selection wins over the supplied page; the supplied page must nevertheless be valid (zero is rejected). To explicitly override a pasted URL page, pass canonical BV plus chosen page. It queries only https://api.bilibili.com/x/web-interface/view, validates actual pages array and selected page, sanitizes and bounds display titles, and stores only BV/page/title. Short-link resolution and arbitrary HTTP URLs are deliberately unsupported. Requests have a 20-second timeout, 1 MiB body limit, cancellation propagation and no redirect following in production. Credentials are never serialized or included in remote-error display messages.
