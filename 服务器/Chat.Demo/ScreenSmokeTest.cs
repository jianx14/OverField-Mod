using System;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Chat.Client;
using Chat.Protocol;

namespace Chat.Demo
{
    internal static class ScreenSmokeTest
    {
        public static async Task<int> RunAsync(string host,int port)
        {
            var c=new Checker(); string tag=Guid.NewGuid().ToString("N").Substring(0,8), channel="screen-"+tag;
            using(var owner=new ChatClient()) using(var peer=new ChatClient()) using(var outsider=new ChatClient())
            try
            {
                await owner.ConnectAsync(host,port,"screenhost-"+tag); await owner.JoinAsync(channel);
                await peer.ConnectAsync(host,port,"screenpeer-"+tag); await peer.JoinAsync(channel);
                await outsider.ConnectAsync(host,port,"screenout-"+tag);
                var inbox=new AsyncInbox<ScreenSnapshot>(); peer.ScreenChanged+=inbox.Add;
                var placement=new ScreenPlacement(1.25,-2.5,3,45.5,4.5);
                c.Check(!(await peer.RequestScreenSnapshotAsync(channel)).Exists,"empty channel snapshot");
                var created=await owner.CreateScreenAsync(channel,placement);
                c.Check(created.Exists && created.Version==1 && created.OwnerId==owner.SessionId && created.Placement?.X==1.25,"creation stamps owner/version and fractional placement");
                c.Check((await inbox.ReadAsync(TimeSpan.FromSeconds(2)))?.Version==created.Version,"peer receives authoritative full event");
                await Error(c,()=>peer.CreateScreenAsync(channel,placement),"screen_exists","one screen per channel");
                await Error(c,()=>peer.SetScreenVideoAsync(channel,"BV1xx411c7mD"),"not_screen_owner","peer cannot select video");
                await Error(c,()=>peer.RemoveScreenAsync(channel),"not_screen_owner","peer cannot remove");
                await Error(c,()=>peer.PlayScreenAsync(channel),"not_screen_owner","peer cannot play");
                await Error(c,()=>peer.PauseScreenAsync(channel),"not_screen_owner","peer cannot pause");
                await Error(c,()=>peer.SeekScreenAsync(channel,50),"not_screen_owner","peer cannot seek");
                await Error(c,()=>outsider.RequestScreenSnapshotAsync(channel),"not_in_channel","outsider cannot inspect");
                await Error(c,()=>owner.PlayScreenAsync(channel),"screen_no_video","play requires video");
                await Error(c,()=>owner.SetScreenVideoAsync(channel,"https://bilibili.com/video/BV1xx411c7mD"),"bad_screen","URL refused as BVID");
                await Error(c,()=>owner.SetScreenVideoAsync(channel,"BV1xx411c7mD",0),"bad_screen","page lower bound");
                await Error(c,()=>owner.SetScreenVideoAsync(channel,"BV1xx411c7mD",1001),"bad_screen","page upper bound");
                var video=await owner.SetScreenVideoAsync(channel,"BV1xx411c7mD",2);
                c.Check(video.Version==2 && video.Bvid=="BV1xx411c7mD" && video.Page==2 && !video.IsPlaying && video.PositionMs==0,"setVideo resets timeline; rejects do not increment version");
                await Error(c,()=>owner.SeekScreenAsync(channel,-1),"bad_screen","negative seek rejected");
                await Error(c,()=>owner.SeekScreenAsync(channel,long.MaxValue),"bad_screen","huge seek rejected");
                var seek=await owner.SeekScreenAsync(channel,12345); c.Check(seek.PositionMs==12345 && !seek.IsPlaying,"paused seek is exact");
                var play=await owner.PlayScreenAsync(channel); await Task.Delay(180);
                var moving=await peer.RequestScreenSnapshotAsync(channel);
                c.Check(moving.Version==play.Version && moving.IsPlaying && moving.PositionMs>=12450 && moving.PositionMs<16000,"snapshot advances playback using server clock without incrementing version");
                await outsider.JoinAsync(channel);
                var late=await outsider.RequestScreenSnapshotAsync(channel);
                c.Check(late.Bvid==video.Bvid && late.Page==2 && late.Version==play.Version && late.PositionMs>=moving.PositionMs,"late join gets complete advancing snapshot");
                var paused=await owner.PauseScreenAsync(channel); await Task.Delay(80);
                c.Check((await peer.RequestScreenSnapshotAsync(channel)).PositionMs==paused.PositionMs,"pause freezes authoritative position");
                var reset=await owner.SetScreenVideoAsync(channel,"BV1xx411c7mD"); c.Check(reset.PositionMs==0 && reset.Page==1 && !reset.IsPlaying,"new selection resets playback");
                await Error(c,()=>peer.SetScreenLiveAsync(channel,1),"not_screen_owner","peer cannot select live room");
                await Error(c,()=>outsider.SetScreenLiveAsync("unjoined-"+tag,1),"not_in_channel","outsider cannot select live room");
                await Error(c,()=>owner.SetScreenLiveAsync(channel,0),"bad_screen","room ID zero rejected");
                await Error(c,()=>owner.SetScreenLiveAsync(channel,-1),"bad_screen","negative room ID rejected");
                await Error(c,()=>owner.SetScreenLiveAsync(channel,1000000000000),"bad_screen","room ID above maximum rejected");
                await Error(c,()=>owner.SetScreenLiveAsync(channel,long.MaxValue),"bad_screen","overflow-scale room ID rejected");
                c.Check((await peer.RequestScreenSnapshotAsync(channel)).Version==reset.Version,"invalid live requests preserve video and version");
                await outsider.LeaveAsync(channel);
                var live=await owner.SetScreenLiveAsync(channel,1);
                c.Check(live.LiveRoomId==1 && live.Bvid=="" && live.Page==1 && live.PositionMs==0 && live.IsPlaying && live.Version==reset.Version+1,"video to live clears BV/page/timeline and starts playing");
                await Task.Delay(180);
                await outsider.JoinAsync(channel);
                var liveLate=await outsider.RequestScreenSnapshotAsync(channel);
                c.Check(liveLate.LiveRoomId==1 && liveLate.IsPlaying && liveLate.PositionMs==0 && liveLate.Version==live.Version,"late observer receives complete live snapshot with zero position");
                await Error(c,()=>owner.SeekScreenAsync(channel,123),"screen_live_seek","live seek explicitly rejected");
                c.Check((await peer.RequestScreenSnapshotAsync(channel)).Version==live.Version,"rejected live seek preserves version");
                var livePause=await owner.PauseScreenAsync(channel); await Task.Delay(80);
                c.Check(!livePause.IsPlaying && livePause.LiveRoomId==1 && (await peer.RequestScreenSnapshotAsync(channel)).PositionMs==0,"live pause stops shared watching at zero");
                var livePlay=await owner.PlayScreenAsync(channel);
                c.Check(livePlay.IsPlaying && livePlay.LiveRoomId==1 && livePlay.PositionMs==0,"live play returns to live at zero");
                var maxLive=await owner.SetScreenLiveAsync(channel,999999999999);
                c.Check(maxLive.LiveRoomId==999999999999 && maxLive.IsPlaying,"maximum room ID accepted");
                var backVideo=await owner.SetScreenVideoAsync(channel,"BV1xx411c7mD",3);
                c.Check(backVideo.LiveRoomId==0 && backVideo.Page==3 && backVideo.PositionMs==0 && !backVideo.IsPlaying,"live to video clears room and resets timeline");
                c.Check((await owner.SeekScreenAsync(channel,50)).PositionMs==50,"seek works again after returning to video");
                await ResizeChecks(c,host,port,tag);
                await RawChecks(c,host,port,channel,tag);
                var removed=await owner.RemoveScreenAsync(channel); c.Check(!removed.Exists && removed.Version>reset.Version,"remove produces versioned tombstone");
                await Error(c,()=>owner.CreateScreenAsync(channel,new ScreenPlacement(100001,0,0,0,1)),"bad_screen","coordinate upper bound");
                await Error(c,()=>owner.CreateScreenAsync(channel,new ScreenPlacement(0,0,0,361,1)),"bad_screen","yaw bound");
                await Error(c,()=>owner.CreateScreenAsync(channel,new ScreenPlacement(0,0,0,0,0)),"bad_screen","width bound");
                var recreated=await owner.CreateScreenAsync(channel,placement); c.Check(recreated.Version>removed.Version,"recreate retains monotonic version");
                await owner.SetScreenLiveAsync(channel,123);
                await owner.LeaveAsync(channel);
                var gone=await peer.RequestScreenSnapshotAsync(channel); c.Check(!gone.Exists && gone.LiveRoomId==0 && !gone.IsPlaying && gone.Version>recreated.Version,"live owner channel leave clears room and screen");
                await peer.CreateScreenAsync(channel,placement);
                var taken=await peer.SetScreenLiveAsync(channel,456); await peer.QuitAsync("screen smoke");
                ScreenSnapshot disconnected=await outsider.RequestScreenSnapshotAsync(channel);
                for(int i=0;i<20 && disconnected.Exists;i++) { await Task.Delay(20); disconnected=await outsider.RequestScreenSnapshotAsync(channel); }
                c.Check(!disconnected.Exists && disconnected.LiveRoomId==0 && disconnected.Version>taken.Version,"live owner disconnect removes screen and room");
                await owner.JoinAsync(channel);
                var isolated=await owner.CreateScreenAsync("general",placement);
                c.Check(isolated.Exists && !(await owner.RequestScreenSnapshotAsync(channel)).Exists,"channel screen isolation");
                await owner.RemoveScreenAsync("general");
            }
            catch(Exception ex) { c.Check(false,"unexpected exception: "+ex); }
            return c.Report();
        }
        private static async Task ResizeChecks(Checker c,string host,int port,string tag)
        {
            string channel="size-"+tag;
            using(var owner=new ChatClient()) using(var peer=new ChatClient()) using(var late=new ChatClient())
            {
                await owner.ConnectAsync(host,port,"sizehost-"+tag); await owner.JoinAsync(channel);
                await peer.ConnectAsync(host,port,"sizepeer-"+tag); await peer.JoinAsync(channel);
                var placement=new ScreenPlacement(1.25,-2.5,3.75,45.5,4.5);
                var before=await owner.CreateScreenAsync(channel,placement);
                var inbox=new AsyncInbox<ScreenSnapshot>(); peer.ScreenChanged+=inbox.Add;
                var resized=await owner.ResizeScreenAsync(channel,8.25);
                c.Check(ResizePreserved(before,resized,8.25),"owner resize preserves identity, XYZ/yaw and empty playback state");
                var broadcast=await inbox.ReadAsync(TimeSpan.FromSeconds(2));
                c.Check(broadcast?.Version==resized.Version && broadcast.Placement?.Width==8.25,"resize broadcasts authoritative width to channel peer");
                await Error(c,()=>peer.ResizeScreenAsync(channel,9),"not_screen_owner","visitor cannot resize");
                c.Check((await owner.RequestScreenSnapshotAsync(channel)).Version==resized.Version,"visitor resize rejection does not change version");
                await owner.SetScreenVideoAsync(channel,"BV1xx411c7mD",3);
                before=await owner.SeekScreenAsync(channel,12345);
                resized=await owner.ResizeScreenAsync(channel,0.1);
                c.Check(ResizePreserved(before,resized,0.1),"paused VOD resize accepts lower bound and preserves exact position/page");
                before=await owner.PlayScreenAsync(channel); await Task.Delay(180);
                resized=await owner.ResizeScreenAsync(channel,100);
                c.Check(ResizePreserved(before,resized,100) && resized.PositionMs>=12450,"playing VOD resize accepts upper bound and allows natural time progression");
                await late.ConnectAsync(host,port,"sizelate-"+tag); await late.JoinAsync(channel);
                var snapshot=await late.RequestScreenSnapshotAsync(channel);
                c.Check(snapshot.Version==resized.Version && snapshot.Placement?.Width==100 && snapshot.Placement.X==placement.X && snapshot.Placement.Y==placement.Y && snapshot.Placement.Z==placement.Z && snapshot.Placement.Yaw==placement.Yaw && snapshot.OwnerId==resized.OwnerId && snapshot.Bvid==resized.Bvid && snapshot.Page==3 && snapshot.IsPlaying && snapshot.PositionMs>=resized.PositionMs,"late TCP join receives resized placement and continuing VOD snapshot");
                before=await owner.SetScreenLiveAsync(channel,123);
                resized=await owner.ResizeScreenAsync(channel,6.125);
                c.Check(ResizePreserved(before,resized,6.125),"playing live resize preserves room, playback and zero position");
                before=await owner.PauseScreenAsync(channel);
                resized=await owner.ResizeScreenAsync(channel,7);
                c.Check(ResizePreserved(before,resized,7),"paused live resize preserves room, pause and zero position");
            }
        }
        private static bool ResizePreserved(ScreenSnapshot before,ScreenSnapshot after,double width)
        {
            return after.Exists && after.Channel==before.Channel && after.OwnerId==before.OwnerId && after.OwnerName==before.OwnerName && after.Version==before.Version+1
                && after.Placement?.Width==width && after.Placement.X==before.Placement?.X && after.Placement.Y==before.Placement.Y && after.Placement.Z==before.Placement.Z && after.Placement.Yaw==before.Placement.Yaw
                && after.Bvid==before.Bvid && after.Page==before.Page && after.LiveRoomId==before.LiveRoomId && after.IsPlaying==before.IsPlaying
                && (before.IsPlaying && before.LiveRoomId==0 ? after.PositionMs>=before.PositionMs && after.PositionMs-before.PositionMs<=Math.Max(0,after.ServerTimeMs-before.ServerTimeMs)+1000 : after.PositionMs==before.PositionMs);
        }
        private static async Task Error(Checker c,Func<Task> action,string expected,string label)
        { await Task.Delay(125); string actual="none"; try { await action(); } catch(ChatException ex) { actual=ex.Code; } c.Check(actual==expected,label+" ("+actual+")"); }
        private static async Task RawChecks(Checker c,string host,int port,string channel,string tag)
        {
            using(var tcp=new TcpClient())
            {
                await tcp.ConnectAsync(host,port); var stream=tcp.GetStream(); var reader=new LineReader(stream);
                await reader.ReadLineAsync(CancellationToken.None);
                await Raw(stream,reader,"HELLO",JsonValue.Object(("id",1),("nick","screenraw-"+tag)));
                await Raw(stream,reader,"JOIN",JsonValue.Object(("id",2),("channel",channel)));
                var bad=await Raw(stream,reader,"SCREEN",JsonValue.Object(("id",3),("channel",channel),("action","snapshot"),("url","https://evil.invalid")));
                c.Check(bad.GetString("code")=="bad_screen","raw URL field rejected even on snapshot");
                var forged=await Raw(stream,reader,"SCREEN",JsonValue.Object(("id",4),("channel",channel),("action","play"),("ownerId","forged"),("version",999)));
                c.Check(forged.GetString("code")=="bad_screen","raw forged authority/version rejected");
                string empty="raw-"+tag; await Raw(stream,reader,"JOIN",JsonValue.Object(("id",5),("channel",empty)));
                JsonValue shape=JsonValue.Object(("x",JsonValue.Parse("1e999")),("y",0),("z",0),("yaw",0),("width",1));
                bad=await Raw(stream,reader,"SCREEN",JsonValue.Object(("id",6),("channel",empty),("action","create"),("placement",shape)));
                c.Check(bad.GetString("code")=="bad_screen","raw nonfinite coordinate rejected");
                shape=JsonValue.Object(("x",0),("y",0),("z",0),("yaw",0),("width",1),("url","x"));
                bad=await Raw(stream,reader,"SCREEN",JsonValue.Object(("id",7),("channel",empty),("action","create"),("placement",shape)));
                c.Check(bad.GetString("code")=="bad_screen","nested unexpected media field rejected");
                shape=JsonValue.Object(("x",0),("y",0),("z",0),("yaw",0),("width",1));
                await Raw(stream,reader,"SCREEN",JsonValue.Object(("id",8),("channel",empty),("action","create"),("placement",shape)));
                JsonValue[] invalidRooms={JsonValue.Null,JsonValue.Of("123"),JsonValue.Of("https://live.bilibili.com/123"),JsonValue.Of(1.5),JsonValue.Of(true),JsonValue.Parse("9223372036854775808")};
                int requestId=9;
                foreach(var room in invalidRooms)
                {
                    await Task.Delay(125);
                    bad=await Raw(stream,reader,"SCREEN",JsonValue.Object(("id",requestId++),("channel",empty),("action","setLive"),("roomId",room)));
                    c.Check(bad.GetString("code")=="bad_screen","raw invalid live room type/value rejected: "+room.ToJson());
                }
                await Task.Delay(125);
                bad=await Raw(stream,reader,"SCREEN",JsonValue.Object(("id",requestId++),("channel",empty),("action","setLive")));
                c.Check(bad.GetString("code")=="bad_screen","raw missing room ID rejected");
                foreach(string field in new[]{"url","media","bvid","page","liveRoomId"})
                {
                    await Task.Delay(125);
                    bad=await Raw(stream,reader,"SCREEN",JsonValue.Object(("id",requestId++),("channel",empty),("action","setLive"),("roomId",123),(field,"forbidden")));
                    c.Check(bad.GetString("code")=="bad_screen","setLive rejects extra field "+field);
                }
                var unchanged=await Raw(stream,reader,"SCREEN",JsonValue.Object(("id",requestId++),("channel",empty),("action","snapshot")));
                c.Check(unchanged["screen"].GetInt64("version")==1 && unchanged["screen"].GetInt64("liveRoomId")==0,"raw rejected live payloads leave candidate uncommitted");
                JsonValue[] invalidWidths={JsonValue.Null,JsonValue.Of("5"),JsonValue.Of(true),JsonValue.Object(),JsonValue.Of(0.099),JsonValue.Of(100.001),JsonValue.Parse("1e999"),JsonValue.Parse("-1e999")};
                foreach(var width in invalidWidths)
                {
                    await Task.Delay(125);
                    bad=await Raw(stream,reader,"SCREEN",JsonValue.Object(("id",requestId++),("channel",empty),("action","resize"),("width",width)));
                    c.Check(bad.GetString("code")=="bad_screen","resize rejects invalid width: "+width.ToJson());
                }
                await Task.Delay(125);
                bad=await Raw(stream,reader,"SCREEN",JsonValue.Object(("id",requestId++),("channel",empty),("action","resize")));
                c.Check(bad.GetString("code")=="bad_screen","resize rejects missing width");
                foreach(string field in new[]{"placement","x","yaw","url","bvid","roomId","version"})
                {
                    await Task.Delay(125);
                    bad=await Raw(stream,reader,"SCREEN",JsonValue.Object(("id",requestId++),("channel",empty),("action","resize"),("width",5),(field,"forbidden")));
                    c.Check(bad.GetString("code")=="bad_screen","resize rejects extra field "+field);
                }
                unchanged=await Raw(stream,reader,"SCREEN",JsonValue.Object(("id",requestId++),("channel",empty),("action","snapshot")));
                c.Check(unchanged["screen"].GetInt64("version")==1 && unchanged["screen"]["placement"]["width"].AsDouble()==1 && unchanged["screen"].GetString("bvid")=="" && unchanged["screen"].GetInt64("liveRoomId")==0,"all rejected resize requests preserve version, width and media state");
                // Write a real burst before awaiting replies; sequential round trips cannot
                // exceed the rate limit on a higher-latency public tunnel.
                var burst=new StringBuilder();
                for(int i=0;i<24;i++)
                    burst.Append(Wire.Serialize("SCREEN",JsonValue.Object(("id",100+i),("channel",empty),("action","snapshot")))).Append('\n');
                byte[] requests=Encoding.UTF8.GetBytes(burst.ToString());
                await stream.WriteAsync(requests,0,requests.Length);
                int throttled=0;
                using(var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(10)))
                for(int received=0;received<24;)
                {
                    string? line=await reader.ReadLineAsync(timeout.Token);
                    if(line==null) throw new Exception("raw closed during burst");
                    if(!Wire.TryParse(line,out string command,out JsonValue result,out _) || (command!="OK" && command!="ERR")) continue;
                    long id=result.GetInt64("id") ?? -1;
                    if(id<100 || id>=124) continue;
                    received++;
                    if(result.GetString("code")=="rate_limited") throttled++;
                }
                c.Check(throttled>0,"snapshot burst is rate limited per connection");
            }
        }
        private static async Task<JsonValue> Raw(NetworkStream stream,LineReader reader,string op,JsonValue p)
        {
            byte[] bytes=Encoding.UTF8.GetBytes(Wire.Serialize(op,p)+"\n"); await stream.WriteAsync(bytes,0,bytes.Length);
            using(var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(3)))
            while(true)
            {
                string? line=await reader.ReadLineAsync(timeout.Token); if(line==null) throw new Exception("raw closed");
                if(Wire.TryParse(line,out string command,out JsonValue reply,out _) && (command=="OK" || command=="ERR") && reply.GetInt64("id")==p.GetInt64("id")) return reply;
            }
        }
    }
}
