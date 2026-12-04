using System.Collections.Concurrent;
using System.Globalization;
using Chat.Client;
using UnityEngine;

namespace BilibiliScreenModule;

internal sealed partial class ScreenRuntime
{
    private PlaylistLibrary? _library;
    private PlaylistMetadata? _metadata;
    // Metadata is local work, independent of the channel epoch. Always deliver its finally cleanup.
    private readonly ConcurrentQueue<Action> _metadataQueue = new();
    private bool _playlistPage, _episodePage, _metadataBusy, _libraryReady;
    private readonly EpisodePagination _episodePaging = new();
    private GUIStyle? _autoplayStyle;
    private string _playlistInput = "", _playlistPart = "1", _presetName = "", _confirmPlaylist = "";
    private string _playlistStatus = "本机列表仅保存 BV、分P和标题，不上传账号或视频地址";
    private int _playlistCursor = -1, _playlistSelected = -1, _playlistUiPage, _presetIndex;
    private int _selectionSequence;
    private string? _expectedPlaylistVideo;
    private const int PlaylistRows = 8;
    private IReadOnlyList<PlaylistEntry> ActivePlaylist => _library?.Entries.Count > 0
        ? _library.Entries : _source?.Playlist ?? Array.Empty<PlaylistEntry>();
    private bool UsingLocalPlaylist => _library?.Entries.Count > 0;
    private static string EntryKey(PlaylistEntry e) => e.Bvid + ":" + e.Page;
    private static string SnapshotKey(ScreenSnapshot? s) => s?.Exists != true ? "" : s.LiveRoomId > 0 ? "live:" + s.LiveRoomId : s.Bvid + ":" + s.Page;
    private void StartPlaylist()
    {
        try { _metadata = new PlaylistMetadata(); _library = new PlaylistLibrary(BilibiliPaths.DataDirectory); ReloadPlaylist(); }
        catch (Exception e) { _libraryReady = false; _playlistStatus = "本机列表不可用：" + e.Message; }
    }
    private void ReloadPlaylist()
    {
        try
        {
            _library!.Reload(); _libraryReady = true; _selectionSequence++; _expectedPlaylistVideo = null;
            _playlistSelected = -1; _playlistCursor = -1; _playlistUiPage = 0;
            _autoPlaylist = false; _playlistPlayback.Reset(); MatchPlaylistCursor();
            _playlistStatus = "已读取本机播放列表；所有修改自动保存";
        }
        catch (Exception e) { _libraryReady = false; _playlistStatus = "列表读取失败，已禁止编辑以保护原文件：" + e.Message; }
    }
    private int CurrentPlaylistIndex
    {
        get
        {
            var items = ActivePlaylist; string key = SnapshotKey(_state);
            if (_playlistCursor >= 0 && _playlistCursor < items.Count && EntryKey(items[_playlistCursor]) == key) return _playlistCursor;
            for (int i = 0; i < items.Count; i++) if (EntryKey(items[i]) == key) return i;
            return -1;
        }
    }
    private void MatchPlaylistCursor() => _playlistCursor = CurrentPlaylistIndex;
    private string CurrentMediaTitle
    {
        get
        {
            if (IsLive) return _live?.Title ?? "直播间 " + _state!.LiveRoomId;
            int index = CurrentPlaylistIndex;
            if (UsingLocalPlaylist && index >= 0 && !string.IsNullOrWhiteSpace(ActivePlaylist[index].Title)) return ActivePlaylist[index].Title;
            if (!string.IsNullOrWhiteSpace(_source?.Title)) return _source!.Title;
            return string.IsNullOrEmpty(_state?.Bvid) ? "尚未选择视频" : _state!.Bvid + " · P" + _state.Page;
        }
    }
    private void ObservePlaylistState(ScreenSnapshot next)
    {
        string key = SnapshotKey(next);
        if (key != SnapshotKey(_state))
        {
            if (_expectedPlaylistVideo != key)
            {
                _autoPlaylist = false; _expectedPlaylistVideo = null; _selectionSequence++;
                _playlistCursor = -1;
            }
            _playlistPlayback.Reset();
        }
    }
    private void ResetPlaylistChannel()
    {
        _autoPlaylist = false; _expectedPlaylistVideo = null; _selectionSequence++;
        _playlistCursor = -1; _playlistPlayback.Reset(); CancelTimeline(); CancelWindowDrag();
    }
    private void SelectPlaylistVideo(string bvid, int page, int index, bool startPlaying)
    {
        if (!Owner || _busy || _unsupported) { Notice("共享播放仅拥有者可用，请等待上一条操作完成"); return; }
        int epoch = _epoch, sequence = ++_selectionSequence;
        string key = bvid + ":" + page;
        _expectedPlaylistVideo = key;
        _playlistCursor = index;
        CancelTimeline();
        Send((c, ch, t) => c.SetScreenVideoAsync(ch, bvid, page, t), () =>
        {
            if (epoch != _epoch || sequence != _selectionSequence || !Owner || SnapshotKey(_state) != key) return;
            _expectedPlaylistVideo = null;
            _playlistCursor = index; MatchPlaylistCursor(); _playlistPlayback.Reset();
            if (startPlaying && _state?.IsPlaying != true)
                Send((c, ch, t) => c.PlayScreenAsync(ch, t));
        }, () => { if (epoch == _epoch && sequence == _selectionSequence) { _expectedPlaylistVideo = null; _playlistCursor = -1; _autoPlaylist = false; } });
    }
    private void PlayPlaylistItem(int index)
    {
        var items = ActivePlaylist;
        if (index < 0 || index >= items.Count) return;
        var item = items[index]; SelectPlaylistVideo(item.Bvid, item.Page, index, true);
    }
    private void StepPlaylist(int direction)
    {
        int index = CurrentPlaylistIndex;
        if (index >= 0) PlayPlaylistItem(index + direction);
    }
    private void AddPlaylistInput()
    {
        if (_metadataBusy || !_libraryReady || _metadata == null) return;
        if (!int.TryParse(_playlistPart, NumberStyles.None, CultureInfo.InvariantCulture, out int page) || page < 1 || page > 1000)
        { _playlistStatus = "分P请输入 1–1000 的整数"; return; }
        string input = _playlistInput.Trim(), part = _playlistPart;
        var metadata = _metadata; var token = _lifetime.Token;
        string? session = _auth.Current;
        _metadataBusy = true; _playlistStatus = "正在本机获取标题并校验分P…";
        _ = Task.Run(async () =>
        {
            PlaylistEntry? entry = null; string? error = null;
            try { metadata.SetSession(session); entry = await metadata.ResolveAsync(input, page, token); }
            catch (Exception e) { error = e is OperationCanceledException ? "获取已取消，可重试" : "获取标题失败，可保留输入重试：" + e.Message; }
            if (_disposed) return;
            _metadataQueue.Enqueue(() =>
            {
                try
                {
                    if (error != null) { _playlistStatus = error; return; }
                    _library!.Add(entry!); _selectionSequence++; _expectedPlaylistVideo = null;
                    MatchPlaylistCursor(); _playlistStatus = "已加入并保存：" + entry!.Title;
                    if (_playlistInput.Trim() == input && _playlistPart == part) _playlistInput = "";
                    _playlistSelected = _library.Entries.Count - 1; _playlistUiPage = _playlistSelected / PlaylistRows;
                }
                catch (Exception e) { _playlistStatus = "加入失败，输入已保留，可重试：" + e.Message; }
                finally { _metadataBusy = false; }
            });
        });
    }
    private void MutatePlaylist(Action action, Action? after = null)
    {
        if (!_libraryReady) return;
        try { action(); _selectionSequence++; _expectedPlaylistVideo = null; after?.Invoke(); _confirmPlaylist = ""; _playlistPlayback.Reset(); _playlistStatus = "已自动保存本机列表"; }
        catch (Exception e) { _playlistStatus = "保存失败，原列表保持不变：" + e.Message; }
    }
    private void RemoveSelectedPlaylist()
    {
        int selected = _playlistSelected;
        MutatePlaylist(() => _library!.RemoveAt(selected), () =>
        {
            if (_playlistCursor == selected) { _playlistCursor = -1; _autoPlaylist = false; }
            else if (_playlistCursor > selected) _playlistCursor--;
            _playlistSelected = Math.Min(selected, _library!.Entries.Count - 1);
        });
    }
    private void MoveSelectedPlaylist(int offset)
    {
        int from = _playlistSelected, to = from + offset;
        MutatePlaylist(() => _library!.Move(from, to), () =>
        {
            if (_playlistCursor == from) _playlistCursor = to;
            else if (_playlistCursor == to) _playlistCursor = from;
            _playlistSelected = to; _playlistUiPage = to / PlaylistRows;
        });
    }
    private bool ConfirmPlaylist(string action)
    {
        if (_confirmPlaylist == action) { _confirmPlaylist = ""; return true; }
        _confirmPlaylist = action; _playlistStatus = "再次点击同一按钮确认；点取消或其他操作可撤销"; return false;
    }
    private void SwitchPlaylistPage(bool playlist)
    {
        if (_playlistPage == playlist && !_episodePage) return;
        CancelTimeline(); CancelWindowDrag(); GUIUtility.keyboardControl = 0;
        _playlistPage = playlist; _episodePage = false; _confirmPlaylist = "";
    }
    private void DrawPlaylistNavigation(bool enabled, bool control)
    {
        int index = CurrentPlaylistIndex, count = ActivePlaylist.Count;
        DrawAutoplayButton(new Rect(32, 197, 194, 25), enabled && Owner && !_busy && !_unsupported && !IsLive && index >= 0 && count > 1);
        GUI.enabled = enabled && !IsLive && count > 0;
        if (PanelButton(new Rect(234, 197, 166, 25), count == 0 ? "暂无选集" : "选集 " + (index >= 0 ? $"{index + 1}/{count}" : $"共{count}集"))) OpenEpisodePage();
        GUI.enabled = control && !IsLive && index > 0;
        if (PanelButton(new Rect(408, 197, 96, 25), "上一集")) StepPlaylist(-1);
        GUI.enabled = control && !IsLive && index >= 0 && index + 1 < count;
        if (PanelButton(new Rect(512, 197, 96, 25), "下一集")) StepPlaylist(1);
        GUI.enabled = enabled;
    }
    private void DrawAutoplayButton(Rect rect, bool enabled)
    {
        _autoplayStyle ??= new GUIStyle(_panelButton!) { fontStyle = FontStyle.Bold };
        // Use a solid fill rather than the skin's faint toggle tint; wording also conveys state.
        var ink = _autoPlaylist ? new Color(.025f, .12f, .07f, 1) : Color.white;
        _autoplayStyle.normal.background = Texture2D.whiteTexture;
        _autoplayStyle.hover.background = Texture2D.whiteTexture;
        _autoplayStyle.active.background = Texture2D.whiteTexture;
        _autoplayStyle.focused.background = Texture2D.whiteTexture;
        _autoplayStyle.normal.textColor = ink; _autoplayStyle.hover.textColor = ink;
        _autoplayStyle.active.textColor = ink; _autoplayStyle.focused.textColor = ink;
        var previous = GUI.backgroundColor;
        bool previousEnabled = GUI.enabled;
        try
        {
            GUI.enabled = enabled;
            GUI.backgroundColor = _autoPlaylist ? new Color(.30f, .94f, .53f, 1) : new Color(.24f, .29f, .36f, 1);
            if (GUI.Button(rect, _autoPlaylist ? "自动连播：已开启" : "自动连播：已关闭", _autoplayStyle))
            { _autoPlaylist = !_autoPlaylist; _playlistPlayback.Reset(); }
        }
        finally { GUI.backgroundColor = previous; GUI.enabled = previousEnabled; }
    }
    private void OpenEpisodePage()
    {
        if (_episodePage) return;
        CancelTimeline(); CancelWindowDrag(); GUIUtility.keyboardControl = 0;
        _playlistPage = false; _episodePage = true;
        _episodePaging.Open(CurrentPlaylistIndex, ActivePlaylist.Count, _loading);
    }
    private void DrawEpisodePage(bool enabled, float height)
    {
        var entries = ActivePlaylist;
        int current = CurrentPlaylistIndex;
        GUI.Label(new Rect(28, 120, 580, 28), UsingLocalPlaylist ? "本机列表选集 · 当前连播顺序" : "源合集 / 分P选集 · 当前连播顺序", _panelText!);
        DrawAutoplayButton(new Rect(28, 154, 220, 32), enabled && Owner && !_busy && !_unsupported && !IsLive && current >= 0 && entries.Count > 1);
        GUI.Label(new Rect(262, 154, 350, 32), "当前：" + (current >= 0 ? $"第 {current + 1} 集" : "未匹配"), _panelMuted!);
        GUI.Label(new Rect(28, 194, 584, 24), "点击一集立即共享播放；开启连播后从该集继续，末集播放完停止。", _panelMuted!);
        _episodePaging.Refresh(entries.Count, _loading);
        for (int row = 0; row < EpisodePagination.Rows; row++)
        {
            int index = _episodePaging.Page * EpisodePagination.Rows + row;
            if (index >= entries.Count) break;
            var entry = entries[index];
            GUI.enabled = enabled && Owner && !_busy && !_unsupported && !IsLive;
            string title = string.IsNullOrWhiteSpace(entry.Title) ? entry.Bvid : entry.Title;
            string label = (index == current ? "[正在播放] " : "") + $"{index + 1}. {title} · P{entry.Page}";
            if (PanelButton(new Rect(28, 226 + row * 36, 584, 32), label, index == current)) PlayPlaylistItem(index);
        }
        GUI.enabled = enabled;
        bool awaitingEntries = entries.Count == 0 && _loading;
        if (entries.Count == 0) GUI.Label(new Rect(32, 252, 570, 70), IsLive ? "直播没有选集。" : awaitingEntries ? "正在加载选集，保留当前页…" : "暂无合集或分P信息，请先设置视频并等待解析完成。", _panelWrap!);
        GUI.enabled = enabled && !awaitingEntries && _episodePaging.Page > 0;
        if (PanelButton(new Rect(28, 530, 116, 32), "上一页")) _episodePaging.Move(-1);
        GUI.enabled = enabled;
        GUI.Label(new Rect(160, 530, 300, 32), $"第 {_episodePaging.Page + 1}/{_episodePaging.Pages} 页 · " + (awaitingEntries ? "加载中…" : $"共 {entries.Count} 集"), _panelMuted!);
        GUI.enabled = enabled && !awaitingEntries && _episodePaging.Page + 1 < _episodePaging.Pages;
        if (PanelButton(new Rect(496, 530, 116, 32), "下一页")) _episodePaging.Move(1);
        GUI.enabled = enabled;
        if (PanelButton(new Rect(28, 578, 176, 32), "返回播放控制")) SwitchPlaylistPage(false);
        GUI.Label(new Rect(28, height - 84, 584, 72), !Owner ? "访客可查看列表；共享选集和连播由屏幕拥有者控制。" : UsingLocalPlaylist ? "已有本机播放列表，选集与连播优先使用本机顺序；在本机播放列表页清空后恢复源合集。" : "选集来自 B站视频的合集或分P；切集会同步给同频道玩家。", _panelWrap!);
    }
    private void DrawPlaylistPage(bool enabled, float height)
    {
        GUI.Label(new Rect(28, 120, 580, 25), "本机播放列表 · 访客也可编辑 · 共享播放仅拥有者可用", _panelText!);
        GUI.enabled = enabled && _libraryReady && !_metadataBusy;
        _playlistInput = GUI.TextField(new Rect(28, 154, 374, 32), _playlistInput, 512, _panelInput!);
        GUI.Label(new Rect(410, 154, 32, 32), "P", _panelText!);
        _playlistPart = GUI.TextField(new Rect(440, 154, 54, 32), _playlistPart, 4, _panelInput!);
        if (PanelButton(new Rect(502, 154, 110, 32), _metadataBusy ? "获取中…" : "获取并加入", true)) AddPlaylistInput();
        GUI.enabled = enabled;
        GUI.Label(new Rect(28, 190, 580, 22), "输入 BV号或完整视频链接（支持 ?p=）；失败保留输入，可重试", _panelMuted!);
        var entries = _library?.Entries ?? Array.Empty<PlaylistEntry>();
        int pages = Math.Max(1, (entries.Count + PlaylistRows - 1) / PlaylistRows);
        _playlistUiPage = Math.Clamp(_playlistUiPage, 0, pages - 1);
        for (int row = 0; row < PlaylistRows; row++)
        {
            int index = _playlistUiPage * PlaylistRows + row;
            if (index >= entries.Count) break;
            var entry = entries[index];
            if (PanelButton(new Rect(28, 218 + row * 34, 584, 30), $"{index + 1}. {entry.Title}  · P{entry.Page}" + (index == CurrentPlaylistIndex ? "  ▶" : ""), index == _playlistSelected))
            { _playlistSelected = index; _confirmPlaylist = ""; }
        }
        if (entries.Count == 0) GUI.Label(new Rect(32, 240, 570, 50), "列表为空。加入视频后，前后切换与连播优先使用本机列表。", _panelWrap!);
        GUI.enabled = enabled && _playlistUiPage > 0;
        if (PanelButton(new Rect(28, 494, 88, 28), "上一页")) _playlistUiPage--;
        GUI.enabled = enabled;
        GUI.Label(new Rect(126, 494, 250, 28), $"第 {_playlistUiPage + 1}/{pages} 页 · 共 {entries.Count} 项", _panelMuted!);
        GUI.enabled = enabled && _playlistUiPage + 1 < pages;
        if (PanelButton(new Rect(378, 494, 88, 28), "下一页")) _playlistUiPage++;
        GUI.enabled = enabled && !_metadataBusy;
        if (PanelButton(new Rect(474, 494, 138, 28), "重新读取")) { _confirmPlaylist = ""; ReloadPlaylist(); }
        bool selected = _playlistSelected >= 0 && _playlistSelected < entries.Count;
        GUI.enabled = enabled && selected && Owner && !_busy && !_unsupported;
        if (PanelButton(new Rect(28, 530, 116, 30), "播放选中", true)) PlayPlaylistItem(_playlistSelected);
        GUI.enabled = enabled && _libraryReady && selected;
        if (PanelButton(new Rect(152, 530, 88, 30), "删除项")) RemoveSelectedPlaylist();
        GUI.enabled = enabled && _libraryReady && selected && _playlistSelected > 0;
        if (PanelButton(new Rect(248, 530, 72, 30), "上移")) MoveSelectedPlaylist(-1);
        GUI.enabled = enabled && _libraryReady && selected && _playlistSelected + 1 < entries.Count;
        if (PanelButton(new Rect(328, 530, 72, 30), "下移")) MoveSelectedPlaylist(1);
        GUI.enabled = enabled && _libraryReady && entries.Count > 0;
        if (PanelButton(new Rect(408, 530, 98, 30), _confirmPlaylist == "clear" ? "确认清空" : "清空列表") && ConfirmPlaylist("clear"))
            MutatePlaylist(() => _library!.Clear(), () => { _playlistCursor = _playlistSelected = -1; _autoPlaylist = false; });
        GUI.enabled = enabled;
        if (PanelButton(new Rect(514, 530, 98, 30), "取消确认")) _confirmPlaylist = "";
        GUI.enabled = enabled && _libraryReady;
        _presetName = GUI.TextField(new Rect(28, 570, 350, 30), _presetName, 80, _panelInput!);
        string name = _presetName.Trim(); bool exists = _library?.PresetNames.Any(p => string.Equals(p, name, StringComparison.OrdinalIgnoreCase)) == true;
        if (PanelButton(new Rect(386, 570, 226, 30), exists ? (_confirmPlaylist == "save:" + name ? "确认覆盖同名预设" : "覆盖同名预设…") : "保存命名预设"))
        {
            if (name.Length == 0) _playlistStatus = "请输入预设名称";
            else if (!exists || ConfirmPlaylist("save:" + name)) MutatePlaylist(() => _library!.SavePreset(name));
        }
        var presets = _library?.PresetNames ?? Array.Empty<string>();
        _presetIndex = Math.Clamp(_presetIndex, 0, Math.Max(0, presets.Count - 1));
        GUI.enabled = enabled && _libraryReady && presets.Count > 0;
        if (PanelButton(new Rect(28, 608, 40, 30), "‹")) { _presetIndex = (_presetIndex + presets.Count - 1) % presets.Count; _confirmPlaylist = ""; }
        GUI.Label(new Rect(76, 608, 214, 30), presets.Count == 0 ? "暂无预设" : presets[_presetIndex], _panelMuted!);
        if (PanelButton(new Rect(294, 608, 40, 30), "›")) { _presetIndex = (_presetIndex + 1) % presets.Count; _confirmPlaylist = ""; }
        if (PanelButton(new Rect(342, 608, 126, 30), "载入预设…") && ConfirmPlaylist("load:" + presets[_presetIndex]))
            MutatePlaylist(() => _library!.LoadPreset(presets[_presetIndex]), () => { _playlistCursor = _playlistSelected = -1; _playlistUiPage = 0; _autoPlaylist = false; MatchPlaylistCursor(); });
        string deletion = presets.Count > 0 ? "delete:" + presets[_presetIndex] : "delete:";
        if (PanelButton(new Rect(476, 608, 136, 30), _confirmPlaylist == deletion ? "确认删除预设" : "删除预设…") && ConfirmPlaylist(deletion))
            MutatePlaylist(() => _library!.DeletePreset(presets[_presetIndex]));
        GUI.enabled = enabled;
        GUI.Label(new Rect(28, height - 76, 584, 68), _playlistStatus, _panelWrap!);
    }
}
