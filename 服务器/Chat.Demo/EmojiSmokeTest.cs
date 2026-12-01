using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Chat.Client;
using Chat.Protocol;
namespace Chat.Demo
{
    internal static class EmojiSmokeTest
    {
        public static async Task<int> RunAsync(string host,int port)
        {
            var c=new Checker(); string tag=Guid.NewGuid().ToString("N").Substring(0,8),channel="emoji-"+tag;
            string hash=new string('a',64);
            using(var a=new ChatClient()) using(var b=new ChatClient()) using(var outsider=new ChatClient())
            try
            {
                await a.ConnectAsync(host,port,"ea-"+tag); await b.ConnectAsync(host,port,"eb-"+tag); await outsider.ConnectAsync(host,port,"eo-"+tag);
                await a.JoinAsync(channel); await b.JoinAsync(channel);
                var own=new AsyncInbox<EmojiMessage>(); var peer=new AsyncInbox<EmojiMessage>();
                a.EmojiReceived+=own.Add; b.EmojiReceived+=peer.Add;
                int outsiderMessages=0; outsider.EmojiReceived+=_=>Interlocked.Increment(ref outsiderMessages);
                await a.SendEmojiAsync(channel,hash,"微笑");
                var sent=await own.ReadAsync(TimeSpan.FromSeconds(3));
                var received=await peer.ReadAsync(TimeSpan.FromSeconds(3));
                c.Check(Matches(sent,channel,a.Nick,hash,"微笑"),"sender receives own EMOJIMSG with all identifier fields");
                c.Check(Matches(received,channel,a.Nick,hash,"微笑"),"peer receives EMOJIMSG without prior resource upload");
                await b.SendEmojiAsync(channel,hash,"同一标识的新名称");
                c.Check(Matches(await own.ReadAsync(TimeSpan.FromSeconds(3)),channel,b.Nick,hash,"同一标识的新名称"),"reverse broadcast uses supplied name without cached image metadata");
                c.Check(Matches(await peer.ReadAsync(TimeSpan.FromSeconds(3)),channel,b.Nick,hash,"同一标识的新名称"),"second sender receives its own broadcast");
                await Error(c,()=>outsider.SendEmojiAsync(channel,hash,"x"),"not_in_channel","nonmember send denied");
                await Error(c,()=>Raw(outsider,channel,"send",hash,"x"),"not_in_channel","raw nonmember request denied");
                foreach(string badHash in new[]{"",new string('a',63),new string('a',65),new string('A',64),new string('g',64),new string('0',63)+"\n"})
                {
                    await Error(c,()=>a.SendEmojiAsync(channel,badHash,"x"),"bad_hash","client rejects malformed hash");
                    await Error(c,()=>Raw(a,channel,"send",badHash,"x"),"bad_hash","server independently rejects malformed hash");
                }
                await Error(c,()=>Raw(a,channel,"send",JsonValue.Null,"x"),"bad_hash","server rejects null hash");
                await Error(c,()=>Raw(a,channel,"send",JsonValue.Of(42),"x"),"bad_hash","server rejects nonstring hash");
                foreach(string badName in new[]{"","   ","\t",new string('n',65),"x\n","x\0"})
                {
                    await Error(c,()=>a.SendEmojiAsync(channel,hash,badName),"bad_emoji","client rejects invalid name");
                    await Error(c,()=>Raw(a,channel,"send",hash,badName),"bad_emoji","server independently rejects invalid name");
                }
                await Error(c,()=>Raw(a,channel,"send",hash,JsonValue.Null),"bad_emoji","server rejects null name");
                await Error(c,()=>Raw(a,channel,"send",hash,JsonValue.Of(42)),"bad_emoji","server rejects nonstring name");
                await Error(c,()=>a.RequestRawAsync("EMOJI",JsonValue.Object(("channel",channel),("action","send"),("hash",hash)).ToJson()),"bad_emoji","server requires name");
                foreach(string action in new[]{"upload","get","download","SEND",""})
                    await Error(c,()=>Raw(a,channel,action,hash,"x"),"bad_emoji","unsupported action denied: "+action);
                await Error(c,()=>Raw(a,channel,"upload",hash,"x",("data","iVBORw0KGgo=")),"bad_emoji","base64 image upload denied");
                foreach(string field in new[]{"data","bytes","url","from","other"})
                    await Error(c,()=>Raw(a,channel,"send",hash,"x",(field,"payload")),"bad_emoji","extra field denied: "+field);
                await a.SendEmojiAsync(channel,new string('0',64),new string('名',64));
                c.Check((await own.ReadAsync(TimeSpan.FromSeconds(3)))?.Name.Length==64,"64 character name and unknown valid hash accepted");
                c.Check((await peer.ReadAsync(TimeSpan.FromSeconds(3)))?.Hash==new string('0',64),"unknown identifier broadcasts without fetching resource");
                await b.LeaveAsync(channel);
                await Error(c,()=>b.SendEmojiAsync(channel,hash,"x"),"not_in_channel","former member cannot send");
                await b.JoinAsync(channel);
                // Use a fresh channel to make the exact fixed-window boundary independent of validation cases.
                string rateChannel=channel+"-rate"; await a.JoinAsync(rateChannel); await b.JoinAsync(rateChannel);
                int ownRate=0,peerRate=0;
                a.EmojiReceived+=m=>{if(m.Channel==rateChannel)Interlocked.Increment(ref ownRate);};
                b.EmojiReceived+=m=>{if(m.Channel==rateChannel)Interlocked.Increment(ref peerRate);};
                DateTime started=DateTime.UtcNow;
                for(int i=0;i<240;i++) await (i%2==0?a:b).SendEmojiAsync(rateChannel,hash,"rate");
                c.Check((DateTime.UtcNow-started).TotalSeconds<60,"rate fixture fits one window");
                await Error(c,()=>a.SendEmojiAsync(rateChannel,hash,"rate"),"rate_limited","241st channel send denied");
                await Error(c,()=>b.SendEmojiAsync(rateChannel,hash,"rate"),"rate_limited","rate budget shared by both members");
                await a.PingAsync(); await b.PingAsync(); await outsider.PingAsync();
                c.Check(ownRate==240 && peerRate==240,"exactly 240 broadcasts reach both members; rejected sends do not broadcast");
                c.Check(outsiderMessages==0,"nonmember receives no emoji broadcasts");
            }
            catch(Exception e) { c.Check(false,e.ToString()); }
            return c.Report();
        }
        private static bool Matches(EmojiMessage? m,string channel,string? from,string hash,string name) => m!=null && m.Channel==channel && m.From==from && m.Hash==hash && m.Name==name;
        private static Task<string> Raw(ChatClient a,string channel,string action,JsonValue hash,JsonValue name,params (string,JsonValue)[] extras)
        {
            var fields=new List<(string,JsonValue)>{("channel",channel),("action",action),("hash",hash),("name",name)};
            fields.AddRange(extras);
            return a.RequestRawAsync("EMOJI",JsonValue.Object(fields.ToArray()).ToJson());
        }
        private static async Task Error(Checker c,Func<Task> action,string code,string label) { try { await action(); c.Check(false,label+" (accepted)"); } catch(ChatException e) { c.Check(e.Code==code,label+" ["+e.Code+"]"); } }
    }
}
