namespace UnityEngine
{
    internal record struct Vector3(float x,float y,float z) { internal static Vector3 one=>new(1,1,1); public static Vector3 operator *(Vector3 v,float s)=>new(v.x*s,v.y*s,v.z*s); }
    internal record struct Quaternion { internal static Quaternion Euler(float x,float y,float z)=>new(); }
    internal sealed class Transform { internal Vector3 position,eulerAngles=default,localScale=Vector3.one; internal Quaternion rotation; }
    internal sealed class GameObject { internal Transform transform=new(); }
}

namespace UnityEngine.SceneManagement
{
    internal record struct Scene(string name,int handle);
    internal static class SceneManager { internal static Scene GetActiveScene()=>new("Home_Day_001_Modify",1); }
}

namespace Il2CppPb
{
    internal sealed class FurnitureDetailsInfo
    {
        internal long FurnitureId;
        internal uint FurnitureItemId;
        internal UnityEngine.Vector3 Pos,Rotation;
    }
}

namespace Il2CppInutan
{
    internal static class IHomeSystem { internal static HomeSystem sys=new(); }
    internal sealed class HomeSystem
    {
        internal long channelId;
        internal readonly Dictionary<long,HomeItem_Furniture> allFurnitures=new();
        internal readonly List<HomeItem_Furniture> Created=new();
        internal void CreateAndPutDown(Il2CppPb.FurnitureDetailsInfo info,int _) => Created.Add(allFurnitures[info.FurnitureId]=new(info.FurnitureId,info.FurnitureItemId));
        internal void UnRegisterFurniture(HomeItem_Furniture item)=>allFurnitures.Remove(item.Id);
    }
    internal sealed record HomeItem_Furniture(long Id,uint Item)
    {
        internal bool Destroyed;
        internal UnityEngine.GameObject gameObject=new();
        internal void Destroy()=>Destroyed=true;
        internal void SetPosRot(UnityEngine.Vector3 position,float yaw)=>gameObject.transform.position=position;
    }
    internal sealed class PlayerSystem
    {
        internal static readonly PlayerSystem Instance=new();
        internal long MainPlayerID;
        internal Dictionary<long,PlayerEntity> PlayerEntities=new();
    }
    internal sealed record PlayerEntity(PlayerModel PlayerModel);
    internal sealed record PlayerModel(string NickName);
    internal static class ObjectHelper { internal static UnityEngine.Vector3 ToNewPBVector3(UnityEngine.Vector3 value)=>value; }
}

namespace mod
{
    internal sealed class TipMsgCore
    {
        internal static readonly TipMsgCore i=new();
        internal string? mainplayername;
        internal UnityEngine.GameObject? mainplayer=new();
    }
}

namespace Chat.Client
{
    internal sealed record ChatMessage(string Channel,string From,string Text);
    internal sealed record ChannelEventInfo(string Channel,string Type,string Nick);
    internal sealed class ChatClient
    {
        internal readonly System.Collections.Concurrent.ConcurrentQueue<(string Channel,string Text)> Sent=new();
        internal Task SendAsync(string channel,string text) { Sent.Enqueue((channel,text)); return Task.CompletedTask; }
    }
}

namespace mod.st
{
    using Chat.Client;
    internal sealed class NetChater
    {
        internal static readonly NetChater Instance=new();
        internal ChatClient Client=new();
        internal string DesiredChannel="",Nick="test-client";
        internal int ChannelRevision;
        internal bool ChannelReady;
        internal SemaphoreSlim ChannelGate=new(1);
        internal event Action<ChatMessage>? OnMessageReceived;
        internal event Action<ChannelEventInfo>? OnChannelEvent;
        internal void Receive(string channel,string from,string text)=>OnMessageReceived?.Invoke(new(channel,from,text));
        internal void Leave(string channel,string from)=>OnChannelEvent?.Invoke(new(channel,"leave",from));
    }
}

namespace LocalHomeModule
{
    internal sealed class OriginMarker : IDisposable { internal void Update(bool _,EditorOrigin __) {} public void Dispose() {} }
}

namespace MelonLoader
{
    internal static class MelonLogger { internal static void Msg(string _) {} internal static void Warning(string msg)=>Console.Error.WriteLine(msg); }
    internal static class MelonCoroutines { internal static void Start(System.Collections.IEnumerator _) {} }
}
