using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Principal;
using Arvi.Windows.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Arvi.Chat.Tests.Lifecycle;

[TestClass]
public sealed class SingleInstanceTests
{
    [TestMethod]
    public void AbandonedOwnershipCanBeRecovered()
    {
        var id = Guid.NewGuid().ToString("N");
        using var identity = WindowsIdentity.GetCurrent();
        using var process = Process.GetCurrentProcess();
        var name = $"{id}.{identity.User!.Value}.{process.SessionId}";
        var scope = new NamedWaitHandleOptions { CurrentUserOnly = true, CurrentSessionOnly = true };
        using var anchor = new Mutex(false, name, scope, out _);
        var thread = new Thread(() =>
        {
            using var owner = new Mutex(false, name, scope, out _);
            owner.WaitOne();
        });
        thread.Start();
        thread.Join();

        using var replacement = new SingleInstanceService(id);
        Assert.IsTrue(replacement.IsPrimary);
    }

    [TestMethod]
    public void SecondaryRetriesUntilListenerStartsAndOwnershipCanBeReacquired()
    {
        var id = Guid.NewGuid().ToString("N");
        using var primary = new SingleInstanceService(id);
        Assert.IsTrue(primary.IsPrimary);
        using var cancellation = new CancellationTokenSource();
        var secondary = Task.Run(async () =>
        {
            using var instance = new SingleInstanceService(id);
            Assert.IsFalse(instance.IsPrimary);
            return await instance.ActivatePrimaryAsync();
        });

        var listener = primary.ListenAsync(_ => Task.FromResult(true), cancellation.Token);
        try { Assert.IsTrue(secondary.GetAwaiter().GetResult()); }
        finally
        {
            cancellation.Cancel();
            try { listener.GetAwaiter().GetResult(); }
            catch (OperationCanceledException) { }
        }

        primary.Dispose();
        Assert.IsTrue(Task.Run(() =>
        {
            using var replacement = new SingleInstanceService(id);
            return replacement.IsPrimary;
        }).GetAwaiter().GetResult());
    }

    [TestMethod]
    public void ProtocolRejectsInvalidMessagesAndAcceptsRepeatedActivation()
    {
        var id = Guid.NewGuid().ToString("N");
        using var primary = new SingleInstanceService(id);
        using var identity = WindowsIdentity.GetCurrent();
        using var process = Process.GetCurrentProcess();
        var name = $"{id}.{identity.User!.Value}.{process.SessionId}";
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var activations = 0;
        var server = primary.ListenAsync(_ => { activations++; return Task.FromResult(true); }, cancellation.Token);
        try
        {
            Task.Run(async () =>
            {
                foreach (var (bytes, expected) in new (byte[], byte)[]
                    { ([2, 1], 0), ([1, 2], 0), ([1], 0), ([1, 1, 0], 0), ([1, 1], 1), ([1, 1], 1) })
                {
                    using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut,
                        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    await pipe.ConnectAsync(cancellation.Token);
                    await pipe.WriteAsync(bytes, cancellation.Token);
                    var response = new byte[1];
                    Assert.AreEqual(1, await pipe.ReadAsync(response, cancellation.Token));
                    Assert.AreEqual(expected, response[0]);
                    pipe.Dispose();
                    await Task.Delay(40, cancellation.Token);
                }
            }).GetAwaiter().GetResult();
            Assert.AreEqual(2, activations);
        }
        finally
        {
            cancellation.Cancel();
            try { server.GetAwaiter().GetResult(); }
            catch (OperationCanceledException) { }
        }
    }
}
