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
    /// <summary>屏幕世界位置；坐标 ±100000，Yaw ±360，Width 0.1..100。</summary>
    public sealed class ScreenPlacement
    {
        public double X { get; } public double Y { get; } public double Z { get; }
        public double Yaw { get; } public double Width { get; }
        public ScreenPlacement(double x, double y, double z, double yaw, double width)
        { X=x; Y=y; Z=z; Yaw=yaw; Width=width; }
        internal JsonValue ToJson() => JsonValue.Object(("x",JsonValue.Of(X)),("y",JsonValue.Of(Y)),("z",JsonValue.Of(Z)),("yaw",JsonValue.Of(Yaw)),("width",JsonValue.Of(Width)));
        internal static ScreenPlacement Read(JsonValue p) => new ScreenPlacement(p["x"].AsDouble() ?? 0,p["y"].AsDouble() ?? 0,p["z"].AsDouble() ?? 0,p["yaw"].AsDouble() ?? 0,p["width"].AsDouble() ?? 1);
    }
    /// <summary>服务器权威完整快照。视频位置为 ServerTimeMs 时的毫秒数；视频播放时按经过时间推算。直播位置始终为零。Version 在频道生命周期内递增。</summary>
    public sealed class ScreenSnapshot
    {
        public string Channel { get; } public bool Exists { get; }
        public string OwnerId { get; } public string OwnerName { get; }
        public long Version { get; } public long ServerTimeMs { get; } public long PositionMs { get; }
        public bool IsPlaying { get; } public string Bvid { get; } public int Page { get; }
        /// <summary>B站直播房间号；0 表示未选直播，兼容缺少此字段的旧服务器。</summary>
        public long LiveRoomId { get; }
        public ScreenPlacement? Placement { get; }
        internal ScreenSnapshot(JsonValue p)
        {
            Channel=p.GetString("channel")??""; Exists=p.GetBoolean("exists")??false;
            OwnerId=p.GetString("ownerId")??""; OwnerName=p.GetString("ownerName")??"";
            Version=p.GetInt64("version")??0; ServerTimeMs=p.GetInt64("serverTimeMs")??0;
            PositionMs=p.GetInt64("positionMs")??0; IsPlaying=p.GetBoolean("isPlaying")??false;
            Bvid=p.GetString("bvid")??""; Page=(int)(p.GetInt64("page")??1);
            LiveRoomId=p.GetInt64("liveRoomId")??0;
            Placement=Exists ? ScreenPlacement.Read(p["placement"]) : null;
        }
    }
    public sealed partial class ChatClient
    {
        /// <summary>频道屏幕更改（包括自己成功提交的控制），在接收线程回调；游戏 UI 需切换主线程。按 Version 忽略旧状态。</summary>
        public event Action<ScreenSnapshot>? ScreenChanged;
        public Task<ScreenSnapshot> CreateScreenAsync(string channel, ScreenPlacement placement, CancellationToken token=default(CancellationToken))
        {
            if (placement == null) throw new ArgumentNullException(nameof(placement));
            return ScreenRequestAsync(channel,"create",new List<(string,JsonValue)>{("placement",placement.ToJson())},token);
        }
        /// <summary>仅房主可调整宽度（有限 double，0.1..100 世界单位）；保留位置、朝向与播放状态。</summary>
        public Task<ScreenSnapshot> ResizeScreenAsync(string channel,double width,CancellationToken token=default(CancellationToken)) => ScreenRequestAsync(channel,"resize",new List<(string,JsonValue)>{("width",JsonValue.Of(width))},token);
        public Task<ScreenSnapshot> RemoveScreenAsync(string channel,CancellationToken token=default(CancellationToken)) => ScreenRequestAsync(channel,"remove",null,token);
        public Task<ScreenSnapshot> SetScreenVideoAsync(string channel,string bvid,int page=1,CancellationToken token=default(CancellationToken)) => ScreenRequestAsync(channel,"setVideo",new List<(string,JsonValue)>{("bvid",bvid),("page",page)},token);
        /// <summary>选择 B站直播房间（1..999999999999）并开始共看；仅屏幕房主可调用。</summary>
        public Task<ScreenSnapshot> SetScreenLiveAsync(string channel,long roomId,CancellationToken token=default(CancellationToken)) => ScreenRequestAsync(channel,"setLive",new List<(string,JsonValue)>{("roomId",roomId)},token);
        public Task<ScreenSnapshot> PlayScreenAsync(string channel,CancellationToken token=default(CancellationToken)) => ScreenRequestAsync(channel,"play",null,token);
        public Task<ScreenSnapshot> PauseScreenAsync(string channel,CancellationToken token=default(CancellationToken)) => ScreenRequestAsync(channel,"pause",null,token);
        public Task<ScreenSnapshot> SeekScreenAsync(string channel,long positionMs,CancellationToken token=default(CancellationToken)) => ScreenRequestAsync(channel,"seek",new List<(string,JsonValue)>{("positionMs",positionMs)},token);
        public Task<ScreenSnapshot> RequestScreenSnapshotAsync(string channel,CancellationToken token=default(CancellationToken)) => ScreenRequestAsync(channel,"snapshot",null,token);
        private async Task<ScreenSnapshot> ScreenRequestAsync(string channel,string action,List<(string,JsonValue)>? extra,CancellationToken token)
        {
            var fields=new List<(string,JsonValue)>{("channel",channel),("action",action)};
            if(extra!=null) fields.AddRange(extra);
            JsonValue reply=await RequestAsync("SCREEN",fields,token).ConfigureAwait(false);
            return new ScreenSnapshot(reply["screen"]);
        }
        private void HandleScreenLine(JsonValue p) => Raise(ScreenChanged,new ScreenSnapshot(p));
    }
}
