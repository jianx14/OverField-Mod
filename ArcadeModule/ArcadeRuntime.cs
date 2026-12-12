using System.Collections.Concurrent;
using Chat.Client;
using MelonLoader;
using mod;
using mod.st;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace ArcadeModule;
internal sealed class ArcadeRuntime : IDisposable
{
 readonly NetChater _net = NetChater.Instance;
 readonly ConcurrentQueue<Action> _queue = new();
 readonly CancellationTokenSource _life = new();
 readonly ArcadeWorld _world = new();
 NativeArcadeUI? _native;
 NativeArcadeBeacon? _beacon;
 ChatClient? _client;
 Action<string,string>? _handler;
 JObject? _state;
 JArray _rooms = new();
 readonly Dictionary<string, (long version, long stamp)> _roomOrder = new();
 long _directoryStamp = -1;
  bool _awaitingSceneSnapshot;
 public JArray Rooms => (JArray)_rooms.DeepClone();
 int _epoch, _sceneEpoch, _revision = -1;
 int? _sceneHandle;
 long _lastSnapshotAt = -1;
 string _pendingLeave = "";
 float _receipt, _poll, _leaveRetry;
 long _serverNow;
 string _channel = "", _notice = "空中消失方块：留在平台上，最后存活者获胜";
 bool _visible, _disposed, _busy, _fall, _unsupported, _abandonedRequest;
 const string UnsupportedNotice = "当前 Mod 服务器尚未安装游戏厅协议（ARCADE）。请更新并重启 Mod 服务端；重连后自动检测。";
 string _playing = "", _podium = "", _left = "";
 public void Start()
 {
  _native = new NativeArcadeUI(() => { if(_unsupported) _native?.SetStatus(UnsupportedNotice); Send("snapshot"); }, () => Send("create"), () => Send("join"), () => Send("start"));
  _native.LeaveRequested=()=>Send("leave");
   _native.RoomSelected=SelectRoom;
   _native.JoinRequestedMatch=match=>Send("join", expectedMatch: match);
  _beacon = new NativeArcadeBeacon(data => Send("beacon", data), match => Send("join", expectedMatch: match), () => _native?.Hide(), Notice, () => Send("leave"), ViewRoom, match => Send("start", expectedMatch: match));
  _native.Install(); MelonEvents.OnGUI.Subscribe(Draw); TipMsgCore.Tip_actions += Chat;
 }
 void ViewRoom(string match)
 {
  if(_disposed || !_net.ChannelReady || !IsMember(_state) || match!=(string?)_state?["matchId"] || (string?)_state?["phase"]!="lobby") return;
  _native?.OpenCustomRoom(membersOnly: true);
 }
 public void Open() { _visible = true; Send("snapshot"); }
 public void Close() => _visible = false;
 void Chat(string name,string text) { if (TipMsgCore.i != null && name == TipMsgCore.i.mainplayername && text.Trim().TrimStart('.') == "arcade") Open(); }
 public void Update()
 {
  if (_disposed) return;
  int scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene().handle;
  if (!ReferenceEquals(_client,_net.Client) || _revision != _net.ChannelRevision)
  {
   Detach(); Reset(); _rooms = new JArray(); _roomOrder.Clear(); _directoryStamp = -1; _epoch++; _busy=false; _abandonedRequest=false; _unsupported=false; _pendingLeave=""; _left=""; _lastSnapshotAt=-1; _sceneHandle=scene;
   _native?.SetStatus("正在等待当前频道的房间状态。"); _revision=_net.ChannelRevision; _channel=_net.DesiredChannel; _client=_net.Client;
   if (_client != null) { int epoch=_epoch; _handler=(command,json) => { if(command=="ARCADE_EVENT") { int sceneEpoch=_sceneEpoch; _queue.Enqueue(() => { if(epoch==_epoch && sceneEpoch==_sceneEpoch) ApplyEnvelope(JObject.Parse(json), false); }); } }; _client.JsonNotification += _handler; }
   _poll=0;
  }
  if((_sceneHandle.HasValue && _sceneHandle.Value!=scene) || _world.SceneChanged)
  {
   _sceneEpoch++;
   _abandonedRequest |= _busy;
   _left=(string?)_state?["matchId"]??(_pendingLeave.Length>0 ? _pendingLeave : _left);
   if(IsMember(_state)) QueueSceneLeave(_left);
   Reset(); ClearDirectory(); _awaitingSceneSnapshot=true; _poll=0; _native?.Hide();
  }
  _sceneHandle=scene;
  for(int i=0;i<64 && _queue.TryDequeue(out var action);i++) try { action(); } catch(Exception e) { Notice(e.Message); }

   _beacon?.Tick();
    if(_playing.Length>0 || _podium.Length>0) NativeArcadeUI.SuppressCarryHall();
   if (!_net.ChannelReady || _client?.IsConnected != true) { if(_state!=null) Reset(); _native?.SetStatus("正在等待 Mod 服务器连接和频道就绪。"); return; }
  if(_pendingLeave.Length>0)
  { if(!_busy && Time.unscaledTime>=_leaveRetry) Send("leave", expectedMatch: _pendingLeave); }
  else if(!_unsupported && Time.unscaledTime>=_poll && !_busy) { _poll=Time.unscaledTime+2; Send("snapshot"); }

   if(_state==null) return;
  long now=_serverNow+(long)((Time.realtimeSinceStartup-_receipt)*1000);
  string phase=(string?)_state["phase"]??"idle", match=(string?)_state["matchId"]??"";
  var players=_state["players"] as JArray;
  var me=players?.OfType<JObject>().FirstOrDefault(p=>(string?)p["id"]==_client.SessionId);
  if(match==_left) return;
  if(phase=="running" && me!=null && TipMsgCore.i?.mainplayer!=null)
  {
   if(_playing!=match) { _world.Begin((int)(_state["seed"]??0),players!.IndexOf(me)); _playing=match; _fall=false; _visible=false; _native?.Hide(); }
   _world.Tick(now-(long)(_state["startAtMs"]??now));
   if(!_fall && !_busy && (bool?)me["alive"]==true && _world.HasFallen) { _fall=true; Send("fall"); }
  }
  if(phase=="podium" && me!=null && _podium!=match && TipMsgCore.i?.mainplayer!=null)
  { _podium=match; _world.Award((int?)me["rank"]??0,(int?)me["danceIndex"]??0,_state["ranking"] as JArray,_client.SessionId); _visible=false; }
  if((phase=="idle" || (bool?)_state["exists"]!=true) && (_playing.Length>0 || _podium.Length>0)) Reset();
 }
 bool IsMember(JObject? state) => state?["players"] is JArray players && players.Any(p=>(string?)p["id"]==_client?.SessionId);
 void QueueSceneLeave(string match)
 {
  if(string.IsNullOrEmpty(match)) return;
  _pendingLeave=match; _left=match; _leaveRetry=0;
 }
 void ApplyEnvelope(JObject envelope, bool reply)
 {
  var state = envelope["arcade"] as JObject;
  if(_disposed || (_awaitingSceneSnapshot && !reply)) return;
  if(reply) _awaitingSceneSnapshot=false;
  if(state != null && !string.Equals((string?)state["channel"], _channel, StringComparison.OrdinalIgnoreCase)) return;
  long stamp = (long?)envelope["serverNowMs"] ?? (long?)state?["serverNowMs"] ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
  string changed = (string?)state?["matchId"] ?? "";
  long version = (long?)state?["version"] ?? 0;
  bool staleRoom = _roomOrder.TryGetValue(changed, out var previous) &&
      (version < previous.version || ((long?)state?["serverNowMs"] ?? stamp) < previous.stamp);
  if(envelope["rooms"] is JArray rooms && stamp >= _directoryStamp && !staleRoom)
  { _directoryStamp = stamp; _rooms = (JArray)rooms.DeepClone(); }
  string match = (string?)state?["matchId"] ?? "";
  string selected = (string?)_state?["matchId"] ?? "";
  // A broadcast describes the changed room, not necessarily the room this client joined.
  if(!staleRoom && (reply || IsMember(state) || (match.Length > 0 && match == selected)) &&
     (match == selected || stamp >= _lastSnapshotAt)) Apply(state);
  RefreshDirectoryViews();
 }
 void RefreshDirectoryViews()
 {
  string self = _client?.SessionId ?? "";
  _native?.ApplyRooms(_rooms, (string?)_state?["matchId"] ?? "", self);
  _beacon?.ApplyRooms(_rooms, self);
 }
 void ClearDirectory()
 {
  _rooms = new JArray();
  // Keep the timestamp fence: queued pre-reset directories must not reappear.
  _native?.ApplyRooms(_rooms, "", _client?.SessionId ?? "");
 }
 public void SelectRoom(string match)
 {
  if(IsMember(_state) && (string?)_state?["matchId"] != match)
  { Notice("请先退出当前房间，再查看其他房间。"); return; }
  Send("snapshot", expectedMatch: match);
 }
 void Apply(JObject? state)
 {
  if(state==null || !string.Equals((string?)state["channel"],_channel,StringComparison.OrdinalIgnoreCase)) return;
  long version=(long?)state["version"]??0, stamp=(long?)state["serverNowMs"]??DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
  string match=(string?)state["matchId"]??"";
  // Preserve ordering across local scene/leave resets, which intentionally clear _state.
  if(_roomOrder.TryGetValue(match, out var order) && (version < order.version || stamp < order.stamp)) return;
   _roomOrder[match] = (version, stamp);
  _lastSnapshotAt=stamp;
  if(_abandonedRequest && IsMember(state)) QueueSceneLeave(match);

  _native?.SetStatus(_pendingLeave.Length>0 ? "正在退出上一场景的房间…" : "");
  _native?.Apply(state,_client?.SessionId??"");
  if(match.Length>0 && match==_left) _beacon?.Clear();
  else { _beacon?.Acknowledge(state["beacon"] as JObject); _beacon?.Apply(state,_client?.SessionId??""); }
  // A newer snapshot can still arrive with more network delay. Never rewind an active match.
   long clock=stamp;
   if(match.Length>0 && match==(string?)_state?["matchId"])
    clock=Math.Max(clock,_serverNow+(long)((Time.realtimeSinceStartup-_receipt)*1000));
   _state=state; _serverNow=clock; _receipt=Time.realtimeSinceStartup;
 }
 async void Send(string action, JObject? beacon = null, string? expectedMatch = null)
 {
  if(_disposed || _busy || (_pendingLeave.Length>0 && action!="leave")) return;
   if(_unsupported) { _native?.SetStatus(UnsupportedNotice); return; }
   if(!_net.ChannelReady || _client==null) { _native?.SetStatus("正在等待 Mod 服务器连接和频道就绪。"); return; }
  if(action is not ("leave" or "join" or "snapshot") && expectedMatch != null && expectedMatch != (string?)_state?["matchId"]) { Notice("信标已失效，请重新靠近当前信标。"); return; }
   int epoch=_epoch, sceneEpoch=_sceneEpoch; var client=_client; string channel=_channel; string? match=expectedMatch ?? (string?)_state?["matchId"] ?? (action=="leave" ? _left : null);
  if(action=="create") match=null;
   if(action=="snapshot" && string.IsNullOrEmpty(match)) match=null;
   if(action=="join" && IsMember(_state) && match!=(string?)_state?["matchId"])
   { Notice("请先退出当前房间，再加入其他房间。"); return; }
   if(action is "join" or "start" or "fall" or "leave" or "beacon")
   { if(string.IsNullOrEmpty(match)) { Notice("请先选择一个房间。"); return; } }
   _busy=true;
  if(action is "join" or "create") _abandonedRequest=false;
  if(action=="leave" && match==_pendingLeave) _leaveRetry=Time.unscaledTime+3;
  try
  {
   var fields=new JObject { ["channel"]=channel,["action"]=action }; if(!string.IsNullOrEmpty(match)) fields["matchId"]=match;
   if(action is "create" or "join") fields["headId"] = NativeArcadeUI.LocalHeadId;
    if(beacon != null) fields["beacon"] = beacon;
    string reply=await client.RequestJsonAsync("ARCADE",fields.ToString(Newtonsoft.Json.Formatting.None),_life.Token).ConfigureAwait(false);
   _queue.Enqueue(()=> {
    if(epoch!=_epoch || _disposed) return;
    _busy=false;
    var envelope=JObject.Parse(reply);
     var state=envelope["arcade"] as JObject;
    if(action=="leave")
    {
     if(match==_pendingLeave) { _pendingLeave=""; _poll=0; }
     _abandonedRequest=false; _left=match??""; Reset();
    }
    else if(sceneEpoch!=_sceneEpoch)
    {
     // A create/join may have committed on the server after the scene was abandoned.
     if((action is "join" or "create") && IsMember(state)) QueueSceneLeave((string?)state?["matchId"]??"");
     _abandonedRequest=false;
     return;
    }
    if(action is "join" or "create") _left="";
    ApplyEnvelope(envelope, true);
    if(action=="join" && _pendingLeave.Length==0 && (bool?)_state?["exists"]==true &&
       (string?)_state?["phase"]=="lobby" && (string?)_state?["matchId"]==(string?)state?["matchId"])
     _native?.OpenCustomRoom(membersOnly: true);
   });
  }
  catch(Exception e) { _queue.Enqueue(()=> {
    if(epoch!=_epoch || _disposed) return;
    _busy=false;
    if(action=="leave" && match==_pendingLeave && e is Chat.Protocol.ChatException { Code: "arcade_not_found" or "stale_arcade" })
    { _pendingLeave=""; _abandonedRequest=false; _poll=0; _native?.SetStatus(""); return; }
    if(sceneEpoch!=_sceneEpoch && action!="leave") return;
    if(action=="fall") _fall=false;
     if(action=="beacon" && e is Chat.Protocol.ChatException { Code: "bad_arcade_action" })
     { _beacon?.DisablePublishing(); Notice("当前 Mod 服务器不支持信标同步，请升级服务端；本地放置可用，但其他玩家无法通过信标加入。"); return; }
    if(e is Chat.Protocol.ChatException { Code: "unknown_command" } || e.Message.Contains("未知命令: ARCADE",StringComparison.OrdinalIgnoreCase))
    {
     _unsupported=true; _native?.SetStatus(UnsupportedNotice); Notice(UnsupportedNotice);
    }
    else { _poll=Time.unscaledTime+10; _native?.SetStatus(e.Message); Notice(e.Message); }
   }); }
 }
 void Notice(string text) { _notice=text; MelonLogger.Msg("[Arcade] "+text); }
 void Draw()
 {
  if(!_visible || _disposed) return;
  GUILayout.BeginArea(new Rect(30,80,500,540),GUI.skin.box);
  GUILayout.Label("游戏厅 · 空中消失方块"); GUILayout.Label(_notice);
  GUILayout.Label("频道："+_channel+"　状态："+((string?)_state?["phase"]??"等待连接"));
  if(_state?["players"] is JArray players) foreach(var p in players) GUILayout.Label($"{p["nick"]}　{((int?)p["rank"]>0 ? "第"+p["rank"]+"名" : (bool?)p["alive"]==true ? "参赛中" : "已淘汰")}");
  if(GUILayout.Button("创建游戏")) Send("create"); if(GUILayout.Button("加入 / 观战")) Send("join");
  if(GUILayout.Button("开始（房主，至少2人）")) Send("start");
  if(GUILayout.Button("退出本局")) Send("leave"); if(GUILayout.Button("关闭")) Close();
  GUILayout.EndArea();
 }
 void Reset() { if(_playing.Length>0 || _podium.Length>0) NativeArcadeUI.SuppressCarryHall(true); _native?.ClearState(); _beacon?.Clear(); _world.Restore(); _state=null; _playing=""; _podium=""; _fall=false; }
 void Detach() { if(_client!=null) _client.JsonNotification-=_handler; _client=null; }
 public void Dispose() { if(_disposed)return;
  string? match=_pendingLeave.Length>0 ? _pendingLeave : (string?)_state?["matchId"];
  if(_client?.IsConnected==true && !string.IsNullOrEmpty(match) && (_pendingLeave.Length>0 || IsMember(_state)))
  {
   var fields=new JObject { ["channel"]=_channel,["action"]="leave",["matchId"]=match };
   _ = _client.RequestJsonAsync("ARCADE",fields.ToString(Newtonsoft.Json.Formatting.None)).ContinueWith(t=> { if(t.IsFaulted) System.Diagnostics.Debug.WriteLine(t.Exception); },TaskScheduler.Default);
  }
  _disposed=true; _life.Cancel(); Detach(); _beacon?.Dispose(); _native?.Dispose(); MelonEvents.OnGUI.Unsubscribe(Draw); TipMsgCore.Tip_actions-=Chat; Reset(); _world.Dispose(); _life.Dispose(); }
}
