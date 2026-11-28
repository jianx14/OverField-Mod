# Isolated launcher operations integration tests. Never points at the live server.
[CmdletBinding()]
param([switch]$KeepFixture)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$csc = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
if (!(Test-Path -LiteralPath $csc)) { $csc = Join-Path $env:WINDIR 'Microsoft.NET/Framework/v4.0.30319/csc.exe' }
if (!(Test-Path -LiteralPath $csc)) { throw 'Windows .NET Framework 4.x compiler is required.' }
$tool = Join-Path $root 'Lolo/bin/server-content.exe'
if (!(Test-Path -LiteralPath $tool)) { throw 'Build the real Lolo/bin/server-content.exe before running this test.' }
$fixture = Join-Path $root ('runtime-tools/launcher-operations-test-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $fixture | Out-Null
Write-Host "Isolated fixture: $fixture"
try {
    New-Item -ItemType Directory -Path (Join-Path $fixture 'Lolo/bin') -Force | Out-Null
    Copy-Item -LiteralPath $tool -Destination (Join-Path $fixture 'Lolo/bin/server-content.exe')
    $harness = @'
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace OverFieldLauncher {
internal static class OperationsTests {
    static int passed, failed, skipped;
    static string root;
    static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);
    static string ContentPath { get { return Path.Combine(root,"Lolo/data/ServerContent.json"); } }
    static string LegacyPath { get { return Path.Combine(root,"Lolo/data/NoticeList.json"); } }
    static string Serialize(object o) { return OperationsService.Json().Serialize(o); }
    static Dictionary<string,object> Parse(string s) { return OperationsService.Json().Deserialize<Dictionary<string,object>>(s); }
    static void Write(string path,string text) { Directory.CreateDirectory(Path.GetDirectoryName(path));File.WriteAllText(path,text,Utf8); }
    static void Assert(bool ok,string why) { if(!ok)throw new Exception(why); }
    static void Test(string name,Action action) {
        try { action();passed++;Console.WriteLine("PASS "+name); }
        catch(Exception ex) { failed++;Console.WriteLine("FAIL "+name+"\n"+ex); }
    }
    static Exception Expect(Action action,string fragment) {
        try { action(); } catch(Exception ex) {
            while(ex is TargetInvocationException || ex is AggregateException) ex=ex.InnerException;
            Assert(ex.Message.Contains(fragment),"Wrong error: "+ex.Message+"; expected "+fragment);return ex;
        }
        throw new Exception("Expected rejection: "+fragment);
    }
    static object Field(object target,string name) { return target.GetType().GetField(name,BindingFlags.Instance|BindingFlags.NonPublic).GetValue(target); }
    static object Invoke(object target,string name,params object[] args) { return target.GetType().GetMethod(name,BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public).Invoke(target,args); }
    static int FreePort() { var l=new TcpListener(IPAddress.Loopback,0);l.Start();int p=((IPEndPoint)l.LocalEndpoint).Port;l.Stop();return p; }
    static void Config(int port) { Write(Path.Combine(root,"Lolo/config.json"),Serialize(new Dictionary<string,object>{{"HttpNet",new Dictionary<string,object>{{"InnerPort",port}}},{"Resources",new Dictionary<string,object>{{"DataPath","./data"},{"ResourcePath","./Resource"}}}})); }
    static Dictionary<string,object> Notice() {
        return Parse(@"{""noticeId"":987001,""title"":""隔离公告中文"",""type"":2,""imageUrl"":""https://example.invalid/图.png"",""imageHeight"":120,""afterLoginPopup"":true,""beforeLoginPopup"":true,""refreshRedPoint"":true,""jumpType"":3,""jumpValue"":""目标中文"",""oriNoticeId"":42,""lastUpdTime"":123,""orderId"":8,""startTime"":0,""endTime"":4102444800,""content"":[{""orderId"":1,""text"":""第一段中文\n换行"",""imageUrl"":""https://example.invalid/1.png"",""imageHeight"":90},{""orderId"":2,""text"":""第二段"",""imageUrl"":"""",""imageHeight"":0}]}");
    }
    static Dictionary<string,object> Document() { return new Dictionary<string,object>{{"notices",new object[]{Notice()}},{"activities",new object[]{new Dictionary<string,object>{{"activityId",987654},{"enabled",true},{"startTime",0},{"endTime",4102444800L}}}}}; }
    static void EqualJson(object a,object b,string path) {
        var ad=a as IDictionary;var bd=b as IDictionary;
        if(ad!=null&&bd!=null) { Assert(ad.Count==bd.Count,path+" key count");foreach(object key in ad.Keys) { Assert(bd.Contains(key),path+" missing "+key);EqualJson(ad[key],bd[key],path+"."+key); } return; }
        var aa=a as IList;var ba=b as IList;
        if(aa!=null&&ba!=null) { Assert(aa.Count==ba.Count,path+" length");for(int i=0;i<aa.Count;i++)EqualJson(aa[i],ba[i],path+"["+i+"]");return; }
        Assert(Convert.ToString(a,System.Globalization.CultureInfo.InvariantCulture)==Convert.ToString(b,System.Globalization.CultureInfo.InvariantCulture),path+" value changed");
    }
    static void ContentTests() {
        Test("legacy NoticeList array loads with all fields and paragraphs",delegate {
            var n=Notice();n["futureNotice"]=new Dictionary<string,object>{{"中文",new object[]{1,"保留"}}};
            Write(LegacyPath,Serialize(new object[]{n}));var loaded=new OperationsService(root).LoadContent();
            EqualJson(new object[]{n},loaded["notices"],"legacy");Assert(((IList)loaded["activities"]).Count==0,"legacy activities not empty");
        });
        Test("CheckContent validates with real Go tool without publishing",delegate {
            var service=new OperationsService(root);service.LoadContent();var legacy=File.ReadAllText(LegacyPath);
            Assert(service.CheckContent(Serialize(Document())).GetAwaiter().GetResult().Contains("校验通过"),"missing success");
            Assert(!File.Exists(ContentPath),"check created ServerContent");Assert(File.ReadAllText(LegacyPath)==legacy,"check changed legacy");
            Assert(!Directory.Exists(Path.Combine(root,"backups")),"check made backup");
            Assert(Directory.GetFiles(Path.Combine(root,"runtime-tools/launcher-drafts")).Length==0,"draft leak");
        });
        Test("invalid activity is rejected and cannot publish",delegate {
            var service=new OperationsService(root);service.LoadContent();var d=Document();((Dictionary<string,object>)((object[])d["activities"])[0])["activityId"]=987655;
            Expect(delegate { service.CheckContent(Serialize(d)).GetAwaiter().GetResult(); },"activity ID");Assert(!File.Exists(ContentPath),"invalid check published");
        });
        Test("publish requires loaded fingerprint",delegate { Expect(delegate { new OperationsService(root).PublishContent(Serialize(Document())).GetAwaiter().GetResult(); },"先加载"); });
        Test("PublishContent writes valid full content and exact backup on replacement",delegate {
            var service=new OperationsService(root);service.LoadContent();var doc=Document();var json=Serialize(doc);
            service.PublishContent(json).GetAwaiter().GetResult();EqualJson(doc,Parse(File.ReadAllText(ContentPath)),"published");
            var original=File.ReadAllBytes(ContentPath);var notice=((object[])doc["notices"])[0] as Dictionary<string,object>;notice["title"]="第二版中文";
            service.PublishContent(Serialize(doc)).GetAwaiter().GetResult();EqualJson(doc,Parse(File.ReadAllText(ContentPath)),"replacement");
            var backups=Directory.GetFiles(Path.Combine(root,"backups"),"content-*.json");Assert(backups.Length==1,"expected one backup");Assert(Convert.ToBase64String(File.ReadAllBytes(backups[0]))==Convert.ToBase64String(original),"backup differs");
            var before=File.ReadAllText(ContentPath);service.CheckContent(Serialize(Document())).GetAwaiter().GetResult();Assert(before==File.ReadAllText(ContentPath),"check changed existing content");
            EqualJson(doc,service.LoadContent(),"modern load all fields");
        });
        Test("external replacement after load refuses overwrite and backup",delegate {
            var service=new OperationsService(root);service.LoadContent();string external=Serialize(Document())+"\n ";Write(ContentPath,external);
            int backups=Directory.GetFiles(Path.Combine(root,"backups")).Length;
            Expect(delegate { service.PublishContent(Serialize(Document())).GetAwaiter().GetResult(); },"其他操作修改");
            Assert(File.ReadAllText(ContentPath)==external,"external data overwritten");Assert(Directory.GetFiles(Path.Combine(root,"backups")).Length==backups,"conflict made backup");
        });
    }
    static void UiTests() {
        Test("MailPanel rejects missing UID, negative item ID and negative quantity",delegate {
            using(var panel=new MailPanel(new OperationsService(root))) {
                Expect(delegate { Invoke(panel,"BuildRequest"); },"UID");
                ((TextBox)Field(panel,"uid")).Text="123456";((TextBox)Field(panel,"title")).Text="标题中文";
                var grid=(DataGridView)Field(panel,"items");grid.Rows.Add("-1","1");Expect(delegate { Invoke(panel,"BuildRequest"); },"附件");
                grid.Rows.Clear();grid.Rows.Add("10001","-1");Expect(delegate { Invoke(panel,"BuildRequest"); },"附件");
            }
        });
        Test("MailPanel builds Chinese mail and stable request_id without sending",delegate {
            using(var panel=new MailPanel(new OperationsService(root))) {
                ((TextBox)Field(panel,"uid")).Text="123456";((TextBox)Field(panel,"title")).Text="中文标题";((TextBox)Field(panel,"body")).Text="第一行\r\n第二行中文";
                ((DataGridView)Field(panel,"items")).Rows.Add("10001","2");var d=Parse((string)Invoke(panel,"BuildRequest"));
                Assert(Convert.ToString(d["title"])=="中文标题","title corrupt");Assert(Convert.ToString(d["content"]).Contains("第二行中文"),"body corrupt");
                Assert(Convert.ToInt32(d["user_id"])==123456,"wrong UID");Assert(((IList)d["items"]).Count==1,"attachment lost");
                string id=Convert.ToString(d["request_id"]);Assert(id.Length==32,"request id invalid");Assert(id==Convert.ToString(Parse((string)Invoke(panel,"BuildRequest"))["request_id"]),"retry id changed");
            }
        });
        Test("ContentPanel form roundtrip preserves all fields, unknown nested fields and multiple paragraphs",delegate {
            using(var panel=new ContentPanel(new OperationsService(root))) {
                var doc=Document();doc["futureRoot"]=Parse(@"{""nested"":[1,""中文""]}");var n=(Dictionary<string,object>)((object[])doc["notices"])[0];n["futureNotice"]="未知公告";
                ((Dictionary<string,object>)((IList)n["content"])[0])["futureParagraph"]=new object[]{"保留",7};
                ((Dictionary<string,object>)((object[])doc["activities"])[0])["futureActivity"]="未知活动";
                var expected=Parse(Serialize(doc));Invoke(panel,"Install",doc);
                Assert((bool)Invoke(panel,"CommitForms"),"unchanged commit failed");EqualJson(expected,Field(panel,"document"),"unchanged form");
                var fields=(Dictionary<string,Control>)Field(panel,"noticeFields");fields["title"].Text="修改标题";
                var grid=(DataGridView)Field(panel,"paragraphs");grid.Rows[1].Cells["text"].Value="修改第二段中文";
                Assert((bool)Invoke(panel,"CommitForms"),"edited commit failed");
                ((Dictionary<string,object>)((IList)expected["notices"])[0])["title"]="修改标题";
                ((Dictionary<string,object>)((IList)((Dictionary<string,object>)((IList)expected["notices"])[0])["content"])[1])["text"]="修改第二段中文";
                EqualJson(expected,Field(panel,"document"),"edited form");
                var names=(Dictionary<int,string>)Invoke(panel,"ReadActivityNames");Assert(names.ContainsKey(987654),"fixture resource not loaded");
            }
        });
        Test("render isolated mail and content controls",delegate {
            Screenshot(new MailPanel(new OperationsService(root)),"mail-ui.png");
            var panel=new ContentPanel(new OperationsService(root));Invoke(panel,"Install",Document());Screenshot(panel,"content-ui.png");
        });
    }
    static HttpListener Listener() {
        for(int i=0;i<10;i++) { var l=new HttpListener();l.Prefixes.Add("http://127.0.0.1:"+FreePort()+"/");try { l.Start();return l; } catch(HttpListenerException) { l.Close(); } }
        return null;
    }
    static void HttpCase(HttpListener listener,int status,string fragment) {
        string prefix=null;foreach(string p in listener.Prefixes)prefix=p;Config(new Uri(prefix).Port);
        string payload=Serialize(new Dictionary<string,object>{{"request_id","isolated-request-中文-001"},{"user_id",123456},{"title","中文标题"},{"content","中文正文"}});
        var pending=listener.GetContextAsync();var send=new OperationsService(root).SendMail(payload);
        Assert(pending.Wait(5000),"no loopback HTTP request within 5 seconds");var ctx=pending.Result;
        try {
            Assert(ctx.Request.HttpMethod=="POST" && ctx.Request.Url.AbsolutePath=="/admin/mail","wrong request route");
            Assert(ctx.Request.Headers["Authorization"]=="Bearer "+File.ReadAllText(new OperationsService(root).TokenPath).Trim(),"wrong Bearer token");
            Assert(ctx.Request.ContentType.ToLowerInvariant().Contains("utf-8"),"missing UTF8 content type");
            using(var reader=new StreamReader(ctx.Request.InputStream,Utf8)) { string actual=reader.ReadToEnd();Assert(actual==payload,"UTF8/request_id payload changed"); }
        } finally {
            byte[] body=Utf8.GetBytes(status==200?"{\"request_id\":\"isolated-request-中文-001\",\"queued\":true}":"隔离错误正文");ctx.Response.StatusCode=status;ctx.Response.ContentType="application/json; charset=utf-8";ctx.Response.ContentLength64=body.Length;ctx.Response.OutputStream.Write(body,0,body.Length);ctx.Response.Close();
        }
        if(status==200)Assert(send.GetAwaiter().GetResult().Contains("isolated-request-中文-001"),"success response lost");
        else Expect(delegate { send.GetAwaiter().GetResult(); },fragment);
    }
    static void Screenshot(Control panel,string name) {
        using(var form=new Form { Width=1100,Height=850,Text="Isolated launcher UI test" }) {
            if(panel is ContentPanel)panel.GetType().GetField("started",BindingFlags.Instance|BindingFlags.NonPublic).SetValue(panel,true);
            panel.Dock=DockStyle.Fill;form.Controls.Add(panel);form.Show();Application.DoEvents();
            using(var bitmap=new System.Drawing.Bitmap(form.Width,form.Height)) { form.DrawToBitmap(bitmap,new System.Drawing.Rectangle(0,0,form.Width,form.Height));bitmap.Save(Path.Combine(root,name)); }
            Console.WriteLine("UI screenshot: "+Path.Combine(root,name));
        }
    }
    static void TcpHttpCase(int status,string fragment) {
        var listener=new TcpListener(IPAddress.Loopback,0);listener.Start();Config(((IPEndPoint)listener.LocalEndpoint).Port);
        string payload=Serialize(new Dictionary<string,object>{{"request_id","isolated-request-中文-001"},{"user_id",123456},{"title","中文标题"},{"content","中文正文"}});
        var server=Task.Run(delegate {
            using(var client=listener.AcceptTcpClient()) using(var stream=client.GetStream()) {
                stream.ReadTimeout=5000;stream.WriteTimeout=5000;var headers=new List<byte>();int b;
                while((b=stream.ReadByte())>=0) { headers.Add((byte)b);int n=headers.Count;if(n>=4&&headers[n-4]==13&&headers[n-3]==10&&headers[n-2]==13&&headers[n-1]==10)break;Assert(n<65536,"oversized headers"); }
                string header=Encoding.ASCII.GetString(headers.ToArray());int length=0;
                foreach(string line in header.Split(new[]{"\r\n"},StringSplitOptions.None))if(line.StartsWith("Content-Length:",StringComparison.OrdinalIgnoreCase))length=int.Parse(line.Substring(15).Trim());
                var body=new byte[length];int offset=0;while(offset<length) { int n=stream.Read(body,offset,length-offset);Assert(n>0,"truncated body");offset+=n; }
                byte[] response=Utf8.GetBytes(status==200?"{\"request_id\":\"isolated-request-中文-001\",\"queued\":true}":"隔离错误正文");
                byte[] responseHeaders=Encoding.ASCII.GetBytes("HTTP/1.1 "+status+" Test\r\nContent-Type: application/json; charset=utf-8\r\nContent-Length: "+response.Length+"\r\nConnection: close\r\n\r\n");stream.Write(responseHeaders,0,responseHeaders.Length);stream.Write(response,0,response.Length);stream.Flush();
                Assert(header.StartsWith("POST /admin/mail HTTP/1.1"),"wrong method/path");
                Assert(header.Contains("Authorization: Bearer "+File.ReadAllText(new OperationsService(root).TokenPath).Trim()),"wrong Bearer");Assert(header.ToLowerInvariant().Contains("application/json; charset=utf-8"),"missing UTF8 header");Assert(Utf8.GetString(body)==payload,"UTF8/request_id altered");
            }
        });
        try {
            var send=new OperationsService(root).SendMail(payload);Assert(server.Wait(10000),"loopback HTTP server timeout");server.GetAwaiter().GetResult();
            if(status==200)Assert(send.GetAwaiter().GetResult().Contains("isolated-request-中文-001"),"success body lost");else Expect(delegate { send.GetAwaiter().GetResult(); },fragment);
        } finally { listener.Stop(); }
    }
    static void MailTests() {
        Test("missing and malformed token rejected without any HTTP",delegate {
            var s=new OperationsService(root);Expect(delegate { s.SendMail("{}").GetAwaiter().GetResult(); },"先点击");Write(s.TokenPath,"short");Expect(delegate { s.SendMail("{}").GetAwaiter().GetResult(); },"令牌无效");
            Write(s.TokenPath,new string('a',44));s.InitializeMail();string token=File.ReadAllText(s.TokenPath);s.InitializeMail();Assert(File.ReadAllText(s.TokenPath)==token,"initialization replaced token");
        });
        HttpListener listener=null;
        try { listener=Listener(); } catch(Exception ex) { Console.WriteLine("HttpListener setup unavailable: "+ex.GetType().FullName+": "+ex.Message); }
        if(listener==null) {
            Console.WriteLine("Using loopback TcpListener HTTP fixture because HttpListener is unavailable.");
            Test("fallback HTTP Bearer UTF8 request_id success",delegate { TcpHttpCase(200,""); });
            Test("fallback HTTP 401 authentication error",delegate { TcpHttpCase(401,"鉴权失败"); });
            Test("fallback HTTP 404 feature disabled error",delegate { TcpHttpCase(404,"未启用邮件管理"); });
            Test("fallback HTTP 500 Chinese error body",delegate { TcpHttpCase(500,"500）：隔离错误正文"); });
            Test("connection failure produces safe retry guidance",delegate { Config(FreePort());Expect(delegate { new OperationsService(root).SendMail("{}").GetAwaiter().GetResult(); },"保留相同编号重试"); });
            return;
        }
        using(listener) {
            Test("HTTP Bearer, UTF8 and request_id success response",delegate { HttpCase(listener,200,""); });
            Test("HTTP 401 produces authentication error",delegate { HttpCase(listener,401,"鉴权失败"); });
            Test("HTTP 404 produces feature-not-enabled error",delegate { HttpCase(listener,404,"未启用邮件管理"); });
            Test("HTTP 500 retains status and Chinese error body",delegate { HttpCase(listener,500,"500）：隔离错误正文"); });
            listener.Stop();
        }
        Test("connection failure produces safe retry guidance",delegate { Config(FreePort());Expect(delegate { new OperationsService(root).SendMail("{}").GetAwaiter().GetResult(); },"保留相同编号重试"); });
    }
    [STAThread] public static int Main(string[] args) {
        Console.OutputEncoding=Encoding.UTF8;root=Path.GetFullPath(args[0]);
        // All configuration, tokens, drafts, resources, published content and backups live below this GUID fixture.
        Config(FreePort());Write(Path.Combine(root,"Lolo/Resource/Excel/Activity.json"),"{\"Activity\":{\"Datas\":[{\"ID\":987654,\"Name\":\"隔离人工活动\"}]}}");
        Directory.CreateDirectory(Path.Combine(root,"Lolo/data"));
        ContentTests();MailTests();UiTests();
        Console.WriteLine("RESULT passed="+passed+" failed="+failed+" skipped="+skipped);return failed==0?0:1;
    }
}
}
'@
    $harnessPath = Join-Path $fixture 'OperationsTests.cs'
    [IO.File]::WriteAllText($harnessPath, $harness, [Text.UTF8Encoding]::new($false))
    $exe = Join-Path $fixture 'OperationsTests.exe'
    $sources = @(Get-ChildItem -LiteralPath $PSScriptRoot -Filter '*.cs' -File | ForEach-Object { $_.FullName })
    & $csc /nologo /codepage:65001 /target:exe /platform:anycpu /optimize+ /utf8output /main:OverFieldLauncher.OperationsTests "/out:$exe" /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /reference:System.Web.Extensions.dll /reference:System.Management.dll $sources $harnessPath
    if ($LASTEXITCODE -ne 0) { throw 'Operations test harness compilation failed.' }
    & $exe $fixture
    if ($LASTEXITCODE -ne 0) { throw 'Operations integration tests failed.' }
}
finally {
    if ($KeepFixture) { Write-Host "Fixture retained: $fixture" }
    else {
        $expectedParent = [IO.Path]::GetFullPath((Join-Path $root 'runtime-tools')).TrimEnd('\')
        $actual = [IO.Path]::GetFullPath($fixture)
        if ((Split-Path -Parent $actual) -ne $expectedParent -or (Split-Path -Leaf $actual) -notmatch '^launcher-operations-test-[0-9a-f]{32}$') { throw "Refusing to remove unexpected fixture: $actual" }
        Remove-Item -LiteralPath $actual -Recurse -Force
        Write-Host 'Isolated fixture removed.'
    }
}
