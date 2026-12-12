using UnityEngine;
using UnityEngine.Video;
using Object = UnityEngine.Object;

namespace BilibiliScreenModule;

// All methods run on Unity's main thread. No injected MonoBehaviour survives reload.
internal sealed class WorldScreen : IDisposable
{
    private GameObject? _root;
    private Material? _material;
    private RenderTexture? _texture;
    private AudioSource? _audio;
    private VideoPlayer? _player;
    private VideoPlayer? _nextPlayer;
    private AudioSource? _nextAudio;
    private RenderTexture? _nextTexture;
    private bool _nextQueued;
    private float _nextPrepareAt;
    private float _volume = .7f;
    private bool _presentationPending;
    private VideoPlayer.FrameReadyEventHandler? _frameHandler;
    public bool LiveSegmentQueued => _nextQueued || _presentationPending;
    private float _prepareAt;
    private VideoPlayer.ErrorEventHandler? _errorHandler;
    private VideoPlayer.EventHandler? _seekHandler;
    private VideoPlayer.EventHandler? _prepareHandler;
    private VideoPlayer.EventHandler? _endHandler;
    public bool Ended { get; private set; }
    private float _screenWidth = 4;
    private readonly PlaybackSync _sync = new();
    private bool? _playingRequested;
    private bool _streaming;
    private float _brightness = 1;
    public bool BrightnessSupported => _material != null && _material.HasProperty("_Color");
    public void SetBrightness(float brightness)
    {
        _brightness = float.IsFinite(brightness) ? Math.Clamp(brightness, .25f, 2f) : 1;
        if (BrightnessSupported) _material!.SetColor("_Color", new Color(_brightness, _brightness, _brightness, 1));
    }
    public string? Error { get; private set; }
    public bool HasFrame => Prepared && _player!.frame >= 0;
    public bool Exists => _root != null;
    public bool Prepared => _player != null && _player.isPrepared;
    public double Position => Prepared ? _player!.time : 0;
    public double Duration => Prepared ? _player!.length : 0;
    public string VideoInfo => Prepared && _player!.width > 0 && _player.height > 0
        ? $"源 {_player.width}×{_player.height} / 贴图 {_texture?.width}×{_texture?.height} · {_player.frameRate:F0}fps"
        : "等待首帧";
    public bool Preparing => _player != null && !Prepared && Time.unscaledTime - _prepareAt < 30;

    public void Place(float x, float y, float z, float yaw, float width)
    {
        if (_root == null)
        {
            Dispose();
            try
            {
                _root = GameObject.CreatePrimitive(PrimitiveType.Quad);
                _root.name = "Bilibili_ChannelScreen";
                // Small placeholder until prepareCompleted exposes the actual encoded dimensions.
                _texture = CreateTexture(16, 9);
                _material = new Material(Shader.Find("Sprites/Default") ?? Shader.Find("UI/Default") ?? Shader.Find("Unlit/Texture")
                    ?? throw new InvalidOperationException("找不到屏幕着色器")) { mainTexture = _texture };
                SetBrightness(_brightness);
                _root.GetComponent<MeshRenderer>().sharedMaterial = _material;
                _audio = _root.AddComponent<AudioSource>();
                _audio.playOnAwake = false; _audio.spatialBlend = 1;
                _audio.rolloffMode = AudioRolloffMode.Logarithmic;
                _audio.minDistance = 2; _audio.maxDistance = 30;
                ApplyAudioSettings(_audio);
                _player = _root.AddComponent<VideoPlayer>();
                _player.playOnAwake = false; _player.source = VideoSource.Url;
                _errorHandler = new Action<VideoPlayer, string>((_, detail) =>
                {
                    // Unity messages can include signed/capability URLs; expose only the error code.
                    var code = System.Text.RegularExpressions.Regex.Match(detail ?? "", @"\b0x[0-9a-fA-F]{8}\b");
                    Error = "本机媒体读取或解码失败" + (code.Success ? "（" + code.Value + "）" : "")
                        + "；请重试视频（详细错误见 Unity Player.log）";
                });
                _player.errorReceived += _errorHandler;
                _seekHandler = new Action<VideoPlayer>(_ => _sync.Complete(Time.unscaledTime));
                _player.seekCompleted += _seekHandler;
                _prepareHandler = new Action<VideoPlayer>(player =>
                {
                    try
                    {
                        if (player == _player) ConfigurePresentation();
                        else if (player == _nextPlayer) ConfigureNextTexture();
                    }
                    catch { Error = "本机视频贴图创建失败；请降低画质后重试"; }
                });
                _player.prepareCompleted += _prepareHandler;
                _endHandler = new Action<VideoPlayer>(player => { if (player == _player) Ended = true; });
                _player.loopPointReached += _endHandler;
                _frameHandler = new Action<VideoPlayer, long>((player, _) =>
                {
                    if (player != _player || !_presentationPending) return;
                    _material!.mainTexture = _texture;
                    _presentationPending = false;
                    player.sendFrameReadyEvents = false;
                });
                _player.frameReady += _frameHandler;
                // Texture follows encoded pixels; the quad below applies display/pixel aspect once.
                _player.aspectRatio = VideoAspectRatio.Stretch;
                _player.waitForFirstFrame = true;
                _player.renderMode = VideoRenderMode.RenderTexture; _player.targetTexture = _texture;
                _player.audioOutputMode = VideoAudioOutputMode.AudioSource;
                _player.controlledAudioTrackCount = 1; _player.EnableAudioTrack(0, true); _player.SetTargetAudioSource(0, _audio);
                _player.skipOnDrop = true; _player.isLooping = false;
            }
            catch { Dispose(); throw; }
        }
        _root.transform.position = new Vector3(x, y, z);
        _root.transform.rotation = Quaternion.Euler(0, yaw, 0);
        _screenWidth = width;
        ApplyDisplaySize();
    }
    private static RenderTexture CreateTexture(int width, int height)
    {
        var texture = new RenderTexture(width, height, 0, RenderTextureFormat.ARGB32)
        {
            name = "Bilibili_VideoTexture",
            filterMode = FilterMode.Bilinear,
            wrapMode = TextureWrapMode.Clamp,
            anisoLevel = 4,
            antiAliasing = 1,
            useMipMap = false,
            autoGenerateMips = false,
            // Video resolution must not follow the game's dynamic render scale.
            useDynamicScale = false
        };
        if (!texture.Create())
        {
            Object.Destroy(texture);
            throw new InvalidOperationException("视频贴图分配失败");
        }
        ClearTexture(texture);
        return texture;
    }
    private static void ClearTexture(RenderTexture texture)
    {
        var previous = RenderTexture.active;
        try { RenderTexture.active = texture; GL.Clear(true, true, Color.black); }
        finally { RenderTexture.active = previous; }
    }
    private void ConfigurePresentation()
    {
        if (!Prepared || _material == null) return;
        var size = VideoPresentation.TextureSize(_player!.width, _player.height, SystemInfo.maxTextureSize);
        if (size.Width == 0 || size.Height == 0) throw new InvalidOperationException("视频分辨率无效");
        if (_texture == null || _texture.width != size.Width || _texture.height != size.Height)
        {
            var replacement = CreateTexture(size.Width, size.Height);
            var previous = _texture;
            _player.targetTexture = replacement;
            _material.mainTexture = replacement;
            _texture = replacement;
            if (previous != null) { previous.Release(); Object.Destroy(previous); }
        }
        ApplyDisplaySize();
    }
    private void ApplyDisplaySize()
    {
        if (_root == null) return;
        var size = Prepared
            ? VideoPresentation.DisplaySize(_screenWidth, _player!.width, _player.height, _player.pixelAspectRatioNumerator, _player.pixelAspectRatioDenominator)
            : VideoPresentation.DisplaySize(_screenWidth, 16, 9, 1, 1);
        _root.transform.localScale = new Vector3(size.Width, size.Height, 1);
    }
    // Prepare the next sealed MP4 without stopping the audible decoder or changing its texture.
    public void QueueLiveSegment(string url)
    {
        if (_root == null || LiveSegmentQueued) return;
        if (_nextPlayer == null)
        {
            var standby = new GameObject("Bilibili_LiveStandby");
            standby.transform.SetParent(_root.transform, false);
            _nextAudio = standby.AddComponent<AudioSource>();
            _nextAudio.playOnAwake = false; _nextAudio.spatialBlend = 1;
            _nextAudio.rolloffMode = AudioRolloffMode.Logarithmic;
            _nextAudio.maxDistance = 30;
            ApplyAudioSettings(_nextAudio);
            _nextPlayer = standby.AddComponent<VideoPlayer>();
            _nextPlayer.playOnAwake = false; _nextPlayer.source = VideoSource.Url;
            _nextPlayer.aspectRatio = VideoAspectRatio.Stretch;
            _nextPlayer.waitForFirstFrame = true;
            _nextPlayer.renderMode = VideoRenderMode.RenderTexture;
            _nextTexture = CreateTexture(16, 9);
            _nextPlayer.targetTexture = _nextTexture;
            _nextPlayer.audioOutputMode = VideoAudioOutputMode.AudioSource;
            _nextPlayer.controlledAudioTrackCount = 1;
            _nextPlayer.EnableAudioTrack(0, true); _nextPlayer.SetTargetAudioSource(0, _nextAudio);
            _nextPlayer.skipOnDrop = true; _nextPlayer.isLooping = false;
            _nextPlayer.errorReceived += _errorHandler;
            _nextPlayer.prepareCompleted += _prepareHandler;
            _nextPlayer.seekCompleted += _seekHandler;
            _nextPlayer.loopPointReached += _endHandler;
            _nextPlayer.frameReady += _frameHandler;
        }
        _nextAudio!.mute = true;
        _nextPlayer.Stop(); _nextPlayer.url = url;
        _nextQueued = true; _nextPrepareAt = Time.unscaledTime;
        _nextPlayer.Prepare();
    }
    private void ConfigureNextTexture()
    {
        if (_nextPlayer == null || !_nextPlayer.isPrepared) return;
        var size = VideoPresentation.TextureSize(_nextPlayer.width, _nextPlayer.height, SystemInfo.maxTextureSize);
        if (size.Width == 0 || size.Height == 0) throw new InvalidOperationException("直播分辨率无效");
        if (_nextTexture != null && _nextTexture.width == size.Width && _nextTexture.height == size.Height) return;
        var replacement = CreateTexture(size.Width, size.Height);
        var previous = _nextTexture;
        _nextPlayer.targetTexture = replacement; _nextTexture = replacement;
        if (previous != null) { previous.Release(); Object.Destroy(previous); }
    }
    public bool AdvanceLiveSegment()
    {
        if (!_nextQueued || _nextPlayer == null) return false;
        if (!_nextPlayer.isPrepared)
        {
            if (Time.unscaledTime - _nextPrepareAt > 30) Error = "直播下一段准备超时";
            return false;
        }
        // Each player retains its own audio target and texture; only the presented slot changes.
        _player!.Stop(); _audio!.mute = true;
        (_player, _nextPlayer) = (_nextPlayer, _player);
        (_audio, _nextAudio) = (_nextAudio, _audio);
        (_texture, _nextTexture) = (_nextTexture, _texture);
        // Keep the previous frame visible until the incoming decoder actually presents a frame.
        _presentationPending = true; _player.sendFrameReadyEvents = true;
        _audio!.mute = false;
        SetVolume(_volume); ApplyDisplaySize();
        _nextQueued = false; Ended = false;
        _sync.Reset(Time.unscaledTime); _playingRequested = true;
        _player.Play();
        return true;
    }
    public void Open(string url, bool streaming = false, bool preserveFrame = false)
    {
        if (_player == null) return;
        _streaming = streaming;
        if (preserveFrame) { _player.Stop(); _nextPlayer?.Stop(); _nextQueued = false; } else Stop();
        _presentationPending = false; _player.sendFrameReadyEvents = false;
        if (_nextPlayer != null) _nextPlayer.sendFrameReadyEvents = false;
        Ended = false; Error = null; _playingRequested = null;
        _sync.Reset(Time.unscaledTime);
        _player.url = url; _prepareAt = Time.unscaledTime; _player.Prepare();
    }
    public void Sync(double seconds, bool playing, bool force = false)
    {
        if (!Prepared || _player == null) return;
        // A growing fragmented MP4 has no stable duration or random-access index yet.
        // The runtime switches to indexed full-cache playback when timeline correction is needed.
        if (!_streaming && Duration > 0) seconds = Math.Min(seconds, Math.Max(0, Duration - .1));
        if (!_streaming && _player!.canSetTime && _sync.ShouldSeek(Time.unscaledTime, _player.time, seconds, playing, HasFrame, force))
            _player.time = seconds;
        // Play/Pause are state transitions, not per-second buffer-restart commands.
        if (_playingRequested != playing)
        {
            if (playing) _player.Play(); else _player.Pause();
            _playingRequested = playing;
        }
    }
    public void Stop()
    {
        if (_player != null) _player.Stop();
        _nextPlayer?.Stop(); _nextQueued = false; _presentationPending = false;
        if (_player != null) _player.sendFrameReadyEvents = false;
        if (_nextPlayer != null) _nextPlayer.sendFrameReadyEvents = false;
        if (_material != null) _material.mainTexture = _texture;
        if (_audio != null) _audio.mute = false;
        _playingRequested = null; Ended = false;
        if (_texture != null) ClearTexture(_texture);
    }
    public bool NoDistanceAttenuation { get; private set; }
    public void SetNoDistanceAttenuation(bool enabled)
    {
        NoDistanceAttenuation = enabled;
        ApplyAudioSettings(_audio);
        ApplyAudioSettings(_nextAudio);
    }
    public void SetVolume(float volume)
    {
        _volume = float.IsFinite(volume) ? Math.Clamp(volume, 0, 2) : .7f;
        ApplyAudioSettings(_audio);
        ApplyAudioSettings(_nextAudio);
    }
    private void ApplyAudioSettings(AudioSource? audio)
    {
        if (audio == null) return;
        // 2D playback removes distance attenuation; toggling back restores spatial audio.
        // Do not change mute: the prepared live decoder must remain silent until handoff.
        audio.spatialBlend = NoDistanceAttenuation ? 0 : 1;
        audio.volume = Math.Min(_volume, 1);
        // Extra slider range only extends the unattenuated radius in spatial mode.
        audio.minDistance = 2 + 2 * Math.Clamp(_volume - 1, 0, 1);
    }
    public void Dispose()
    {
        if (_player != null)
        {
            if (_errorHandler != null) _player.errorReceived -= _errorHandler;
            if (_seekHandler != null) _player.seekCompleted -= _seekHandler;
            if (_prepareHandler != null) _player.prepareCompleted -= _prepareHandler;
            if (_endHandler != null) _player.loopPointReached -= _endHandler;
            if (_frameHandler != null) _player.frameReady -= _frameHandler;
            _player.Stop(); _player.targetTexture = null;
        }
        if (_nextPlayer != null)
        {
            if (_errorHandler != null) _nextPlayer.errorReceived -= _errorHandler;
            if (_seekHandler != null) _nextPlayer.seekCompleted -= _seekHandler;
            if (_prepareHandler != null) _nextPlayer.prepareCompleted -= _prepareHandler;
            if (_endHandler != null) _nextPlayer.loopPointReached -= _endHandler;
            if (_frameHandler != null) _nextPlayer.frameReady -= _frameHandler;
            _nextPlayer.Stop(); _nextPlayer.targetTexture = null;
        }
        _nextQueued = false; _presentationPending = false; _frameHandler = null;
        _nextPlayer = null; _nextAudio = null;
        if (_nextTexture != null) { _nextTexture.Release(); Object.Destroy(_nextTexture); _nextTexture = null; }
        _errorHandler = null; _seekHandler = null; _prepareHandler = null; _endHandler = null; Error = null; Ended = false;
        _playingRequested = null; _sync.Reset(Time.unscaledTime);
        if (_root != null) { _root.SetActive(false); Object.Destroy(_root); }
        if (_material != null) Object.Destroy(_material);
        if (_texture != null) { _texture.Release(); Object.Destroy(_texture); }
        _root = null; _player = null; _audio = null; _material = null; _texture = null;
    }
}
