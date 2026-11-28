using System.Globalization;

namespace BilibiliScreenModule;

internal static class LiveRoomInput
{
    public static long Parse(string input)
    {
        input = (input ?? "").Trim();
        if (Uri.TryCreate(input, UriKind.Absolute, out var uri))
        {
            if (uri.Scheme != "https" || !string.Equals(uri.Host, "live.bilibili.com", StringComparison.OrdinalIgnoreCase)
                || !uri.IsDefaultPort || uri.UserInfo.Length != 0) throw new ArgumentException("请输入直播间号或 https://live.bilibili.com/房间号");
            input = uri.AbsolutePath.Trim('/');
        }
        if (input.Length == 0 || input.Any(c => c < '0' || c > '9') ||
            !long.TryParse(input, NumberStyles.None, CultureInfo.InvariantCulture, out long room) || room is < 1 or > 999999999999)
            throw new ArgumentException("直播间号须为1–999999999999的正整数");
        return room;
    }
}
