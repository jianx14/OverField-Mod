using System;
using System.Collections.Generic;
using Il2Cpp;
using Il2CppInutan;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace ArcadeModule;

/// <summary>
/// Main-thread access to the game's own head icons. The loader retains the asset
/// references; the returned sprites and their atlas textures are not owned here.
/// </summary>
internal sealed class DoudizhuAvatars : IDisposable
{
    private UIResLoader? _loader;
    private readonly Dictionary<int, Sprite?> _sprites = new();
    private readonly Dictionary<int, long> _retryAfter = new();
    private readonly HashSet<int> _warned = new();
    private bool _disposed;

    // Set explicitly from the room snapshot identity. Never infer identity from a
    // nickname: two players may have the same name.
    internal string SelfId { get; set; } = "";

    internal Sprite? Get(JObject player)
    {
        if (_disposed) return null;
        int head = 0;
        try
        {
            JToken? token = player["headId"];
            if (token?.Type == JTokenType.Integer) head = (int)token;
            else if ((token == null || token.Type == JTokenType.Null) &&
                     SelfId.Length != 0 && (string?)player["id"] == SelfId)
                head = Math.Max(0, IPlayerSystem.MainPlayerModel?.Head ?? 0);
        }
        catch { return null; }
        if (head <= 0) return null;

        if (_sprites.TryGetValue(head, out Sprite? cached) && cached != null) return cached;
        // A missing or temporarily unavailable resource must not be loaded every
        // OnGUI event, but may become available once the native UI has initialized.
        long now = Environment.TickCount64;
        if (_retryAfter.TryGetValue(head, out long retry) && now < retry) return null;
        Sprite? sprite = null;
        try
        {
            string resource = UIReader.GetHeadIcon(head);
            if (!string.IsNullOrEmpty(resource))
                sprite = (_loader ??= UIResLoader.Allocate()).GetSprite(resource);
        }
        catch (Exception ex)
        {
            if (_warned.Add(head)) Debug.LogWarning($"[Arcade] Doudizhu avatar {head}: {ex.Message}");
        }
        _sprites[head] = sprite;
        if (sprite == null) _retryAfter[head] = now + 5000;
        else _retryAfter.Remove(head);
        return sprite;
    }

    /// <summary>
    /// Draw a rectangular atlas sprite, preserving its logical aspect and trim
    /// offset. False means the caller should draw its neutral fallback instead.
    /// Tight/unsupported packing is deliberately not drawn as the whole atlas.
    /// </summary>
    internal static bool Draw(Rect bounds, Sprite? sprite)
    {
        if (sprite == null || bounds.width <= 0 || bounds.height <= 0) return false;
        try
        {
            Texture2D texture = sprite.texture;
            if (texture == null || texture.width <= 0 || texture.height <= 0) return false;
            Rect logical = sprite.rect;
            // textureRect throws for tightly packed sprites. Catch and use the
            // caller's fallback rather than exposing other icons from the atlas.
            Rect source = sprite.textureRect;
            Vector2 offset = sprite.textureRectOffset;
            if (logical.width <= 0 || logical.height <= 0 || source.width <= 0 || source.height <= 0 ||
                source.x < 0 || source.y < 0 || source.xMax > texture.width || source.yMax > texture.height)
                return false;

            Rect uv = new(source.x / texture.width, source.y / texture.height,
                          source.width / texture.width, source.height / texture.height);
            switch (sprite.packingRotation)
            {
                case SpritePackingRotation.None: break;
                case SpritePackingRotation.FlipHorizontal: uv.x += uv.width; uv.width = -uv.width; break;
                case SpritePackingRotation.FlipVertical: uv.y += uv.height; uv.height = -uv.height; break;
                case SpritePackingRotation.Rotate180:
                    uv.x += uv.width; uv.width = -uv.width;
                    uv.y += uv.height; uv.height = -uv.height; break;
                default: return false;
            }
            float scale = Math.Min(bounds.width / logical.width, bounds.height / logical.height);
            float x = bounds.x + (bounds.width - logical.width * scale) * .5f;
            float y = bounds.y + (bounds.height - logical.height * scale) * .5f;
            // Atlas coordinates and trim offset are bottom-left based; IMGUI's
            // destination rectangle is top-left based.
            Rect target = new(x + offset.x * scale,
                y + (logical.height - offset.y - source.height) * scale,
                source.width * scale, source.height * scale);
            GUI.DrawTextureWithTexCoords(target, texture, uv, true);
            return true;
        }
        catch { return false; }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _sprites.Clear();
        _retryAfter.Clear();
        _warned.Clear();
        UIResLoader? loader = _loader;
        _loader = null;
        // Recycle only the loader lease, never Destroy shared sprites/textures.
        loader?.Recycle();
    }
}
