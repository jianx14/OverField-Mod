using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Chat.Client;
using Chat.Protocol;
namespace Chat.Demo
{
    internal static class ArcadeSmokeTest
    {
        public static async Task<int> RunAsync(string host,int port)
        {
            var c=new Checker(); string tag=Guid.NewGuid().ToString("N").Substring(0,8), channel="arcade-"+tag;
            var clients=new List<ChatClient>();
            try
            {
                for(int i=0;i<17;i++) { var client=new ChatClient(); clients.Add(client); await client.ConnectAsync(host,port,"a"+i+tag); await client.JoinAsync(channel); }
                var owner=clients[0]; var peer=clients[1]; var outsider=new ChatClient(); clients.Add(outsider);
                await outsider.ConnectAsync(host,port,"out"+tag);
                c.Check(!(await owner.ArcadeAsync(channel,"snapshot")).Exists,"empty channel snapshot");
                await Error(c,()=>outsider.ArcadeAsync(channel,"snapshot"),"not_in_channel");
                var inbox=new AsyncInbox<ArcadeSnapshot>(); peer.ArcadeChanged+=inbox.Add;
                var lobby=await owner.ArcadeAsync(channel,"create");
                c.Check(lobby.Phase=="lobby" && lobby.HostId==owner.SessionId,"create binds connection authority");
                c.Check((await inbox.ReadAsync(TimeSpan.FromSeconds(2)))?.MatchId==lobby.MatchId,"channel observer gets full event");
                await Error(c,()=>peer.ArcadeAsync(channel,"create"),"arcade_exists");
                await Error(c,()=>owner.ArcadeAsync(channel,"start",lobby.MatchId),"arcade_need_players");
                await Error(c,()=>peer.ArcadeAsync(channel,"join","old"),"stale_arcade");
                c.Check((await owner.ArcadeAsync(channel,"snapshot")).Players.Count==1,"stale join cannot change membership");
                await peer.ArcadeAsync(channel,"join"); // Legacy absent matchId remains supported.
                var beacon=new ArcadeBeacon { Scene="City_测试", OwnerId=9223372036854775807, Placed=true, X=1.25, Y=-2.5, Z=3.75, Yaw=270.5 };
                await Error(c,()=>outsider.SetArcadeBeaconAsync(channel,lobby.MatchId,beacon),"not_in_channel");
                await Error(c,()=>peer.SetArcadeBeaconAsync(channel,lobby.MatchId,beacon),"not_arcade_host");
                await Error(c,()=>owner.SetArcadeBeaconAsync(channel,"old",beacon),"stale_arcade");
                await RawBeaconChecks(c,host,port,tag);
                var published=await owner.SetArcadeBeaconAsync(channel,lobby.MatchId,beacon);
                c.Check(SameBeacon(published.Beacon,beacon) && published.Version==lobby.Version+2,"beacon reply preserves complete metadata and increments version");
                ArcadeSnapshot? sync;
                do { sync=await inbox.ReadAsync(TimeSpan.FromSeconds(2)); } while(sync!=null && sync.Type!="beacon");
                c.Check(sync!=null && SameBeacon(sync.Beacon,beacon),"beacon event synchronizes channel observer");
                c.Check(SameBeacon((await clients[16].ArcadeAsync(channel,"snapshot")).Beacon,beacon),"late observer snapshot includes beacon");
                beacon.Placed=false;
                c.Check(!(await owner.SetArcadeBeaconAsync(channel,lobby.MatchId,beacon)).Beacon!.Placed,"host can synchronize unplaced state");
                beacon.Placed=true; await owner.SetArcadeBeaconAsync(channel,lobby.MatchId,beacon);
                await Error(c,()=>peer.ArcadeAsync(channel,"start",lobby.MatchId),"not_arcade_host");
                await Error(c,()=>peer.ArcadeAsync(channel,"fall","old"),"stale_arcade");
                for(int i=2;i<16;i++) await clients[i].ArcadeAsync(channel,"join");
                c.Check((await owner.ArcadeAsync(channel,"snapshot")).Players.Count==16,"16 players accepted");
                await Error(c,()=>clients[16].ArcadeAsync(channel,"join"),"arcade_full");
                var running=await owner.ArcadeAsync(channel,"start",lobby.MatchId);
                c.Check(running.Phase=="running" && running.Seed>0 && running.StartAtMs-running.ServerNowMs==3000,"server seed and countdown");
                c.Check(running.Beacon==null,"start clears lobby beacon");
                await Error(c,()=>owner.SetArcadeBeaconAsync(channel,lobby.MatchId,beacon),"arcade_not_lobby");
                await Error(c,()=>peer.ArcadeAsync(channel,"fall",lobby.MatchId),"arcade_not_started");
                var late=await clients[16].ArcadeAsync(channel,"join");
                c.Check(late.Players.Count==16 && late.Players.All(p=>p.Id!=clients[16].SessionId),"late join observes without entry");
                var blocks=Enumerable.Range(0,ArcadeProtocol.BlockCount).Select(s=>ArcadeProtocol.BlockAtStep(running.Seed,s)).ToArray();
                c.Check(blocks.Distinct().Count()==81 && blocks.All(i=>i>=0 && i<81),"deterministic schedule is a full permutation");
                int first=blocks[0];
                c.Check(ArcadeRules.GetBlockState(running.Seed,first,-1)==0 && ArcadeRules.GetBlockState(running.Seed,first,0)==1 && ArcadeRules.GetBlockState(running.Seed,first,1000)==2,"warning and disappearance exact boundaries");
                await Task.Delay(3100);
                await Error(c,()=>clients[16].ArcadeAsync(channel,"fall",lobby.MatchId),"not_arcade_player");
                var fallen=await clients[15].ArcadeAsync(channel,"fall",lobby.MatchId);
                var retry=await clients[15].ArcadeAsync(channel,"fall",lobby.MatchId);
                c.Check(fallen.Players.Single(p=>p.Id==clients[15].SessionId).Rank==16 && fallen.Version==retry.Version,"fall rank and idempotent retry");
                await clients[14].QuitAsync("disconnect elimination");
                var disconnected=await owner.ArcadeAsync(channel,"snapshot");
                for(int i=0;i<30 && disconnected.Players.Single(p=>p.Id==clients[14].SessionId).Alive;i++) { await Task.Delay(20); disconnected=await owner.ArcadeAsync(channel,"snapshot"); }
                c.Check(!disconnected.Players.Single(p=>p.Id==clients[14].SessionId).Alive,"disconnect eliminates player");
                for(int i=13;i>=2;i--) await clients[i].ArcadeAsync(channel,"fall",lobby.MatchId);
                var finished=await peer.ArcadeAsync(channel,"fall",lobby.MatchId);
                c.Check(finished.Phase=="podium" && finished.Ranking.Count==16 && finished.Ranking[0].Id==owner.SessionId && finished.Ranking.Select(p=>p.Rank).Distinct().Count()==16,"last survivor wins complete unique ranking");
                c.Check(finished.Beacon==null,"settlement has no beacon");
                await Error(c,()=>owner.SetArcadeBeaconAsync(channel,lobby.MatchId,beacon),"arcade_not_lobby");
                c.Check(finished.Ranking.Take(3).All(p=>p.DanceIndex>=0 && p.DanceIndex<=3),"top three server dance indices in range");
                await Error(c,()=>owner.ArcadeAsync(channel,"create"),"arcade_exists");
                await Task.Delay(10200);
                c.Check(!(await owner.ArcadeAsync(channel,"snapshot")).Exists,"podium timer releases channel");
                var second=await owner.ArcadeAsync(channel,"create"); await peer.ArcadeAsync(channel,"join");
                await owner.SetArcadeBeaconAsync(channel,second.MatchId,beacon);
                await owner.ArcadeAsync(channel,"leave",second.MatchId);
                var migrated=await peer.ArcadeAsync(channel,"snapshot");
                c.Check(migrated.HostId==peer.SessionId && migrated.Beacon==null,"lobby host departure migrates authority and clears beacon");
                await Error(c,()=>owner.SetArcadeBeaconAsync(channel,second.MatchId,beacon),"not_arcade_host");
                c.Check((await peer.SetArcadeBeaconAsync(channel,second.MatchId,beacon)).Beacon!=null,"new host can publish beacon");
                await Error(c,()=>peer.ArcadeAsync(channel,"leave",lobby.MatchId),"stale_arcade");
                await peer.ArcadeAsync(channel,"leave",second.MatchId);
                c.Check(!(await owner.ArcadeAsync(channel,"snapshot")).Exists,"empty lobby releases channel");
                var timeout=await owner.ArcadeAsync(channel,"create"); await peer.ArcadeAsync(channel,"join");
                await owner.ArcadeAsync(channel,"start",timeout.MatchId);
                await Task.Delay(ArcadeProtocol.CountdownMs+ArcadeRules.RoundDurationMs+500);
                var timed=await owner.ArcadeAsync(channel,"snapshot");
                c.Check(timed.Phase=="podium" && timed.Ranking.Count==2 && timed.Ranking[0].Id==owner.SessionId && timed.Ranking[1].Reason=="timeout","finite timeline forces deterministic settlement");
            }
            catch(Exception ex) { c.Check(false,"unexpected exception: "+ex); }
            finally { foreach(var client in clients) client.Dispose(); }
            return c.Report();
        }
        private static bool SameBeacon(ArcadeBeacon? a,ArcadeBeacon b) => a!=null && a.Scene==b.Scene && a.OwnerId==b.OwnerId && a.Placed==b.Placed && a.X==b.X && a.Y==b.Y && a.Z==b.Z && a.Yaw==b.Yaw;
        private static async Task RawBeaconChecks(Checker c,string host,int port,string tag)
        {
            string room="beacon-"+tag;
            using var tcp=new TcpClient(); await tcp.ConnectAsync(host,port);
            var stream=tcp.GetStream(); var reader=new LineReader(stream);
            await reader.ReadLineAsync(CancellationToken.None);
            int id=1;
            async Task<JsonValue> Send(string op,params (string,JsonValue)[] fields)
            {
                var all=new List<(string,JsonValue)>(fields) { ("id",id++) };
                var payload=JsonValue.Object(all.ToArray());
                byte[] bytes=Encoding.UTF8.GetBytes(Wire.Serialize(op,payload)+"\n");
                await stream.WriteAsync(bytes,0,bytes.Length);
                using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(3));
                while(true)
                {
                    string? line=await reader.ReadLineAsync(timeout.Token);
                    if(line==null) throw new InvalidOperationException("raw connection closed");
                    if(!Wire.TryParse(line,out string command,out JsonValue reply,out _)) continue;
                    if(command==Wire.CmdPing) { byte[] pong=Encoding.UTF8.GetBytes("PONG\n"); await stream.WriteAsync(pong,0,pong.Length); }
                    if((command==Wire.CmdOk || command==Wire.CmdErr) && reply.GetInt64("id")==payload.GetInt64("id")) return reply;
                }
            }
            var unauth=await Send(ArcadeProtocol.Command,("channel",room),("action","beacon"));
            c.Check(unauth.GetString("code")=="not_handshaken","unauthenticated beacon rejected");
            await Send(Wire.CmdHello,("nick","rawb-"+tag));
            await Send(Wire.CmdJoin,("channel",room));
            var create=await Send(ArcadeProtocol.Command,("channel",room),("action","create"));
            create.TryGetProperty("arcade",out JsonValue initial); string match=initial.GetString("matchId")!;
            JsonValue valid=JsonValue.Parse("{\"scene\":\"City\",\"ownerId\":42,\"placed\":true,\"x\":1.25,\"y\":-2.5,\"z\":3.75,\"yaw\":90}");
            var ok=await Send(ArcadeProtocol.Command,("channel",room),("action","beacon"),("matchId",match),("beacon",valid));
            ok.TryGetProperty("arcade",out JsonValue before);
            var invalid=new List<JsonValue> { JsonValue.Null, JsonValue.Array() };
            foreach(var bad in new (string,JsonValue)[] { ("scene",""),("scene"," bad"),("scene","bad\nscene"),("scene",new string('a',129)),
                ("ownerId",0),("ownerId",-1),("ownerId",JsonValue.Of(1.5)),("ownerId","42"),("placed","true"),
                ("x",JsonValue.Of(1000001.0)),("y",JsonValue.Of(-1000001.0)),("z",JsonValue.Parse("1e999")),
                ("yaw",JsonValue.Of(360.1)),("x","NaN") })
                invalid.Add(JsonValue.Object(valid.PropertyNames.Select(k=>(k,k==bad.Item1?bad.Item2:valid[k])).ToArray()));
            invalid.Add(JsonValue.Object(valid.PropertyNames.Where(k=>k!="z").Select(k=>(k,valid[k])).ToArray()));
            foreach(JsonValue bad in invalid)
            {
                var reply=await Send(ArcadeProtocol.Command,("channel",room),("action","beacon"),("matchId",match),("beacon",bad));
                c.Check(reply.GetString("code")=="bad_arcade_beacon","invalid beacon metadata rejected: "+bad);
            }
            var after=await Send(ArcadeProtocol.Command,("channel",room),("action","snapshot")); after.TryGetProperty("arcade",out JsonValue state);
            c.Check(state.GetInt64("version")==before.GetInt64("version") && state["beacon"].ToString()==before["beacon"].ToString(),"invalid updates preserve metadata and version");
            foreach(JsonValue badMatch in new[] { JsonValue.Null,JsonValue.Of("old"),JsonValue.Of(42) })
                c.Check((await Send(ArcadeProtocol.Command,("channel",room),("action","join"),("matchId",badMatch))).GetString("code")=="stale_arcade","supplied invalid join match rejected");
            c.Check((await Send(ArcadeProtocol.Command,("channel",room),("action","beacon"),("beacon",valid))).GetString("code")=="stale_arcade","beacon requires matchId");
            using var observer=new ChatClient(); await observer.ConnectAsync(host,port,"obsb-"+tag); await observer.JoinAsync(room);
            await observer.ArcadeAsync(room,"join",match);
            try
            {
                await observer.RequestRawAsync(ArcadeProtocol.Command,JsonValue.Object(("channel",room),("action","beacon"),
                    ("matchId",match),("hostId",initial.GetString("hostId")!),("playerId",initial.GetString("hostId")!),("beacon",valid)).ToJson());
                c.Check(false,"forged host identity rejected");
            }
            catch(ChatException ex) { c.Check(ex.Code=="not_arcade_host","forged host identity rejected"); }
            c.Check((await Send(ArcadeProtocol.Command,("channel",room),("action","beacon"),("matchId",match),("hostId",observer.SessionId),("beacon",valid))).GetString("code")==null,"payload hostId does not replace connection authority");
            var inbox=new AsyncInbox<ArcadeSnapshot>(); observer.ArcadeChanged+=inbox.Add;
            tcp.Dispose();
            ArcadeSnapshot? departed;
            do { departed=await inbox.ReadAsync(TimeSpan.FromSeconds(3)); } while(departed!=null && departed.Type!="leave");
            c.Check(departed!=null && departed.HostId==observer.SessionId && departed.Beacon==null,"TCP host disconnect transfers authority and broadcasts beacon clearing");
        }
        private static async Task Error(Checker c,Func<Task<ArcadeSnapshot>> action,string code)
        { try { await action(); c.Check(false,"expected "+code); } catch(ChatException ex) { c.Check(ex.Code==code,code); } }
    }
}
