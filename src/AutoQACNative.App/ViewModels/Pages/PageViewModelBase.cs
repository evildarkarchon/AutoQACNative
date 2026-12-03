using AutoQACNative.Core.Domain;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AutoQACNative.App.ViewModels.Pages;

/// <summary>
/// Shared contract for the 5 Split Workbench page host ViewModels (ready for Slices 14–16).
/// </summary>
public abstract partial class PageViewModelBase : ObservableObject
{
    protected PageViewModelBase(
        NavigationSection section,
        string title,
        string emptyStateTitle,
        string emptyStateDescription,
        string emptyStateActionLabel)
    {
        Section = section;
        Title = title;
        EmptyStateTitle = emptyStateTitle;
        EmptyStateDescription = emptyStateDescription;
        EmptyStateActionLabel = emptyStateActionLabel;
    }

    public NavigationSection Section { get; }

    public string Title { get; }

    public string EmptyStateTitle { get; }

    public string EmptyStateDescription { get; }

    public string EmptyStateActionLabel { get; }

    [ObservableProperty]
    private TargetGame? _activeGame;

    [ObservableProperty]
    private string _activeGameDisplayName = string.Empty;

    [ObservableProperty]
    private string? _activeDataDirectory;

    [ObservableProperty]
    private bool _isRunActive;

    [ObservableProperty]
    private string _searchQuery = string.Empty;

    [ObservableProperty]
    private bool _hasContent;

    public bool ShowEmptyState => !HasContent;

    public event EventHandler? RefreshRequested;

    public event EventHandler<NavigationSection>? NavigationRequested;

    partial void OnHasContentChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowEmptyState));
    }

    public virtual void UpdateContext(
        TargetGame? game,
        string? gameDisplayName,
        string? activeDataDirectory)
    {
        ActiveGame = game;
        ActiveGameDisplayName = gameDisplayName ?? string.Empty;
        ActiveDataDirectory = activeDataDirectory;
    }

    public virtual void UpdateRunState(bool isRunActive)
    {
        IsRunActive = isRunActive;
        RefreshCommand.NotifyCanExecuteChanged();
        EmptyStateActionCommand.NotifyCanExecuteChanged();
    }

    public void ClearSearch()
    {
        SearchQuery = string.Empty;
    }

    [RelayCommand(CanExecute = nameof(CanRefresh))]
    protected virtual void Refresh()
    {
        RefreshRequested?.Invoke(this, EventArgs.Empty);
    }

    protected virtual bool CanRefresh() => !IsRunActive;

    [RelayCommand(CanExecute = nameof(CanExecuteEmptyStateAction))]
    protected virtual void EmptyStateAction()
    {
        OnEmptyStateAction();
    }

    protected virtual bool CanExecuteEmptyStateAction() => !IsRunActive;

    protected abstract void OnEmptyStateAction();

    protected void RequestNavigation(NavigationSection destination)
        => NavigationRequested?.Invoke(this, destination);
}
