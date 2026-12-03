namespace AutoQACNative.App.ViewModels;

/// <summary>
/// Exception-safe fire-and-forget helper for ViewModel property-change callbacks so
/// background persistence or advisory LOOT loads never leak TaskScheduler.UnobservedTaskException
/// while preserving the caller's UI SynchronizationContext.
/// </summary>
internal static class ViewModelTaskHelpers
{
    public static void FireAndForgetSafe(Func<Task> action, Action<Exception>? onError = null)
    {
        ArgumentNullException.ThrowIfNull(action);
        _ = ExecuteAsync(action, onError);
    }

    private static async Task ExecuteAsync(Func<Task> action, Action<Exception>? onError)
    {
        try
        {
            await action();
        }
        catch (OperationCanceledException)
        {
            // Expected on cancellation or shutdown.
        }
        catch (Exception ex)
        {
            onError?.Invoke(ex);
        }
    }
}
