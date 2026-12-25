using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Security.Principal;

namespace Arvi.Windows.Services;

[SupportedOSPlatform("windows")]
public sealed class SingleInstanceService : IDisposable
{
    private readonly Mutex _mutex;
    private readonly string _name;
    private bool _ownsMutex;
    private bool _disposed;

    // Construct and dispose on the same UI thread.
    public SingleInstanceService(string applicationId = "Arvi.AI.6ac76ce2")
    {
        using var identity = WindowsIdentity.GetCurrent();
        using var process = Process.GetCurrentProcess();
        _name = $"{applicationId}.{identity.User!.Value}.{process.SessionId}";
        _mutex = new Mutex(false, _name, new NamedWaitHandleOptions { CurrentUserOnly = true, CurrentSessionOnly = true }, out _);
        try { _ownsMutex = _mutex.WaitOne(0); }
        catch (AbandonedMutexException) { _ownsMutex = true; }
        catch { _mutex.Dispose(); throw; }
    }

    public bool IsPrimary => _ownsMutex;

    public async Task ListenAsync(Func<CancellationToken, Task<bool>> activate, CancellationToken stopping,
                                   Action<bool>? availability = null, Action<int>? diagnostic = null)
    {
        if (!IsPrimary)
            throw new InvalidOperationException("Only the primary instance can listen.");

        while (!stopping.IsCancellationRequested)
        {
            try
            {
                using var pipe = new NamedPipeServerStream(_name, PipeDirection.InOut, 1,
                    PipeTransmissionMode.Message, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                availability?.Invoke(true);
                await pipe.WaitForConnectionAsync(stopping).ConfigureAwait(false);
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stopping);
                deadline.CancelAfter(TimeSpan.FromSeconds(2));
                var request = new byte[3];
                var count = await pipe.ReadAsync(request, deadline.Token).ConfigureAwait(false);
                var accepted = count == 2 && pipe.IsMessageComplete && request[0] == 1 && request[1] == 1
                    && !stopping.IsCancellationRequested && await activate(deadline.Token).ConfigureAwait(false);
                if (!accepted) diagnostic?.Invoke(158);
                await pipe.WriteAsync(new byte[] { accepted ? (byte)1 : (byte)0 }, deadline.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!stopping.IsCancellationRequested) { }
            catch (IOException) when (!stopping.IsCancellationRequested)
            {
                availability?.Invoke(false);
                diagnostic?.Invoke(159);
                await Task.Delay(100, stopping).ConfigureAwait(false);
            }
        }
    }

    public async Task<bool> ActivatePrimaryAsync(CancellationToken cancellationToken = default)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            while (true)
            {
                using var pipe = new NamedPipeClientStream(".", _name, PipeDirection.InOut,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                try
                {
                    await pipe.ConnectAsync(400, deadline.Token).ConfigureAwait(false);
                    await pipe.WriteAsync(new byte[] { 1, 1 }, deadline.Token).ConfigureAwait(false);
                    var reply = new byte[1];
                    if (await pipe.ReadAsync(reply, deadline.Token).ConfigureAwait(false) == 1)
                        return reply[0] == 1;
                }
                catch (TimeoutException) { }
                catch (IOException) { }
                await Task.Delay(80, deadline.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return false;
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        if (_ownsMutex)
        {
            _mutex.ReleaseMutex();
            _ownsMutex = false;
        }
        _mutex.Dispose();
        _disposed = true;
    }
}
