using System.Reflection;
using MemorialPlacementModule;
using UnityEngine;
using UnityEngine.SceneManagement;

internal static class RuntimeChecks
{
    internal static void Run(Action<bool, string> check)
    {
        var mainThread = Environment.CurrentManagedThreadId;
        var workerThread = mainThread;
        var prepared = new PreparedMemorial(new MemorialConfig { Scene = "Target", Position = new() { X = 12, Y = 3, Z = 8 }, Yaw = 70 }, "verified-fixture.bundle");
        SceneManager.Current = new Scene { name = "Other", handle = 1, isLoaded = true };
        using var runtime = new MemorialRuntime(_ => { }, _ => { workerThread = Environment.CurrentManagedThreadId; return Task.FromResult(prepared); });
        runtime.Start();
        Pump(runtime, () => runtime.Status.Contains("waiting_scene"));
        check(workerThread != mainThread && AssetBundle.Loads == 0, "preparation runs off Unity thread; non-target scene never loads Unity bundle");
        SceneManager.Current = new Scene { name = "Target", handle = 2, isLoaded = true };
        runtime.Update();
        check(runtime.Status.Contains("placed=True") && AssetBundle.LastThread == mainThread, "target scene auto placement occurs on main thread");
        var loads = AssetBundle.Loads;
        runtime.Update(); runtime.Update();
        check(AssetBundle.Loads == loads, "repeated updates do not duplicate placement");
        SceneManager.Current = new Scene { name = "Target", handle = 3, isLoaded = true }; runtime.Update();
        check(AssetBundle.Loads == loads + 1 && AssetBundle.Unloads == 1, "same-named scene with new handle cleans and rebuilds");
        SceneManager.Current = new Scene { name = "Other", handle = 4, isLoaded = true }; runtime.Update();
        check(AssetBundle.Unloads == 2 && runtime.Status.Contains("placed=False"), "scene exit destroys placement and unloads bundle");
        SceneManager.Current = new Scene { name = "Target", handle = 5, isLoaded = true }; runtime.Update();
        check(AssetBundle.Loads == loads + 2, "scene reentry recreates from prepared cache");
        var rejected = Task.Run(() => { try { runtime.Update(); return false; } catch (InvalidOperationException) { return true; } }).GetAwaiter().GetResult();
        check(rejected, "off-thread Unity update rejected");
        runtime.Dispose();
        check(runtime.Status.Contains("unloaded") && AssetBundle.Unloads == 3, "module unload clears current resources");

        var calls = 0;
        using var retry = new MemorialRuntime(_ => { }, _ => Interlocked.Increment(ref calls) == 1 ? Task.FromException<PreparedMemorial>(new IOException("fixture failure")) : Task.FromResult(prepared));
        retry.Start(); Pump(retry, () => retry.Status.Contains("retry_wait"));
        typeof(MemorialRuntime).GetField("_nextAttempt", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(retry, DateTime.MinValue);
        Pump(retry, () => retry.Status.Contains("placed=True"));
        check(calls == 2, "failed preparation task automatically retries and recovers");

        var old = new TaskCompletionSource<PreparedMemorial>();
        var started = new ManualResetEventSlim();
        using var late = new MemorialRuntime(_ => { }, _ => { started.Set(); return old.Task; });
        late.Start(); if (!started.Wait(3000)) throw new Exception("worker start timeout");
        late.Dispose(); var before = AssetBundle.Loads; old.SetResult(prepared); late.Update();
        check(AssetBundle.Loads == before, "late background result after unload cannot activate Unity resources");
    }
    private static void Pump(MemorialRuntime runtime, Func<bool> done)
    {
        var until = DateTime.UtcNow.AddSeconds(5);
        while (!done() && DateTime.UtcNow < until) { runtime.Update(); Thread.Yield(); }
        if (!done()) throw new Exception("runtime fixture timeout: " + runtime.Status);
    }
}
