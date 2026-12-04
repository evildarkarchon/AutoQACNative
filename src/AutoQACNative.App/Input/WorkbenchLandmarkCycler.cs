using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;

namespace AutoQACNative.App.Input;

/// <summary>
/// Canonical major Split Workbench landmark panes cycled via <c>F6</c> / <c>Shift+F6</c>.
/// </summary>
public enum WorkbenchLandmarkId
{
    LeftRail = 0,
    TopRibbon = 1,
    MainContent = 2,
    Inspector = 3,
    LiveLogDrawer = 4
}

/// <summary>
/// Cycles keyboard focus forward (<c>F6</c>) and backward (<c>Shift+F6</c>) across registered visible landmarks.
/// </summary>
public interface ILandmarkFocusCycler
{
    void RegisterLandmark(
        WorkbenchLandmarkId landmarkId,
        Control container,
        Func<IInputElement?>? focusTargetProvider = null);

    void UnregisterLandmark(WorkbenchLandmarkId landmarkId);

    bool Cycle(bool forward);
}

/// <summary>
/// Default implementation of <see cref="ILandmarkFocusCycler"/> honoring canonical landmark order and skipping hidden/disabled panes.
/// </summary>
public sealed class WorkbenchLandmarkCycler : ILandmarkFocusCycler
{
    private static readonly WorkbenchLandmarkId[] CanonicalOrder =
    [
        WorkbenchLandmarkId.LeftRail,
        WorkbenchLandmarkId.TopRibbon,
        WorkbenchLandmarkId.MainContent,
        WorkbenchLandmarkId.Inspector,
        WorkbenchLandmarkId.LiveLogDrawer
    ];

    private readonly Dictionary<WorkbenchLandmarkId, LandmarkEntry> _entries = [];

    public void RegisterLandmark(
        WorkbenchLandmarkId landmarkId,
        Control container,
        Func<IInputElement?>? focusTargetProvider = null)
    {
        ArgumentNullException.ThrowIfNull(container);
        _entries[landmarkId] = new LandmarkEntry(landmarkId, container, focusTargetProvider);
    }

    public void UnregisterLandmark(WorkbenchLandmarkId landmarkId) => _entries.Remove(landmarkId);

    public bool Cycle(bool forward)
    {
        var activeLandmarks = new List<(LandmarkEntry Entry, IInputElement Target)>(CanonicalOrder.Length);

        foreach (var id in CanonicalOrder)
        {
            if (!_entries.TryGetValue(id, out var entry) || !IsContainerAvailable(entry.Container))
            {
                continue;
            }

            var target = ResolveFocusTarget(entry);
            if (target is not null)
            {
                activeLandmarks.Add((entry, target));
            }
        }

        if (activeLandmarks.Count == 0)
        {
            return false;
        }

        var currentIndex = FindFocusedLandmarkIndex(activeLandmarks);
        int nextIndex;
        if (currentIndex < 0)
        {
            nextIndex = forward ? 0 : activeLandmarks.Count - 1;
        }
        else
        {
            nextIndex = forward
                ? (currentIndex + 1) % activeLandmarks.Count
                : (currentIndex - 1 + activeLandmarks.Count) % activeLandmarks.Count;
        }

        return activeLandmarks[nextIndex].Target.Focus(NavigationMethod.Tab);
    }

    private static int FindFocusedLandmarkIndex(List<(LandmarkEntry Entry, IInputElement Target)> landmarks)
    {
        var bestIndex = -1;
        for (var i = 0; i < landmarks.Count; i++)
        {
            var (entry, target) = landmarks[i];
            if (!entry.Container.IsKeyboardFocusWithin && !target.IsFocused)
            {
                continue;
            }

            if (bestIndex < 0 || landmarks[bestIndex].Entry.Container.IsVisualAncestorOf(entry.Container))
            {
                bestIndex = i;
            }
        }

        return bestIndex;
    }

    private static bool IsContainerAvailable(Control container)
        => container.IsVisible && container.IsEffectivelyVisible && container.IsEffectivelyEnabled;

    private static IInputElement? ResolveFocusTarget(LandmarkEntry entry)
    {
        if (entry.FocusTargetProvider is not null)
        {
            var supplied = entry.FocusTargetProvider();
            if (IsFocusableTarget(supplied))
            {
                return supplied;
            }
        }

        if (IsFocusableTarget(entry.Container))
        {
            return entry.Container;
        }

        foreach (var descendant in entry.Container.GetVisualDescendants())
        {
            if (descendant is IInputElement input && IsFocusableTarget(input))
            {
                return input;
            }
        }

        return null;
    }

    private static bool IsFocusableTarget(IInputElement? element)
    {
        if (element is null || !element.Focusable || !element.IsEffectivelyEnabled)
        {
            return false;
        }

        return element is not Control control || (control.IsVisible && control.IsEffectivelyVisible);
    }

    private sealed record LandmarkEntry(
        WorkbenchLandmarkId Id,
        Control Container,
        Func<IInputElement?>? FocusTargetProvider);
}
