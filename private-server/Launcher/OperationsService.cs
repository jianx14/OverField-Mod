using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace OverFieldLauncher {
    internal sealed class OperationsService {
        readonly string root;
        internal OperationsService(string directory) { root = Path.GetFullPath(directory); }
        internal static JavaScriptSerializer Json() { return new JavaScriptSerializer { MaxJsonLength = 4 * 1024 * 1024 }; }
        Dictionary<string,object> Config() { return Json().Deserialize<Dictionary<string,object>>(File.ReadAllText(Path.Combine(root,"Lolo/config.json"))); }
        string ResourceDirectory(string name, string fallback) {
            object resources, value;
            var cfg=Config(); var section=cfg.TryGetValue("Resources",out resources) ? resources as Dictionary<string,object> : null;
            string path=section!=null && section.TryGetValue(name,out value) ? Convert.ToString(value) : fallback;
            return Path.GetFullPath(Path.Combine(root,"Lolo",path));
        }
        internal string DataPath { get { return ResourceDirectory("DataPath","./data"); } }
        internal string ActivityTablePath { get { return Path.Combine(ResourceDirectory("ResourcePath","./Resource"),"Excel/Activity.json"); } }
        internal string TokenPath { get { return Path.Combine(root,"runtime-tools/mail-admin.token.txt"); } }
        internal string InitializeMail() {
            Directory.CreateDirectory(Path.GetDirectoryName(TokenPath));
            if (!File.Exists(TokenPath)) {
                var bytes=new byte[32]; using(var rng=RandomNumberGenerator.Create()) { rng.GetBytes(bytes); }
                try { using(var stream=new FileStream(TokenPath,FileMode.CreateNew,FileAccess.Write)) { var text=Encoding.ASCII.GetBytes(Convert.ToBase64String(bytes));stream.Write(text,0,text.Length); } }
                catch(IOException) { if(!File.Exists(TokenPath))throw; }
            }
            if(File.ReadAllText(TokenPath).Trim().Length<32)throw new Exception("本机邮件令牌无效，请检查本地配置。");
            return "本机邮件管理已配置。若当前服务尚未启用，请正常关服后重新启动；已启用则可直接发送。";
        }
        internal async Task<string> SendMail(string json) {
            if(!File.Exists(TokenPath))throw new Exception("请先点击“启用邮件管理”，然后使用启动器启动新版服务。");
            string token=File.ReadAllText(TokenPath).Trim();if(token.Length<32)throw new Exception("本机邮件令牌无效。");
            var cfg=Config();int port=Convert.ToInt32(((Dictionary<string,object>)cfg["HttpNet"])["InnerPort"]);
            if(port<1||port>65535)throw new Exception("HTTP端口配置无效。");
            using(var client=new LocalClient()) {
                client.Proxy=null;client.Headers[HttpRequestHeader.Authorization]="Bearer "+token;client.Headers[HttpRequestHeader.ContentType]="application/json; charset=utf-8";
                try {
                    var data=await client.UploadDataTaskAsync(new Uri("http://127.0.0.1:"+port+"/admin/mail"),"POST",Encoding.UTF8.GetBytes(json));
                    return "已持久化到投递队列："+Encoding.UTF8.GetString(data)+"。玩家在线时通知，离线时下次登录收取；重试请保留相同投递编号。";
                } catch(WebException ex) {
                    var response=ex.Response as HttpWebResponse;
                    if(response==null)throw new Exception("无法连接本机服务或请求超时。请确认服务器已启动；若发送结果不明，保留相同编号重试。",ex);
                    using(response) {
                        if(response.StatusCode==HttpStatusCode.NotFound)throw new Exception("运行中的服务未启用邮件管理，请正常关服后通过启动器重新启动新版。");
                        if(response.StatusCode==HttpStatusCode.Unauthorized)throw new Exception("邮件管理鉴权失败，服务启动时的令牌与本机不一致。请正常重启服务。");
                        using(var reader=new StreamReader(response.GetResponseStream()))throw new Exception("投递失败（"+(int)response.StatusCode+"）："+reader.ReadToEnd());
                    }
                }
            }
        }
        sealed class LocalClient : WebClient {
            protected override WebRequest GetWebRequest(Uri address) { var r=base.GetWebRequest(address);r.Timeout=15000;return r; }
        }
        string ContentFile { get { return Path.Combine(DataPath,"ServerContent.json"); } }
        string SourceFile { get { return File.Exists(ContentFile)?ContentFile:Path.Combine(DataPath,"NoticeList.json"); } }
        string loadedFingerprint;
        string Fingerprint() {
            string path=SourceFile;
            if(!File.Exists(path))return path+":missing";
            using(var hash=SHA256.Create())return path+":"+Convert.ToBase64String(hash.ComputeHash(File.ReadAllBytes(path)));
        }
        internal Dictionary<string,object> LoadContent() {
            string path=SourceFile; string text=File.Exists(path)?File.ReadAllText(path):"[]";
            Dictionary<string,object> content;
            if(path==ContentFile)content=Json().Deserialize<Dictionary<string,object>>(text);
            else content=new Dictionary<string,object>{{"notices",Json().DeserializeObject(text)},{"activities",new object[0]}};
            loadedFingerprint=Fingerprint();return content;
        }
        internal Task<string> CheckContent(string json) { return RunContent(json,false); }
        internal async Task<string> PublishContent(string json) {
            if(loadedFingerprint==null)throw new Exception("请先加载当前公告活动配置。");
            if(loadedFingerprint!=Fingerprint())throw new Exception("运营配置已被其他操作修改。请先导出草稿，再重新加载并合并修改。");
            await RunContent(json,true);loadedFingerprint=Fingerprint();
            return "发布成功。公告下次查询、活动下次登录或心跳生效。";
        }
        async Task<string> RunContent(string json,bool publish) {
            string tool=Path.Combine(root,"Lolo/bin/server-content.exe");
            if(!File.Exists(tool))throw new Exception("缺少内容管理工具，请先运行 Build-Server.ps1 构建。");
            string tempDir=Path.Combine(root,"runtime-tools/launcher-drafts");Directory.CreateDirectory(tempDir);
            string temp=Path.Combine(tempDir,Guid.NewGuid().ToString("N")+".json");
            File.WriteAllText(temp,json,new UTF8Encoding(false));
            try {
                if(publish && File.Exists(ContentFile)) {
                    string backup=Path.Combine(root,"backups/content-"+DateTime.Now.ToString("yyyyMMdd-HHmmss-fff")+"-"+Guid.NewGuid().ToString("N")+".json");
                    Directory.CreateDirectory(Path.GetDirectoryName(backup));File.Copy(ContentFile,backup);
                }
                using(var p=new Process()) {
                    p.StartInfo=new ProcessStartInfo(tool,"-input "+Quote(temp)+" -data-path "+Quote(DataPath)+" -resource-path "+Quote(Path.GetDirectoryName(Path.GetDirectoryName(ActivityTablePath)))+(publish?"":" -check")) { WorkingDirectory=Path.Combine(root,"Lolo"),UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8 };
                    p.Start();var stdout=p.StandardOutput.ReadToEndAsync();var stderr=p.StandardError.ReadToEndAsync();
                    var exited=Task.Run(delegate { return p.WaitForExit(30000); });
                    if(!await exited) { p.Kill();throw new Exception("本机内容工具执行超时，请重新加载确认发布结果。"); }
                    string output=await stdout;string error=await stderr;
                    if(p.ExitCode!=0)throw new Exception((output+"\n"+error).Trim());
                    return publish?"发布成功。":"校验通过，未修改已发布配置。";
                }
            } finally { File.Delete(temp); }
        }
        static string Quote(string value) { if(value.Contains("\""))throw new Exception("路径包含非法引号。");return "\""+value+"\""; }
    }
}
