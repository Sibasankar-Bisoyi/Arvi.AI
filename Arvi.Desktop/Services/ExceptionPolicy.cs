namespace Arvi.Desktop.Services;

public enum FailureDisposition { Cancellation, Validation, Recoverable, Degraded, Fatal }

public static class ExceptionPolicy
{
    public static FailureDisposition Classify(Exception error, FailureDisposition? operationRecovery = null,
                                               bool cancellationRequested = false)
    {
        if (error is OperationCanceledException && cancellationRequested)
            return FailureDisposition.Cancellation;

        // The caller must establish a valid recovery boundary before continuing.
        return operationRecovery is FailureDisposition.Validation or FailureDisposition.Recoverable or FailureDisposition.Degraded
            ? operationRecovery.Value
            : FailureDisposition.Fatal;
    }
}
