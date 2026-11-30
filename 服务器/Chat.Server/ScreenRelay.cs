using System.Text.RegularExpressions;
using Chat.Protocol;

namespace Chat.Server;

/// <summary>Control metadata only: no URLs, credentials, media bytes, downloads or playback proxy.</summary>
internal sealed class ScreenRelay(ServerOptions options, ChatHub hub)
{
    private readonly object _gate = new();
    // State belongs to the room object, so a recycled channel starts a new lifetime without leaking entries.
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<ChannelRoom, State> _states = new();
    private sealed class State
    {
        public string OwnerId = "", OwnerName = "", Bvid = "";
        public long Version, PositionMs, AnchorTick, LiveRoomId;
        public int Page = 1;
        public bool Playing;
        public JsonValue Placement = JsonValue.Null;
        public bool Exists => OwnerId.Length > 0;
        public long Position(long tick) => LiveRoomId > 0 ? 0 : Math.Min(86400000, PositionMs + (Playing ? Math.Max(0, tick-AnchorTick) : 0));
        public JsonValue Snapshot(string channel, long tick) => JsonValue.Object(
            ("channel",channel),("exists",Exists),("ownerId",OwnerId),("ownerName",OwnerName),("version",Version),
            ("serverTimeMs",DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()),("positionMs",Position(tick)),
            ("liveRoomId",LiveRoomId),("isPlaying",Playing),("bvid",Bvid),("page",Page),("placement",Placement));
        public void Clear() { OwnerId=""; OwnerName=""; Bvid=""; LiveRoomId=0; Page=1; Playing=false; PositionMs=0; Placement=JsonValue.Null; }
    }
    public bool Handle(ClientSession session, JsonValue p)
    {
        lock (_gate)
        {
            void Error(string code,string message) => session.ReplyError(p,code,message);
            if(session.Nick is null) { Error("not_registered","Send HELLO first"); return true; }
            if(!Validation.TryChannel(p.GetString("channel"),out string channel,out string error)) { Error("bad_channel",error); return true; }
            if(!session.Channels.ContainsKey(channel) || !hub.TryGet(channel,out ChannelRoom room) || !room.Contains(session.Id))
            { Error("not_in_channel","Join the screen channel first"); return true; }
            string action=p.GetString("action")??"";
            string[] extra=action switch { "create"=>["placement"],"setVideo"=>["bvid","page"],"setLive"=>["roomId"],"seek"=>["positionMs"],"resize"=>["width"],"remove" or "play" or "pause" or "snapshot"=>[],_=>["!invalid"] };
            if(extra.Contains("!invalid") || p.Kind!=JsonKind.Object || p.PropertyNames.Any(k=>k!="id" && k!="channel" && k!="action" && !extra.Contains(k)))
            { Error("bad_screen","Unknown action/field; URLs and media payloads are forbidden"); return true; }
            if(!session.TryScreenBudget(TransferBudget.LineBytes(p.ToJson()))) { Error("rate_limited","Too many control messages"); return true; }
            State s=_states.GetValue(room, _ => new State());
            long tick=Environment.TickCount64;
            if(action=="snapshot") { session.ReplyOk(p,("screen",s.Snapshot(room.Name,tick))); return true; }
            if(action=="create" ? s.Exists : !s.Exists) { Error(action=="create"?"screen_exists":"screen_missing","Screen state does not allow this action"); return true; }
            if(action!="create" && s.OwnerId!=session.SessionId) { Error("not_screen_owner","Only the creating connection controls this screen"); return true; }
            JsonValue placement=p["placement"];
            if(action=="create" && !ValidPlacement(placement)) { Error("bad_screen","Invalid placement: XYZ ±100000, yaw ±360, width 0.1..100"); return true; }
            double? width=p["width"].AsDouble(); // AsDouble rejects nonnumeric and nonfinite JSON numbers.
            if(action=="resize" && (width is null || !double.IsFinite(width.Value) || width<0.1 || width>100))
            { Error("bad_screen","Width must be a finite number 0.1..100 world units"); return true; }
            string bvid=p.GetString("bvid")??"";
            long? page=p.GetInt64("page"), position=p.GetInt64("positionMs"), roomId=p.GetInt64("roomId");
            if(action=="setVideo" && (!Regex.IsMatch(bvid,"\\ABV[0-9A-Za-z]{10}\\z",RegexOptions.CultureInvariant) || page is null or <1 or >1000))
            { Error("bad_screen","Expected BVID (BV + 10 alphanumerics), page 1..1000"); return true; }
            if(action=="setLive" && roomId is null or <1 or >999999999999) { Error("bad_screen","Room ID must be an integer 1..999999999999"); return true; }
            if(action=="seek" && s.LiveRoomId>0) { Error("screen_live_seek","Live streams cannot seek; use pause/play to stop watching or return to live"); return true; }
            if(action=="seek" && position is null or <0 or >86400000) { Error("bad_screen","Position must be integer milliseconds 0..86400000"); return true; }
            if((action=="play" || action=="seek") && s.Bvid.Length==0 && s.LiveRoomId==0) { Error("screen_no_video","Set a video or live room first"); return true; }
            // Construct a candidate first: rejected/oversized operations must never change authoritative state.
            State next=new() {OwnerId=s.OwnerId,OwnerName=s.OwnerName,Bvid=s.Bvid,LiveRoomId=s.LiveRoomId,Page=s.Page,Version=s.Version+1,
                PositionMs=s.Position(tick),AnchorTick=tick,Playing=s.Playing,Placement=s.Placement};
            switch(action)
            {
                case "create": next.OwnerId=session.SessionId; next.OwnerName=session.Nick; next.Placement=placement; break;
                case "resize": next.Placement=JsonValue.Object(("x",s.Placement["x"]),("y",s.Placement["y"]),("z",s.Placement["z"]),("yaw",s.Placement["yaw"]),("width",JsonValue.Of(width!.Value))); break;
                case "remove": next.Clear(); break;
                case "setLive": next.LiveRoomId=roomId!.Value; next.Bvid=""; next.Page=1; next.PositionMs=0; next.Playing=true; break;
                case "setVideo": next.LiveRoomId=0; next.Bvid=bvid; next.Page=(int)page!.Value; next.PositionMs=0; next.Playing=false; break;
                case "play": next.Playing=true; break;
                case "pause": next.Playing=false; break;
                case "seek": next.PositionMs=position!.Value; break;
            }
            JsonValue snapshot=next.Snapshot(room.Name,tick);
            string line=Wire.Serialize("SCREENMSG",snapshot);
            long id=p.GetInt64("id")??0;
            if(TransferBudget.LineBytes(line)>options.MaxLineBytes || TransferBudget.LineBytes(Wire.Serialize("OK",JsonValue.Object(("id",id),("screen",snapshot))))>options.MaxLineBytes)
            { Error("screen_too_large","Screen response exceeds configured line limit"); return true; }
            _states.Remove(room); _states.Add(room,next);
            room.Broadcast(line,null);
            session.ReplyOk(p,("screen",snapshot));
            return true;
        }
    }
    public void Leave(ClientSession session,ChannelRoom room)
    {
        lock(_gate)
        {
            if(!_states.TryGetValue(room,out State? s) || s.OwnerId!=session.SessionId) return;
            s.Clear(); s.Version++;
            room.Broadcast(Wire.Serialize("SCREENMSG",s.Snapshot(room.Name,Environment.TickCount64)),session.Id);
        }
    }
    private static bool ValidPlacement(JsonValue p)
    {
        string[] keys=["x","y","z","yaw","width"];
        if(p.Kind!=JsonKind.Object || p.PropertyNames.Any(k=>!keys.Contains(k))) return false;
        foreach(string key in keys)
        {
            double? n=p[key].AsDouble();
            if(!n.HasValue) return false;
            if(key=="width" ? n<0.1 || n>100 : Math.Abs(n.Value)>(key=="yaw"?360:100000)) return false;
        }
        return true;
    }
}
