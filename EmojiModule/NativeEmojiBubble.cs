using Chat.Client;
using HarmonyLib;
using Il2Cpp;
using Il2CppInutan;
using Il2CppProtocol;
using MelonLoader;
using mod.st;
using UnityEngine;
using UnityEngine.UI;

namespace EmojiModule;

// Unity-thread only. This class calls presentation APIs; it never sends game chat/emote packets.
internal sealed class NativeEmojiBubble : IDisposable
{
    private static NativeEmojiBubble? _active;
    private readonly HarmonyLib.Harmony _harmony = new("mod.emoji.native-bubble");
    private readonly Dictionary<IntPtr, Binding> _bindings = new();
    private Request? _request;
    private bool _disposed;
    private sealed record Request(Transform Target, Sprite Sprite, string Hash);
    private sealed record Binding(UI_Title_ViewSub_Bubble Bubble, Image Image, Sprite? Original, Sprite Custom, string Hash);

    public NativeEmojiBubble()
    {
        if (_active != null) throw new InvalidOperationException("Native emoji bubbles already started");
        _active = this;
        try
        {
            Patch(nameof(UI_Title_ViewSub_Bubble.SetExpresstion), nameof(Prepare), nameof(Apply));
            Patch(nameof(UI_Title_ViewSub_Bubble.SetMessage), nameof(Prepare));
            Patch(nameof(UI_Title_ViewSub_Bubble.SetItem), nameof(Prepare));
            // Release after the close animation; changing the sprite in Close would flash the template while fading.
            Patch(nameof(UI_Title_ViewSub_Bubble.OnClose), nameof(Prepare));
            Patch(nameof(UI_Title_ViewSub_Bubble.OnTargetLost), nameof(Prepare));
            Patch(nameof(UI_Title_ViewSub_Bubble.OnDestroy), nameof(Prepare));
        }
        catch { _harmony.UnpatchSelf(); _active = null; throw; }
    }

    private void Patch(string method, string prefix, string? postfix = null) => _harmony.Patch(
        AccessTools.Method(typeof(UI_Title_ViewSub_Bubble), method)
            ?? throw new MissingMethodException(typeof(UI_Title_ViewSub_Bubble).FullName, method),
        new HarmonyMethod(typeof(NativeEmojiBubble), prefix),
        postfix == null ? null : new HarmonyMethod(typeof(NativeEmojiBubble), postfix));

    public void Show(EmojiEnvelope message, Sprite sprite)
    {
        if (_disposed || message == null || sprite == null || _request != null) return;
        try
        {
            var unit = ResolveUnit(message.From);
            if (unit == null) return;
            var target = UnitManager.Model.GetBone(unit, eBoneType.Top);
            if (target == null) return;
            // Use a real existing config only to initialize the native UI. This ID is never transmitted.
            var configs = ChatConfigureManager.ChatEmotion;
            if (configs == null) return;
            int templateId = 0;
            foreach (var config in configs)
                if (config != null && config.ID > 0 && config.EmotionType == eEmotionType.Default)
                { templateId = config.ID; break; }
            if (templateId == 0) return;
            _request = new Request(target, sprite, message.Hash);
            try { UITitleManager.Set_BubbleExpression(target, templateId, false); }
            finally { _request = null; }
        }
        catch (Exception e) { MelonLogger.Warning("[Emoji/bubble] " + e.Message); }
    }

    private static Unit? ResolveUnit(string from)
    {
        if (string.IsNullOrEmpty(from)) return null;
        var system = PlayerSystem.Instance;
        if (system == null) return null;
        var ownNick = NetChater.Instance.Nick;
        if (!string.IsNullOrEmpty(ownNick) && string.Equals(from, ownNick, StringComparison.Ordinal))
            return IPlayerSystem.GetPlayerUnit();
        var entities = system.PlayerEntities;
        if (entities == null) return null;
        long playerId = 0;
        int matches = 0;
        foreach (var entry in entities)
        {
            if (!string.Equals(entry.Value?.PlayerModel?.NickName, from, StringComparison.Ordinal)) continue;
            playerId = entry.Key;
            if (++matches > 1) return null; // The relay currently carries no authoritative game player ID.
        }
        return matches == 1 ? IPlayerSystem.GetPlayerMainCharacterEntity(playerId, true)?.Unit : null;
    }

    private static void Prepare(UI_Title_ViewSub_Bubble __instance)
    {
        if (_active is { } owner) Guard(() => owner.Release(__instance.Pointer));
    }

    private static void Apply(UI_Title_ViewSub_Bubble __instance, Transform __3)
    {
        if (_active is not { _disposed: false } owner || owner._request is not { } request) return;
        if (__3 == null || request.Target == null || __3.Pointer != request.Target.Pointer) return;
        Guard(() =>
        {
            var image = __instance.field_Public_UGUI_Variables_0?.GetImage("表情图片");
            if (image == null) return;
            owner._bindings[__instance.Pointer] = new Binding(__instance, image, image.sprite, request.Sprite, request.Hash);
            image.sprite = request.Sprite;
            // Keep native size, background, nickname layer, follower and three-second close timer.
        });
    }

    private void Release(IntPtr pointer)
    {
        if (!_bindings.Remove(pointer, out var binding)) return;
        if (binding.Image != null && binding.Image.sprite == binding.Custom)
            binding.Image.sprite = binding.Original;
    }

    private static void Guard(Action action)
    {
        try { action(); } catch (Exception e) { MelonLogger.Warning("[Emoji/bubble] " + e.Message); }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _request = null;
        foreach (var binding in _bindings.Values.ToArray())
            Guard(() =>
            {
                Release(binding.Bubble.Pointer);
                if (binding.Bubble != null) binding.Bubble.Close(); // Return through native pool callbacks.
            });
        _bindings.Clear();
        _harmony.UnpatchSelf();
        if (ReferenceEquals(_active, this)) _active = null;
    }
}
