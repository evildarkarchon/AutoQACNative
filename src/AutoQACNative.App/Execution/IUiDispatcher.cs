using Avalonia.Threading;

namespace AutoQACNative.App.Execution;

/// <summary>
/// Injectable UI-thread dispatcher abstraction so execution adapters and coordinators
/// can be unit-tested deterministically without a live Avalonia message loop.
/// </summary>
public interface IUiDispatcher
{
    bool CheckAccess();

    void Post(Action action, DispatcherPriority priority);
}

/// <summary>
/// Production <see cref="IUiDispatcher"/> backed by <see cref="Dispatcher.UIThread"/>.
/// </summary>
public sealed class AvaloniaUiDispatcher : IUiDispatcher
{
    public static AvaloniaUiDispatcher Instance { get; } = new();

    private AvaloniaUiDispatcher()
    {
    }

    public bool CheckAccess() => Dispatcher.UIThread.CheckAccess();

    public void Post(Action action, DispatcherPriority priority)
    {
        ArgumentNullException.ThrowIfNull(action);
        Dispatcher.UIThread.Post(action, priority);
    }
}
