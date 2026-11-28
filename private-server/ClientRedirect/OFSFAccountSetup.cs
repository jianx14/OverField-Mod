namespace OverField.PrivateServer;

// Network login requests run off-thread. The main thread observes IsRequested and
// opens the registration overlay, then releases login only after the file exists.
internal sealed class OFSFAccountSetup : IDisposable
{
    private readonly object sync = new();
    private readonly string accountPath;
    private readonly Func<Task<LocalLoginResult>> authenticate;
    private TaskCompletionSource<bool>? pending;
    private bool disposed;
    private LocalLoginResult? firstLogin;

    public OFSFAccountSetup(string accountPath, Func<Task<LocalLoginResult>> authenticate)
        => (this.accountPath, this.authenticate) = (accountPath, authenticate);

    public bool IsRequested { get { lock (sync) return pending != null; } }

    public async Task<LocalLoginResult> LoginAsync()
    {
        Task? wait = null;
        lock (sync)
        {
            if (disposed) throw new ObjectDisposedException(nameof(OFSFAccountSetup));
            if (!File.Exists(accountPath))
            {
                pending ??= new(TaskCreationOptions.RunContinuationsAsynchronously);
                wait = pending.Task;
            }
        }
        if (wait != null) await wait.ConfigureAwait(false);
        lock (sync)
        {
            if (disposed) throw new ObjectDisposedException(nameof(OFSFAccountSetup));
            if (firstLogin != null) { var result = firstLogin; firstLogin = null; return result; }
        }
        return await authenticate().ConfigureAwait(false);
    }

    public void UseFirstLogin(LocalLoginResult result)
    {
        lock (sync) { if (!disposed) firstLogin = result; }
    }

    public bool Complete()
    {
        TaskCompletionSource<bool>? completion;
        lock (sync)
        {
            if (disposed || !File.Exists(accountPath)) return false;
            completion = pending; pending = null;
        }
        completion?.TrySetResult(true);
        return true;
    }

    public void Cancel()
    {
        TaskCompletionSource<bool>? completion;
        lock (sync) { completion = pending; pending = null; firstLogin = null; }
        completion?.TrySetCanceled();
    }

    public void Dispose()
    {
        lock (sync) disposed = true;
        Cancel();
    }
}
