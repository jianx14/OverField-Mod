using System.Reflection;
using Logic.Network;
using Logic.Network.Transport;
using mod.st;

internal static class Program
{
    static readonly int MainThread = Environment.CurrentManagedThreadId;
    static int assertions, passed, failed;
    static readonly List<string> Failures = new();
    static readonly BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    static T Field<T>(BusinessNetworkRuntime runtime, string name) => (T)runtime.GetType().GetField(name, Private)!.GetValue(runtime)!;
    static Task Pending(BusinessNetworkRuntime runtime) => Field<Task>(runtime, "_connectTask");
    static void Due(BusinessNetworkRuntime runtime) => runtime.GetType().GetField("_reconnectAt", Private)!.SetValue(runtime, DateTime.UtcNow.AddMinutes(-1));
    static void Check(bool value, string message) { assertions++; if (!value) throw new Exception(message); }
    static void Wait(Task task) => task.WaitAsync(TimeSpan.FromSeconds(3)).GetAwaiter().GetResult();
    static void Settled(BusinessNetworkRuntime runtime)
    {
        try { Wait(Pending(runtime)); }
        catch (Exception e) when (e is mod.Network.BusinessNetworkException || e is OperationCanceledException) { }
    }
    static void Tick(BusinessNetworkRuntime runtime)
    {
        Check(Environment.CurrentManagedThreadId == MainThread, "Tick must run on designated main thread");
        runtime.Tick();
    }
    static void Idle(BusinessNetworkRuntime runtime, int expectedAttempts)
    {
        for (int i = 0; i < 20; i++) { Due(runtime); Tick(runtime); Settled(runtime); }
        Check(ChatClient.Attempts.Count == expectedAttempts, $"expected {expectedAttempts} attempts, got {ChatClient.Attempts.Count}");
        Check(!runtime.IsConnecting, "idle runtime must not be connecting");
    }
    static BusinessNetworkRuntime New() => new(new NetChater());
    static Attempt Connected(BusinessNetworkRuntime runtime, string host = "first.test")
    {
        var plan = ChatClient.Plan(Outcome.Success);
        Wait(runtime.ConnectAsync(host, 12345, "tester")); Tick(runtime);
        Check(runtime.IsConnected, "initial connection succeeds");
        Check(plan.WorkerThread != MainThread, "connect runs on real worker Task");
        return plan;
    }
    static void Drop(BusinessNetworkRuntime runtime, Attempt plan)
    {
        plan.Client.EmitDisconnect(); Tick(runtime);
        Check(!runtime.IsConnected && !runtime.IsConnecting, "drop schedules a waiting reconnect");
        Check(Field<int>(runtime, "_reconnectRemaining") == 5, "drop grants five retries");
        Tick(runtime);
        Check(!runtime.IsConnecting, "retry respects delay before due time");
    }
    static Attempt Auto(BusinessNetworkRuntime runtime, Outcome outcome)
    {
        var plan = ChatClient.Plan(outcome); Due(runtime); Tick(runtime); Wait(plan.Started.Task);
        return plan;
    }
    static void Run(string name, Action test)
    {
        ChatClient.Plans.Clear(); ChatClient.Attempts.Clear();
        try { test(); passed++; Console.WriteLine("PASS " + name); }
        catch (Exception e) { failed++; Failures.Add(name + ": " + e.Message); Console.WriteLine("FAIL " + name + ": " + e.Message); }
    }
    static void Main()
    {
        Run("startup failure is one attempt; Tick never retries", () =>
        {
            using var runtime = New(); ChatClient.Plan(Outcome.Failure);
            int closed = 0; runtime.ConnectionClosed += (_, _) => closed++;
            try { Wait(runtime.ConnectAsync("first.test", 12345, "tester")); throw new Exception("startup must fail"); }
            catch (mod.Network.BusinessNetworkException e) { Check(e.Code == "test_failure", "real runtime maps protocol failure"); }
            Idle(runtime, 1);
            Check(closed == 0 && Field<int>(runtime, "_reconnectRemaining") == 0, "handshake disconnect callback cannot grant retry budget or emit ConnectionClosed");
        });
        Run("established drop fails exactly five times", () =>
        {
            using var runtime = New(); var initial = Connected(runtime); Drop(runtime, initial);
            for (int i = 0; i < 5; i++)
            {
                Auto(runtime, Outcome.Failure); Settled(runtime); Tick(runtime);
                Check(ChatClient.Attempts.Count == i + 2, "one retry per Tick deadline");
                Check(Field<int>(runtime, "_reconnectRemaining") == 4 - i, "retry decrements budget");
            }
            Idle(runtime, 6);
        });
        Run("successful reconnect stops retries; next drop gets fresh five", () =>
        {
            using var runtime = New(); var initial = Connected(runtime); Drop(runtime, initial);
            Auto(runtime, Outcome.Failure); Settled(runtime); Tick(runtime);
            var recovered = Auto(runtime, Outcome.Success); Settled(runtime); Tick(runtime);
            Check(runtime.IsConnected && Field<int>(runtime, "_reconnectRemaining") == 0, "success clears old budget");
            Idle(runtime, 3); Drop(runtime, recovered);
            for (int i = 0; i < 5; i++) { Auto(runtime, Outcome.Failure); Settled(runtime); Tick(runtime); }
            Idle(runtime, 8);
        });
        foreach (bool dispose in new[] { false, true })
        {
            string action = dispose ? "Dispose" : "Disconnect";
            Run(action + " cancels waiting reconnect", () =>
            {
                using var runtime = New(); var initial = Connected(runtime); Drop(runtime, initial);
                if (dispose) runtime.Dispose(); else runtime.Disconnect();
                Idle(runtime, 1); Check(initial.Client.Disposed, "old connection disposed");
            });
            Run(action + " cancels in-flight reconnect", () =>
            {
                using var runtime = New(); var initial = Connected(runtime); Drop(runtime, initial);
                var held = Auto(runtime, Outcome.Hold); var pending = Pending(runtime);
                if (dispose) runtime.Dispose(); else runtime.Disconnect();
                Check(held.Token.IsCancellationRequested && held.Client.Disposed, "lifetime canceled and client disposed");
                try { Wait(pending); throw new Exception("in-flight retry must cancel"); } catch (OperationCanceledException) { }
                Idle(runtime, 2); Check(!runtime.IsConnected, "canceled retry cannot reconnect");
            });
            Run(action + " cancels reconnect waiting for shared channel gate", () =>
            {
                var host = new NetChater(); using var runtime = new BusinessNetworkRuntime(host);
                var initial = Connected(runtime); Drop(runtime, initial); host.ChannelGate.Wait();
                try
                {
                    Due(runtime); Tick(runtime); var pending = Pending(runtime);
                    Check(runtime.IsConnecting && !pending.IsCompleted, "automatic attempt waits at occupied gate");
                    if (dispose) runtime.Dispose(); else runtime.Disconnect();
                    try { Wait(pending); throw new Exception("gate waiter must cancel"); } catch (OperationCanceledException) { }
                }
                finally { host.ChannelGate.Release(); }
                Idle(runtime, 1); Check(host.ChannelGate.CurrentCount == 1, "canceling gate waiter does not release another owner's permit");
            });
            Run(action + " ignores late success and stale callback from in-flight reconnect", () =>
            {
                using var runtime = New(); var initial = Connected(runtime); Drop(runtime, initial);
                var held = Auto(runtime, Outcome.IgnoreCancellation); var pending = Pending(runtime);
                int closed = 0; runtime.ConnectionClosed += (_, _) => closed++;
                if (dispose) runtime.Dispose(); else runtime.Disconnect();
                held.Release.SetResult(true); Wait(pending); held.Client.EmitDisconnect();
                Idle(runtime, 2); Check(!runtime.IsConnected && closed == 0, "obsolete success/callback cannot restore connection or emit close");
            });
        }
        Run("manual Connect replaces waiting plan on same endpoint", () =>
        {
            using var runtime = New(); var initial = Connected(runtime); Drop(runtime, initial);
            ChatClient.Plan(Outcome.Failure);
            try { Wait(runtime.ConnectAsync("first.test", 12345, "manual")); } catch (mod.Network.BusinessNetworkException) { }
            Check(Field<int>(runtime, "_reconnectRemaining") == 0, "manual connect clears retry budget"); Idle(runtime, 2);
        });
        Run("manual Connect replaces in-flight plan on different endpoint", () =>
        {
            using var runtime = New(); var initial = Connected(runtime); Drop(runtime, initial);
            var held = Auto(runtime, Outcome.Hold); var oldTask = Pending(runtime);
            var manual = ChatClient.Plan(Outcome.Success); Wait(runtime.ConnectAsync("replacement.test", 23456, "manual"));
            try { Wait(oldTask); } catch (OperationCanceledException) { }
            Check(held.Token.IsCancellationRequested && held.Client.Disposed, "replacement cancels old retry");
            Check(manual.Host == "replacement.test" && manual.Port == 23456 && manual.Nick == "manual", "replacement captures new endpoint and nick");
            Idle(runtime, 3); Check(runtime.IsConnected, "manual replacement remains connected");
        });
        Run("manual same-endpoint Connect takes over in-flight retry without duplication", () =>
        {
            using var runtime = New(); var initial = Connected(runtime); Drop(runtime, initial);
            var held = Auto(runtime, Outcome.Hold); held.FailAfterRelease = true;
            var requested = runtime.ConnectAsync("first.test", 12345, "manual");
            Check(!held.Token.IsCancellationRequested, "same-endpoint takeover reuses in-flight attempt");
            held.Release.TrySetResult(true);
            try { Wait(requested); throw new Exception("held attempt must fail"); } catch (mod.Network.BusinessNetworkException) { }
            Check(Field<int>(runtime, "_reconnectRemaining") == 0, "manual takeover clears automatic retry budget");
            Idle(runtime, 2);
        });
        Run("obsolete queued and late callbacks cannot schedule reconnect", () =>
        {
            using var runtime = New(); var initial = Connected(runtime); int closed = 0, notifications = 0;
            runtime.ConnectionClosed += (_, _) => closed++; runtime.Notification += (_, _, _) => notifications++;
            initial.Client.EmitDisconnect("queued before replacement"); initial.Client.EmitRaw("queued");
            var replacement = Connected(runtime, "replacement.test");
            initial.Client.EmitDisconnect("late callback"); initial.Client.EmitRaw("late");
            Idle(runtime, 2); Check(runtime.IsConnected, "replacement remains connected");
            Check(closed == 0 && notifications == 0, "stale callback generation rejects dispatch");
            Check(!replacement.Token.IsCancellationRequested, "stale close cannot cancel current connection");
        });
        Console.WriteLine($"RECONNECT VERIFICATION: {passed} passed, {failed} failed, {assertions} assertions");
        foreach (var failure in Failures) Console.WriteLine("  " + failure);
        Environment.ExitCode = failed == 0 ? 0 : 1;
    }
}
