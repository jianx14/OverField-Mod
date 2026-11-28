using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

// Diagnostic relay only. It binds loopback, never records the source path/token,
// preserves incoming header names/duplicates, and rewrites only request path/Host.
public sealed class BilibiliMfCapture : IDisposable {
    private readonly TcpListener listener;
    private readonly Uri target;
    private readonly string log;
    private readonly bool normalize;
    private readonly bool emulateHead;
    private readonly object gate=new object();
    private volatile bool stopped;
    public string Url { get; private set; }
    public BilibiliMfCapture(string targetUrl,string logPath,bool normalizeHeaders,bool synthesizeHead) {
        target=new Uri(targetUrl); log=logPath; normalize=normalizeHeaders; emulateHead=synthesizeHead;
        if(!IPAddress.IsLoopback(IPAddress.Parse(target.Host))) throw new InvalidOperationException("Only numeric loopback target allowed");
        listener=new TcpListener(IPAddress.Loopback,0); listener.Start();
        Url="http://127.0.0.1:"+((IPEndPoint)listener.LocalEndpoint).Port+"/probe.mp4";
        var worker=new Thread(Accept); worker.IsBackground=true; worker.Start();
    }
    private void Log(string text) { lock(gate) File.AppendAllText(log,text+Environment.NewLine); }
    private void Accept() {
        while(!stopped) try { var client=listener.AcceptTcpClient(); ThreadPool.QueueUserWorkItem(delegate { Serve(client); }); } catch(SocketException) { if(!stopped) Log("accept failed"); }
    }
    private static byte[] Header(NetworkStream stream) {
        using(var b=new MemoryStream()) {
            int state=0;
            while(b.Length<32768) { int c=stream.ReadByte(); if(c<0) throw new EndOfStreamException(); b.WriteByte((byte)c);
                state=(state==0 && c==13)?1:(state==1 && c==10)?2:(state==2 && c==13)?3:(state==3 && c==10)?4:0;
                if(state==4) return b.ToArray();
            }
            throw new IOException("oversized header");
        }
    }
    private void Serve(TcpClient client) {
        using(client) try {
            var downstream=client.GetStream(); downstream.ReadTimeout=15000; downstream.WriteTimeout=15000;
            string[] lines=Encoding.ASCII.GetString(Header(downstream)).Split(new[]{"\r\n"},StringSplitOptions.None);
            string[] first=lines[0].Split(' ');
            Log("REQUEST "+first[0]+" [path redacted] "+first[first.Length-1]);
            Log("PATH kind="+(first[1].StartsWith("/") ? "origin" : "absolute-or-other")+" matchesRelay="+(first[1]==new Uri(Url).PathAndQuery)+" matchesTarget="+(first[1]==target.PathAndQuery));
            bool head=first[0]=="HEAD";
            var output=new StringBuilder((head && emulateHead ? "GET" : first[0])+" "+target.PathAndQuery+" "+first[first.Length-1]+"\r\n");
            var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool range=false;
            foreach(string line in lines) {
                int p=line.IndexOf(':'); if(p<1) continue;
                string name=line.Substring(0,p), value=line.Substring(p+1).Trim();
                bool safe=Regex.IsMatch(name,"^(Range|User-Agent|Accept|Connection|Pragma|Accept-Encoding|getcontentFeatures\\.dlna\\.org|transferMode\\.dlna\\.org)$",RegexOptions.IgnoreCase);
                Log("HEADER "+name+": "+(safe ? Regex.Replace(value,"https?://[^ ]+","[URL redacted]") : "[value redacted]"));
                bool duplicate=!seen.Add(name);
                if(normalize && (!Regex.IsMatch(name,"^[A-Za-z0-9-]+$") || duplicate)) { Log("NORMALIZED: omitted "+name); continue; }
                if(name.Equals("Host",StringComparison.OrdinalIgnoreCase)) {
                    Log("HOST matchesRelay="+value.Equals(new Uri(Url).Authority,StringComparison.OrdinalIgnoreCase)+" matchesTarget="+value.Equals(target.Authority,StringComparison.OrdinalIgnoreCase));
                    value=target.Authority;
                }
                if(name.Equals("Range",StringComparison.OrdinalIgnoreCase)) range=true;
                output.Append(name).Append(": ").Append(value).Append("\r\n");
            }
            if(head && emulateHead && !range) output.Append("Range: bytes=0-0\r\n");
            output.Append("\r\n");
            using(var upstream=new TcpClient()) {
                upstream.Connect(target.Host,target.Port);
                var source=upstream.GetStream(); source.ReadTimeout=30000; source.WriteTimeout=15000;
                byte[] request=Encoding.ASCII.GetBytes(output.ToString()); source.Write(request,0,request.Length);
                byte[] response=Header(source);
                string header=Encoding.ASCII.GetString(response);
                Log("RESPONSE "+header.Split(new[]{"\r\n"},StringSplitOptions.None)[0]);
                if(head && emulateHead) {
                    // For an explicit HEAD experiment, advertise the actual whole-file length from the single byte Content-Range.
                    var total=Regex.Match(header,@"Content-Range:\s*bytes\s+\d+-\d+/(\d+)",RegexOptions.IgnoreCase);
                    if(total.Success) {
                        header=Regex.Replace(header,@"HTTP/1\.[01] 206[^\r\n]*","HTTP/1.1 200 OK");
                        header=Regex.Replace(header,@"Content-Length:\s*\d+","Content-Length: "+total.Groups[1].Value,RegexOptions.IgnoreCase);
                        header=Regex.Replace(header,@"Content-Range:[^\r\n]*\r\n","",RegexOptions.IgnoreCase);
                        response=Encoding.ASCII.GetBytes(header);
                    }
                }
                downstream.Write(response,0,response.Length);
                if(!head) source.CopyTo(downstream);
            }
        } catch(Exception e) { Log("relay error: "+e.GetType().Name); }
    }
    public void Dispose() { stopped=true; listener.Stop(); }
}
