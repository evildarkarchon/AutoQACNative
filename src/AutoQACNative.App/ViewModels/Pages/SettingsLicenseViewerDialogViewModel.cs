using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AutoQACNative.App.ViewModels.Pages;

/// <summary>
/// ViewModel for the embedded LICENSE and THIRD-PARTY-NOTICES.txt viewer dialog launched from
/// Settings -> About &amp; Licenses. Supports graceful fallback when a notice file is not yet
/// packaged alongside a local development binary.
/// </summary>
public sealed partial class SettingsLicenseViewerDialogViewModel : ObservableObject
{
    private readonly Action<string>? _openFileExternally;
    private readonly Action<Uri>? _openFallbackUrl;
    private readonly Func<string, CancellationToken, Task<bool>>? _copyTextAsync;

    public SettingsLicenseViewerDialogViewModel(
        string documentTitle,
        string expectedFilePath,
        string content,
        bool fileExistsOnDisk,
        Uri? fallbackUrl = null,
        string? fallbackLinkLabel = null,
        Action<string>? openFileExternally = null,
        Action<Uri>? openFallbackUrl = null,
        Func<string, CancellationToken, Task<bool>>? copyTextAsync = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(documentTitle);
        ArgumentException.ThrowIfNullOrWhiteSpace(expectedFilePath);

        DocumentTitle = documentTitle;
        ExpectedFilePath = expectedFilePath;
        Content = content ?? string.Empty;
        FileExistsOnDisk = fileExistsOnDisk;
        FallbackUrl = fallbackUrl;
        FallbackLinkLabel = string.IsNullOrWhiteSpace(fallbackLinkLabel)
            ? "View on GitHub"
            : fallbackLinkLabel.Trim();
        _openFileExternally = openFileExternally;
        _openFallbackUrl = openFallbackUrl;
        _copyTextAsync = copyTextAsync;
    }

    public string DocumentTitle { get; }

    public string ExpectedFilePath { get; }

    public string Content { get; }

    public bool FileExistsOnDisk { get; }

    public bool IsFallbackContent => !FileExistsOnDisk;

    public Uri? FallbackUrl { get; }

    public string FallbackLinkLabel { get; }

    public bool CanOpenExternally => FileExistsOnDisk && _openFileExternally is not null;

    public bool CanOpenFallbackUrl => FallbackUrl is not null && _openFallbackUrl is not null;

    public bool CanCopyContent => !string.IsNullOrWhiteSpace(Content) && _copyTextAsync is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActionStatus))]
    private string? _actionStatusMessage;

    public bool HasActionStatus => !string.IsNullOrWhiteSpace(ActionStatusMessage);

    [RelayCommand(CanExecute = nameof(CanOpenExternally))]
    private void OpenExternally()
    {
        if (!CanOpenExternally)
        {
            return;
        }

        try
        {
            _openFileExternally!(ExpectedFilePath);
        }
        catch (Exception ex)
        {
            ActionStatusMessage = $"Could not open file externally: {ex.Message}";
        }
    }

    [RelayCommand(CanExecute = nameof(CanOpenFallbackUrl))]
    private void OpenFallbackUrl()
    {
        if (!CanOpenFallbackUrl)
        {
            return;
        }

        try
        {
            _openFallbackUrl!(FallbackUrl!);
        }
        catch (Exception ex)
        {
            ActionStatusMessage = $"Could not open link: {ex.Message}";
        }
    }

    [RelayCommand(CanExecute = nameof(CanCopyContent))]
    private async Task CopyContentAsync(CancellationToken cancellationToken = default)
    {
        if (!CanCopyContent)
        {
            return;
        }

        try
        {
            var copied = await _copyTextAsync!(Content, cancellationToken);
            ActionStatusMessage = copied
                ? $"Copied {DocumentTitle} text to clipboard."
                : "Clipboard is unavailable in this environment.";
        }
        catch (OperationCanceledException)
        {
            // Expected on cancellation.
        }
        catch (Exception ex)
        {
            ActionStatusMessage = $"Could not copy text: {ex.Message}";
        }
    }
}
