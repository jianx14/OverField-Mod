using Chat.Client;
using DeepSeekClientMod;
using Il2Cpp;
using Il2CppInutan;
using Il2CppKinematicCharacterController;
using Il2CppTMPro;
using MelonLoader;
using mod.st;
using mod.tool;
using System;
using System.Collections;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using UnityEngine;
using UnityEngine.SceneManagement;
using NetChater = mod.st.NetChater;
namespace mod
{
    /// <summary>
    /// Unit.UnitEntitys//EntitysDefine.MoveEntity//UnitMoveEntity.StandGroundPosition
    /// </summary>
    public enum Stute_tokensys
    {
        None,
        
        Qizi5sta,
        Qizi5ing,
        SetQiPansta,
        SetQiPaning,
        ClearQiPaning,
        
        Boomsta,
        Boomsta0,
        Booming,

        HomeSeting,
        //AutoSetHomeitem
        emo,

        Scenseing,

            
    }
    public class TipMsgCore
    {
       
        public static TipMsgCore i = new();
        public static Stute_tokensys Stute = Stute_tokensys.None;
        bool usebot = false;
        private TipMsgCore() { if (i == null) i = this; }
        public Dictionary<string, Transform> players=new();
        List<string> playernames=new();
        public KinematicCharacterMotor mainplayer;
        public string mainplayername;
        int index = 0;
        public string Message;
        public string MsgName;
        public NetChater _chat => NetChater.Instance;
        public static event Action<string,string> Tip_actions;
        public void Init()
        {
            var system = PlayerSystem.Instance;
            var entities = system?.PlayerEntities;
            if (entities == null || !entities.TryGetValue(system.MainPlayerID, out var localPlayer) || localPlayer?.PlayerModel == null)
                return;
            var objects = GamobjectCheker.i.obs;
            if (objects.Count == 0 || objects[0] == null) return;

            players.Clear();
            playernames.Clear();
            foreach (var entity in entities.Values)
            {
                var nickname = entity?.PlayerModel?.NickName;
                if (!string.IsNullOrEmpty(nickname)) playernames.Add(nickname);
            }

            var root = objects[0].transform;
            for (int childIndex = 0; childIndex < root.childCount; childIndex++)
            {
                var child = root.GetChild(childIndex);
                var label = child.FindChild("ActiveRoot/DisplayRoot/OffsetRoot/StateRoot/名字文字")?.GetComponent<TextMeshProUGUI>();
                var follower = child.GetComponent<UGUI_Follower>();
                if (label == null || follower == null) continue;
                var target = follower.field_Public_Transform_0;
                if (target == null) target = follower.field_Public_Transform_1;
                if (target == null) target = follower.field_Public_Transform_2;
                if (target == null || !playernames.Contains(label.text)) continue;
                if (target.root.GetComponent<KinematicCharacterMotor>() != null) target = target.root;
                players.TryAdd(label.text, target);
            }
            mainplayername = localPlayer.PlayerModel.NickName;
            if (mainplayer == null && players.TryGetValue(mainplayername, out var localTransform))
                mainplayer = localTransform.root.GetComponent<KinematicCharacterMotor>();
            
        }
        bool isonce = false;
        void once()
        {
            _chat.BaseNick = mainplayername;

            // 订阅事件
            _chat.OnMessageReceived += OnChatMessage;
            _chat.OnChannelEvent += OnChatEvent;
            _chat.OnConnectionChanged += OnChatConnected;

            var previousRoot = NetPlayer.root;
            NetPlayer.Instance.start();
            if (previousRoot != null) UnityEngine.Object.Destroy(previousRoot);
            if (!_chat.IsConnected && !_chat.IsConnecting) _chat.Connect(nick: mainplayername);
            else _chat.RefreshRoster();
        }
        public void updata()
        { 
            _chat.Tick();
            if (SceneManager.GetActiveScene().name != "Home_Day_001_Modify") return;

            // Player discovery does not depend on the chat window being created.
            var entities = PlayerSystem.Instance?.PlayerEntities;
            if (entities != null && (players.Count != entities.Count || mainplayer == null))
                Init();
            if (mainplayer == null) return; // The tools below operate on the player motor.
            if (!isonce)
            {
                once();
                isonce = true;
            }
            NetPlayer.Instance.updata();
            PollChatMessages();
            updatecommand(MsgName, Message);
            Message = "";
            //if (IHomeSystem.sys.homeDataModel != null) IHomeSystem.sys.homeDataModel.FurnitureNum = 0;
        }
        private void PollChatMessages()
        {
            // An unopened/uninitialized chat window only disables chat polling.
            var channels = UIChatSystem.Instance?.ChatModel?.ChatMessages;
            if (channels == null || !channels.TryGetValue(eChatChannelType.Current, out var messages) || messages == null)
                return;
            var count = messages.Count;
            if (index == count) return;
            index = count;
            if (count > 0)
            {
                var latest = messages[count - 1];
                command(latest.PlayerNickName, latest.Message, latest.ChatMessageType);
                Message = latest.Message;
                MsgName = latest.PlayerNickName;
                stc.Log(MsgName + " " + Message + " " + latest.ChatMessageType);
            }
            if (count >= 499)
            {
                messages.Clear();
                index = 0;
            }
        }

        public void updatecommand(string MsgName,string Message)
        {
            if (Stute == Stute_tokensys.Qizi5ing) Game_Qizi5.i.game.Updata();
            else if (Stute == Stute_tokensys.SetQiPaning) Game_Qizi5.i.SetQiPan();
            else if (Stute == Stute_tokensys.Scenseing) Sc_MoonAndBox.i.updata(MsgName, Message);
            else if (Stute == Stute_tokensys.emo) EmotionTool.i.updata(MsgName, Message);
            A_maintool.updata();
            Tip_actions?.Invoke(MsgName, Message);
        }

        public void command(string name, string msg,UI_Chat_Define.eMessageType type)
        {
            if (string.IsNullOrEmpty(msg)) return;
            if (name == mainplayername && msg[0] == '.')
            {
                Test.test(msg);
            }
            if(name == mainplayername)
            {
                A_maintool.updata(msg);
            }
            if (msg[0] == '~' && Stute == Stute_tokensys.None)
            {
                if (usebot)////////////////////
                {

                    if (msg[0] == '%' && type == UI_Chat_Define.eMessageType.Text)
                    {
                        var newmsg = msg.TrimStart('%');
                        MelonCoroutines.Start(AskAI(name ,newmsg));
                    }
                    if (msg == "~help")
                        Send("\n~help\n~五子棋\n~boom");

                    if (msg == "~五子棋")
                    {
                        Stute = Stute_tokensys.Qizi5sta;
                        Send("发送111参加游戏");

                    }

                    if (msg == "~boom") Stute = Stute_tokensys.Boomsta;
                    if (msg == "~this") mainplayer.SetPosition(players[name].position);
                }
                if (name == mainplayername)////////////////////////
                {
                    if (msg == "~setQiPan") Stute = Stute_tokensys.SetQiPansta;
                    if (msg == "~sc") 
                    { 
                        Stute = Stute_tokensys.Scenseing; 
                    }
                    if (msg == "~emo")
                    {
                        Stute = Stute_tokensys.emo;
                    }
                    if (msg == "~bot") usebot = true;
                    if (msg == "~nobot") usebot = false;
                    //if (msg == "~run") Stute = Stute_tokensys.AutoSetHomeitem;
                }
            }
            switch (Stute)
            {
                case Stute_tokensys.None: break;
                case Stute_tokensys.Qizi5sta:
                    if (msg == "111")
                    {
                        Game_Qizi5.i.game.SetPlayer(name);
                        Send(name + "加入游戏");
                        if (Game_Qizi5.i.getnum() >= 2)
                        {
                            Stute = Stute_tokensys.Qizi5ing;
                            Game_Qizi5.i.game.Start();
                        }
                    }
                    break;

                case Stute_tokensys.Qizi5ing:
                    Game_Qizi5.i.game.Setqizi(name, msg);
                    break;

                case Stute_tokensys.SetQiPansta:
                    Game_Qizi5.i.Start();

                    Stute = Stute_tokensys.SetQiPaning;
                    break;
                case Stute_tokensys.Boomsta:
                    Game_Boom.i.Start();
                    Send("发送114创建队伍，发送0721开始游戏");
                    Stute = Stute_tokensys.Boomsta0;
                    break;
                case Stute_tokensys.Boomsta0:
                    Game_Boom.i.Start0(name, msg);
                    // Send("游戏开始猜数字0~1000");
                    break;
                case Stute_tokensys.Booming:
                    Game_Boom.i.Updatamsg(name, msg);
                    break;

            }
            if (msg == "~stop")
            {
                if (name == mainplayername || usebot)
                {
                    Stute = Stute_tokensys.None;
                }
            }
        }

        bool ailocker = false;
        
        IEnumerator AskAI(string name, string msg)
        {
            if (ailocker) yield break;
            float aitimer = 30;
            ailocker = true;
            bool done = false;
            string result = null;
            Match match = Regex.Match(msg, @"\[q:([^\]]+)\](.*)");
            if (match.Success) {
                Task.Run(async () =>
                {
                    result = await DeepSeekClient.Instance.ChatAsync(match.Groups[1].Value + ':' + match.Groups[2].Value);
                    done = true;
                });
            }
            else
            {
                Task.Run(async () =>
                {
                    result = await DeepSeekClient.Instance.ChatAsync(name + ':' + msg);
                    done = true;
                });
            }
                while (!done)
                {
                    aitimer -= Time.deltaTime;
                    if (aitimer <= 0)
                    {
                        ailocker = false;
                        Send("ai响应超时或未设置配置文件");
                        yield break;
                    }
                    yield return null;
                }
            if (result != null)
            {
                MelonLogger.Msg($"AI: {result}");
                TrySendChat(result);
            }
            else
                MelonLogger.Error($"错误: {DeepSeekClient.Instance.LastError}");
            DeepSeekClient.Instance.SaveHistory();
            yield return new WaitForSeconds(0.5f);
            ailocker = false;
        }
        private static void TrySendChat(string msg)
        {
            try
            {
                var chat = UIChatSystem.Instance;
                if (chat == null)
                {
                    MelonLogger.Msg("[Chat] " + msg);
                    return;
                }
                chat.SendMessageData(msg, 0, eChatChannelType.Current);
            }
            catch (Exception ex)
            {
                MelonLogger.Warning("[Chat] 游戏聊天系统尚未就绪，提示未发送: " + ex.Message);
            }
        }

        public void Send(string msg)
        {
            TrySendChat("msg:" + msg);
        }
        public void OK()
        {
            Send("OK");
        }
        public void ERR()
        {
            Send("Error");
        }
        public void sendComd(string inputStr)
        {
            command(mainplayername, inputStr, Il2Cpp.UI_Chat_Define.eMessageType.Text);
            updatecommand(mainplayername, inputStr);
        }
        public void sendchat(string context,int id,eChatChannelType c)
        {
            try
            {
                var chat = UIChatSystem._Instance;
                if (chat == null)
                {
                    MelonLogger.Msg("[Chat] " + context);
                    return;
                }
                chat.SendMessageData(context, id, c);
            }
            catch (Exception ex)
            {
                MelonLogger.Warning("[Chat] 游戏聊天系统尚未就绪，消息未发送: " + ex.Message);
            }
        }
        // ================== 事件回调（已在主线程） ==================
        private void OnChatMessage(Chat.Client.ChatMessage msg)
        {
            MelonLogger.Msg($"[收到] <{msg.From}> {msg.Text}");

            // 可以直接操作 Unity API（因为已经在主线程）
            // CenterTMPManager.SetText($"{msg.From}: {msg.Text}");
        }

        private void OnChatEvent(Chat.Client.ChannelEventInfo evt)
        {
            MelonLogger.Msg($"[频道事件] {evt.Nick} {evt.Type} #{evt.Channel}");
        }

        private void OnChatConnected(bool connected, string reason)
        {
            MelonLogger.Msg($"[连接状态] {(connected ? "已连接" : "已断开")} - {reason}");
        }
    }
    
}
