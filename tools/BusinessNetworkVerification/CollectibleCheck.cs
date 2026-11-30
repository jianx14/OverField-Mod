using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using mod.Network;
using mod.st;

internal static class CollectibleCheck
{
    private sealed class FixtureContext : AssemblyLoadContext
    {
        public FixtureContext():base(isCollectible:true){}
        protected override System.Reflection.Assembly? Load(System.Reflection.AssemblyName name) =>
            name.Name == typeof(IBusinessNetworkBackend).Assembly.GetName().Name ? typeof(IBusinessNetworkBackend).Assembly : null;
    }
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (WeakReference Context,WeakReference Backend,Chat.Client.ChatClient OldProxy) LoadAndRelease(string path,NetChater host)
    {
        var context=new FixtureContext();
        var assembly=context.LoadFromAssemblyPath(Path.GetFullPath(path));
        var backend=(IBusinessNetworkBackend)Activator.CreateInstance(assembly.GetType("FakeBackend")!,nonPublic:true)!;
        host.AttachRuntime(backend);
        var proxy=host.Client!;
        proxy.JsonNotification+=(_,_)=>{};
        host.DetachRuntime(backend);backend.Dispose();
        var result=(new WeakReference(context),new WeakReference(backend),proxy);
        context.Unload();return result;
    }
    public static void Run(string path)
    {
        using var host=new NetChater();host.ConnectAsync("127.0.0.1",12345,"collectible").GetAwaiter().GetResult();
        var released=LoadAndRelease(path,host);
        var replacement=new FakeBackend();host.AttachRuntime(replacement);
        if(!host.IsConnected||replacement.Connects!=1)throw new Exception("Collectible replacement failed to recover intent");
        for(int i=0;i<20&&(released.Context.IsAlive||released.Backend.IsAlive);i++){GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();}
        if(released.Context.IsAlive||released.Backend.IsAlive)throw new Exception("Detached collectible provider is pinned");
        if(released.OldProxy.IsConnected)throw new Exception("Old proxy regained connection");
        GC.KeepAlive(released.OldProxy);
        Console.WriteLine("PASS: collectible provider and ALC are collected while old facade remains strongly referenced");
        Console.WriteLine("PASS: fresh provider recovers connection intent after collectible unload");
    }
}
