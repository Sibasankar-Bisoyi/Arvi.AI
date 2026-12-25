using System.Windows;
using System.Windows.Threading;
using Microsoft.Extensions.Logging;

namespace Arvi.Desktop.Services;

public sealed class GlobalExceptionHandler(ILogger<GlobalExceptionHandler> logger, ErrorDialogService dialogs) : IDisposable
{
    private System.Windows.Application? _application;
    private Func<Task>? _fatalShutdown;
    private Action? _blockOperations;
    private int _handlingFatal;

    public void Attach(System.Windows.Application application, Func<Task> fatalShutdown, Action? blockOperations = null)
    {
        if (_application is not null)
            return;
        _application = application;
        _fatalShutdown = fatalShutdown;
        _blockOperations = blockOperations;
        application.DispatcherUnhandledException += DispatcherFailure;
        AppDomain.CurrentDomain.UnhandledException += ProcessFailure;
        TaskScheduler.UnobservedTaskException += TaskFailure;
    }

    private async void DispatcherFailure(object sender, DispatcherUnhandledExceptionEventArgs args)
    {
        // Only failures explicitly recovered at their operation boundary can continue.
        if (ExceptionPolicy.Classify(args.Exception) != FailureDisposition.Fatal)
            return;
        args.Handled = true;
        if (Interlocked.Exchange(ref _handlingFatal, 1) != 0)
            return;

        var reference = Guid.NewGuid();
        try { logger.LogCritical(130, args.Exception, "Unexpected dispatcher failure {Reference}", reference); }
        catch { System.Diagnostics.Debug.WriteLine("Arvi.AI encountered a fatal UI failure."); }

        try { _blockOperations?.Invoke(); dialogs.Show("Arvi.AI encountered an unexpected error", "The application cannot safely continue and needs to close.",
                           reference, fatal: true); }
        finally
        {
            try { if (_fatalShutdown is { } shutdown) await shutdown(); }
            catch { _application?.Shutdown(1); }
        }
    }

    private void ProcessFailure(object sender, UnhandledExceptionEventArgs args)
    {
        try { logger.LogCritical(131, args.ExceptionObject as Exception, "Unhandled process failure {StateCode}", args.IsTerminating ? 1 : 0); }
        catch { System.Diagnostics.Debug.WriteLine("Arvi.AI encountered an unhandled process failure."); }
    }

    private void TaskFailure(object? sender, UnobservedTaskExceptionEventArgs args)
    {
        try { logger.LogError(132, args.Exception, "Unobserved task failure"); }
        catch { System.Diagnostics.Debug.WriteLine("Arvi.AI encountered an unobserved task failure."); }
        finally { args.SetObserved(); }
    }

    public void Dispose()
    {
        if (_application is not { } application)
            return;
        application.DispatcherUnhandledException -= DispatcherFailure;
        AppDomain.CurrentDomain.UnhandledException -= ProcessFailure;
        TaskScheduler.UnobservedTaskException -= TaskFailure;
        _application = null;
    }
}
