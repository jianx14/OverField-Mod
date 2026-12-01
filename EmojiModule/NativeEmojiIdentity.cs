using Il2CppInutan;
using mod.st;

namespace EmojiModule;

// Unity-thread, local game data only. Never interpret a relay nickname as a player ID.
internal readonly record struct NativeEmojiIdentity(long PlayerId, int Head, int Frame, int Title, bool Self)
{
    public static NativeEmojiIdentity Resolve(string from, ChatModel chat)
    {
        bool self = string.Equals(from, NetChater.Instance.Nick, StringComparison.Ordinal)
            || string.Equals(from, NetChater.Instance.Client?.Nick, StringComparison.Ordinal);
        var own = IPlayerSystem.MainPlayerModel;
        if (self && own != null) return FromModel(own, chat, from, true);

        var players = PlayerSystem.Instance?.PlayerEntities;
        PlayerModel? match = null;
        if (players != null)
            foreach (var entry in players)
            {
                var player = entry.Value?.PlayerModel;
                if (player == null || !string.Equals(player.NickName, from, StringComparison.Ordinal)) continue;
                if (match != null && match.PlayerId != player.PlayerId) return new(-1, 0, 0, 0, self);
                match = player;
            }
        var profiles = PlayerSystem.Instance?.OtherPlayerModels;
        OtherPlayerModel? profile = null;
        if (profiles != null)
            foreach (var entry in profiles)
            {
                var candidate = entry.Value;
                if (candidate == null || !string.Equals(candidate.NickName, from, StringComparison.Ordinal)) continue;
                if (profile != null && profile.PlayerId != candidate.PlayerId) return new(-1, 0, 0, 0, self);
                profile = candidate;
            }
        if (match != null && profile != null && match.PlayerId != profile.PlayerId) return new(-1, 0, 0, 0, self);
        if (match != null) return FromModel(match, chat, from, self);
        if (profile != null)
            return new(profile.PlayerId, profile.Head, profile.AvatarFrame, History(chat, from, profile.PlayerId)?.TitleID ?? 0, self);

        var previous = History(chat, from, 0);
        return previous == null ? new(-1, 0, 0, 0, self)
            : new(previous.PlayerID, previous.PlayerHead, previous.AvatarFrame, previous.TitleID, self);
    }

    private static NativeEmojiIdentity FromModel(PlayerModel player, ChatModel chat, string from, bool self)
    {
        var previous = History(chat, from, player.PlayerId);
        // GetOtherPlayerDataByID is a local dictionary lookup, not a profile request.
        var other = self ? null : IPlayerSystem.GetOtherPlayerDataByID(player.PlayerId);
        uint? appearanceFrame = player.Appearance?.AvatarFrame;
        int frame = appearanceFrame.HasValue
            ? (appearanceFrame.Value <= int.MaxValue ? (int)appearanceFrame.Value : 0)
            : other?.AvatarFrame ?? previous?.AvatarFrame ?? 0;
        // Scene-only models can have Head=0; retain a known portrait from cached profile/chat data.
        int head = player.Head > 0 ? player.Head : other is { Head: > 0 } ? other.Head : previous?.PlayerHead ?? 0;
        return new(player.PlayerId, head, frame, previous?.TitleID ?? 0, self);
    }

    private static ChatMessageData? History(ChatModel chat, string from, long id)
    {
        ChatMessageData? newest = null;
        if (chat.ChatMessages == null) return null;
        foreach (var channel in chat.ChatMessages)
        {
            var messages = channel.Value;
            if (messages == null) continue;
            for (int i = messages.Count - 1; i >= 0; i--)
            {
                var data = messages[i];
                if (data == null || data.PlayerID <= 0) continue;
                if (id > 0 ? data.PlayerID != id : !string.Equals(data.PlayerNickName, from, StringComparison.Ordinal)) continue;
                if (id == 0 && newest != null && newest.PlayerID != data.PlayerID) return null;
                if (newest == null || data.OldTime > newest.OldTime) newest = data;
            }
        }
        return newest;
    }
}
