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
    public sealed class EmojiMessage
    {
        public string Channel { get; } public string From { get; } public string Hash { get; } public string Name { get; }
        internal EmojiMessage(JsonValue p) { Channel=p.GetString("channel")??""; From=p.GetString("from")??""; Hash=p.GetString("hash")??""; Name=p.GetString("name")??""; }
    }
    public sealed partial class ChatClient
    {
        /// <summary>Receive-thread callback; marshal UI work to the main thread. Includes own sends.</summary>
        public event Action<EmojiMessage>? EmojiReceived;
        /// <summary>Send an emoji identifier. Resource distribution is handled by the hot-update service.</summary>
        public async Task SendEmojiAsync(string channel,string hash,string name,CancellationToken token=default(CancellationToken))
        {
            token.ThrowIfCancellationRequested();
            if (hash == null || hash.Length != 64) throw new ChatException("bad_hash", "Expected lowercase SHA256 hex");
            foreach (char c in hash)
                if (!(c >= '0' && c <= '9' || c >= 'a' && c <= 'f')) throw new ChatException("bad_hash", "Expected lowercase SHA256 hex");
            if (string.IsNullOrWhiteSpace(name) || name.Length > 64) throw new ChatException("bad_emoji", "Name must contain 1..64 nonblank UTF-16 characters without controls");
            foreach (char c in name)
                if (char.IsControl(c)) throw new ChatException("bad_emoji", "Name must not contain controls");
            await RequestAsync("EMOJI",new List<(string,JsonValue)>{("channel",channel),("action","send"),("hash",hash),("name",name)},token).ConfigureAwait(false);
        }
        private void HandleEmojiLine(JsonValue p) => Raise(EmojiReceived,new EmojiMessage(p));
    }
}
