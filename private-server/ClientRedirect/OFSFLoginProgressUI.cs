using UnityEngine;

namespace OverField.PrivateServer;

/// <summary>Fixed local status only. Registration owns its separate interactive window.</summary>
internal static class OFSFLoginProgressUI
{
    private static GUIStyle? label;
    internal static void Draw(string? message)
    {
        if (string.IsNullOrEmpty(message)) return;
        label ??= new GUIStyle(GUI.skin.label) { wordWrap = true, fontSize = 16 };
        float width = Math.Min(620f, Math.Max(220f, Screen.width - 32f));
        var box = new Rect((Screen.width - width) / 2f, 16f, width, 96f);
        GUI.Box(box, "OFSF 区服登录");
        GUI.Label(new Rect(box.x + 12f, box.y + 26f, width - 24f, 64f), message, label);
    }
}
