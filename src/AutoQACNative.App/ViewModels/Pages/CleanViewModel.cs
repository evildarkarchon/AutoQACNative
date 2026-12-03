using AutoQACNative.Core.Settings;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AutoQACNative.App.ViewModels.Pages;

/// <summary>
/// View host ViewModel for the Clean (Cleaning Queue &amp; Plugin Inspector) workbench view.
/// </summary>
public sealed partial class CleanViewModel : PageViewModelBase
{
    public CleanViewModel()
        : base(
            NavigationSection.Clean,
            title: "Clean",
            emptyStateTitle: "No Plugins Loaded",
            emptyStateDescription: "Select a detected Target Game installation or configure a Data/ override in Settings to inspect your Cleaning Queue.",
            emptyStateActionLabel: "Open Settings")
    {
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsInspectorEffectivelyVisible))]
    private bool _isInspectorExpanded = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsInspectorEffectivelyVisible))]
    private bool _isInspectorCollapsedByWidth;

    [ObservableProperty]
    private double _inspectorWidth = UiPreferences.DefaultInspectorWidth;

    [ObservableProperty]
    private int _queuedPluginCount;

    [ObservableProperty]
    private string _selectedFilter = "All";

    /// <summary>
    /// True only when the user wants the Inspector open AND the window width is at or above the 1024-DIP breakpoint.
    /// </summary>
    public bool IsInspectorEffectivelyVisible => IsInspectorExpanded && !IsInspectorCollapsedByWidth;

    public void ApplyResponsiveInspectorCollapse(bool collapsedByWidth)
    {
        IsInspectorCollapsedByWidth = collapsedByWidth;
    }

    public void ApplyUiPreferences(UiPreferences preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        var normalized = preferences.Normalize();
        IsInspectorExpanded = normalized.InspectorExpanded;
        InspectorWidth = normalized.InspectorWidth;
    }

    [RelayCommand]
    private void ToggleInspector()
    {
        if (!IsInspectorCollapsedByWidth)
        {
            IsInspectorExpanded = !IsInspectorExpanded;
        }
    }

    protected override void OnEmptyStateAction()
    {
        RequestNavigation(NavigationSection.Settings);
    }
}
