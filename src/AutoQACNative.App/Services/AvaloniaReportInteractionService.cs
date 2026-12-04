using System.Globalization;
using AutoQACNative.Core.Abstractions;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using FluentAvalonia.UI.Controls;
using FluentIcons.Avalonia.Fluent;
using FluentIcons.Common;

namespace AutoQACNative.App.Services;

/// <summary>
/// Avalonia <see cref="TopLevel"/>-backed implementation of <see cref="IReportInteractionService"/>
/// providing clipboard copy, <see cref="IStorageProvider.SaveFilePickerAsync"/> exports, and
/// FluentAvalonia <see cref="FAContentDialog"/> confirmations for Clear History and Backup restore.
/// </summary>
public sealed class AvaloniaReportInteractionService : IReportInteractionService
{
    private readonly Func<TopLevel?> _topLevelProvider;
    private readonly Action<bool>? _modalDialogStateChanged;

    public AvaloniaReportInteractionService(
        Func<TopLevel?> topLevelProvider,
        Action<bool>? modalDialogStateChanged = null)
    {
        _topLevelProvider = topLevelProvider ?? throw new ArgumentNullException(nameof(topLevelProvider));
        _modalDialogStateChanged = modalDialogStateChanged;
    }

    public AvaloniaReportInteractionService(
        Visual owner,
        Action<bool>? modalDialogStateChanged = null)
        : this(
            () => TopLevel.GetTopLevel(owner ?? throw new ArgumentNullException(nameof(owner))),
            modalDialogStateChanged)
    {
    }

    /// <summary>
    /// Optional test/host override for clipboard writes. Defaults to <see cref="TopLevel.Clipboard"/>.
    /// </summary>
    public Func<string, CancellationToken, Task<bool>>? ClipboardTextSetter { get; set; }

    /// <summary>
    /// Optional test/host override for save-file picking. Defaults to <see cref="TopLevel.StorageProvider"/>.
    /// </summary>
    public Func<ReportSaveFileRequest, CancellationToken, Task<string?>>? SaveFilePathPicker { get; set; }

    /// <summary>
    /// Optional test/host override for confirmation dialogs (for example, Clear History).
    /// Defaults to a FluentAvalonia <see cref="FAContentDialog"/>.
    /// </summary>
    public Func<ReportConfirmationRequest, CancellationToken, Task<bool>>? ConfirmationDialogPresenter { get; set; }

    /// <summary>
    /// Optional test/host override for Backup restore confirmation dialogs.
    /// Defaults to a FluentAvalonia <see cref="FAContentDialog"/> displaying batched pre-flight checks.
    /// </summary>
    public Func<BackupRestorePlan, CancellationToken, Task<BackupRestoreConfirmationOptions?>>? BackupRestoreDialogPresenter { get; set; }

    public async Task<bool> CopyTextAsync(string text, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (ClipboardTextSetter is { } customSetter)
        {
            return await customSetter(text, cancellationToken);
        }

        try
        {
            var clipboard = _topLevelProvider()?.Clipboard;
            if (clipboard is null)
            {
                return false;
            }

            await clipboard.SetTextAsync(text);
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // Headless or restricted desktop environments may not provide a system clipboard.
            return false;
        }
    }

    public async Task<string?> PickSaveFilePathAsync(
        ReportSaveFileRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        if (SaveFilePathPicker is { } customPicker)
        {
            return await customPicker(request, cancellationToken);
        }

        var storageProvider = _topLevelProvider()?.StorageProvider;
        if (storageProvider is null || !storageProvider.CanSave)
        {
            return null;
        }

        var defaultExt = string.IsNullOrWhiteSpace(request.DefaultExtension)
            ? null
            : request.DefaultExtension.Trim().TrimStart('.');

        var file = await storageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = request.Title,
            SuggestedFileName = request.SuggestedFileName,
            DefaultExtension = defaultExt,
            ShowOverwritePrompt = true,
            FileTypeChoices =
            [
                new FilePickerFileType(request.FileTypeFilterName)
                {
                    Patterns = request.FileTypePatterns
                }
            ]
        });

        return file?.TryGetLocalPath();
    }

    public async Task<bool> ConfirmAsync(
        ReportConfirmationRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        _modalDialogStateChanged?.Invoke(true);
        try
        {
            if (ConfirmationDialogPresenter is { } presenter)
            {
                return await presenter(request, cancellationToken);
            }

            var dialog = new FAContentDialog
            {
                Title = request.Title,
                Content = new TextBlock
                {
                    Text = request.Message,
                    TextWrapping = TextWrapping.Wrap,
                    MaxWidth = 440
                },
                PrimaryButtonText = request.ConfirmButtonText,
                CloseButtonText = request.CancelButtonText,
                DefaultButton = request.IsDestructive
                    ? FAContentDialogButton.Close
                    : FAContentDialogButton.Primary
            };

            var topLevel = _topLevelProvider();
            var result = topLevel is not null
                ? await dialog.ShowAsync(topLevel)
                : await dialog.ShowAsync();

            return result == FAContentDialogResult.Primary;
        }
        finally
        {
            _modalDialogStateChanged?.Invoke(false);
        }
    }

    public async Task<BackupRestoreConfirmationOptions?> ConfirmBackupRestoreAsync(
        BackupRestorePlan plan,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        cancellationToken.ThrowIfCancellationRequested();

        _modalDialogStateChanged?.Invoke(true);
        try
        {
            if (BackupRestoreDialogPresenter is { } presenter)
            {
                return await presenter(plan, cancellationToken);
            }

            var dialog = BuildBackupRestoreDialog(plan);
            var topLevel = _topLevelProvider();
            var result = topLevel is not null
                ? await dialog.ShowAsync(topLevel)
                : await dialog.ShowAsync();

            if (!plan.CanRestoreAny || result != FAContentDialogResult.Primary)
            {
                return null;
            }

            return BuildConfirmationOptionsForPlan(plan);
        }
        finally
        {
            _modalDialogStateChanged?.Invoke(false);
        }
    }

    public static FAContentDialog BuildBackupRestoreDialog(BackupRestorePlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);

        var content = BuildBackupRestoreDialogContent(plan);
        if (!plan.CanRestoreAny)
        {
            var blockedTitle = plan.HasIntegrityFailures
                ? "Backup Restore Blocked"
                : "Backup Already Restored";

            return new FAContentDialog
            {
                Title = blockedTitle,
                Content = content,
                CloseButtonText = "OK",
                DefaultButton = FAContentDialogButton.Close
            };
        }

        return new FAContentDialog
        {
            Title = "Undo Whole Run (Restore Backup)?",
            Content = content,
            PrimaryButtonText = plan.RequiresConfirmation ? "Restore Anyway" : "Restore Backup",
            CloseButtonText = "Cancel",
            DefaultButton = plan.RequiresConfirmation
                ? FAContentDialogButton.Close
                : FAContentDialogButton.Primary
        };
    }

    public static BackupRestoreConfirmationOptions BuildConfirmationOptionsForPlan(BackupRestorePlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);

        var hasPathMismatch = plan.IsDataPathMismatch
            || plan.Warnings.Any(static w => w.Kind == BackupRestoreWarningKind.DataPathMismatch)
            || plan.Items.Any(static i => i.Warnings.Any(static w => w.Kind == BackupRestoreWarningKind.DataPathMismatch));

        var hasMissingTarget = plan.Warnings.Any(static w => w.Kind == BackupRestoreWarningKind.TargetFileMissing)
            || plan.Items.Any(static i => i.Warnings.Any(static w => w.Kind == BackupRestoreWarningKind.TargetFileMissing));

        var hasDrift = plan.Warnings.Any(static w => w.Kind == BackupRestoreWarningKind.Crc32Drift)
            || plan.Items.Any(static i => i.Warnings.Any(static w => w.Kind == BackupRestoreWarningKind.Crc32Drift));

        return new BackupRestoreConfirmationOptions
        {
            AllowDataPathMismatch = hasPathMismatch,
            AllowMissingTarget = hasMissingTarget,
            AllowOverwriteDrifted = hasDrift
        };
    }

    public static Control BuildBackupRestoreDialogContent(BackupRestorePlan plan)
    {
        var restorableCount = plan.Items.Count(static i => i.BackupIntegrityValid && !i.HasTargetAccessError && !i.IsNoOp);
        var noOpCount = plan.Items.Count(static i => i.IsNoOp);
        var integrityFailCount = plan.Items.Count(static i => i.HasIntegrityFailure);

        var stack = new StackPanel
        {
            Spacing = 10,
            MaxWidth = 480
        };

        string leadMessage;
        if (!plan.CanRestoreAny)
        {
            leadMessage = integrityFailCount > 0
                ? "Backup integrity verification failed for all Plugins in this run. Restore cannot proceed safely."
                : "All backed-up Plugins already match their pre-clean CRC-32 in the active Data directory.";
        }
        else
        {
            var noun = restorableCount == 1 ? "Plugin" : "Plugins";
            leadMessage = string.Create(
                CultureInfo.InvariantCulture,
                $"Restore {restorableCount} {noun} from this Backup run into '{plan.ActiveDataDirectory}'?");

            if (noOpCount > 0)
            {
                leadMessage += string.Create(
                    CultureInfo.InvariantCulture,
                    $" ({noOpCount} already match pre-clean CRC-32 and will be skipped.)");
            }
        }

        stack.Children.Add(new TextBlock
        {
            Text = leadMessage,
            TextWrapping = TextWrapping.Wrap
        });

        if (integrityFailCount > 0)
        {
            var integrityItems = plan.Items
                .Where(static i => i.HasIntegrityFailure)
                .Select(static i => $"{i.Entry.PluginFileName}: pre-clean CRC-32 verification failed (will not be restored).")
                .ToArray();

            stack.Children.Add(CreateDialogNoticeBlock(
                "Integrity Verification Failures",
                integrityItems,
                Symbol.ErrorCircle,
                "StatusErrorBackgroundBrush",
                "StatusErrorBorderBrush",
                "StatusErrorForegroundBrush"));
        }

        var batchedWarnings = CollectDistinctWarnings(plan);
        if (batchedWarnings.Count > 0)
        {
            stack.Children.Add(CreateDialogNoticeBlock(
                "Pre-Flight Restore Warnings",
                batchedWarnings,
                Symbol.Warning,
                "StatusWarningBackgroundBrush",
                "StatusWarningBorderBrush",
                "StatusWarningForegroundBrush"));
        }

        if (plan.MasterDependentAdvisories.Count > 0)
        {
            var advisories = plan.MasterDependentAdvisories
                .Select(static a => a.Message)
                .ToArray();

            stack.Children.Add(CreateDialogNoticeBlock(
                "Master-Dependent Advisory",
                advisories,
                Symbol.Info,
                "StatusDryRunBackgroundBrush",
                "StatusDryRunBorderBrush",
                "StatusDryRunForegroundBrush"));
        }

        return new ScrollViewer
        {
            MaxHeight = 420,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Content = stack
        };
    }

    private static List<string> CollectDistinctWarnings(BackupRestorePlan plan)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var messages = new List<string>();

        foreach (var warning in plan.Warnings)
        {
            if (warning.Kind == BackupRestoreWarningKind.BackupIntegrityFailed)
            {
                continue;
            }

            if (!string.IsNullOrWhiteSpace(warning.Message) && seen.Add(warning.Message))
            {
                messages.Add(warning.Message);
            }
        }

        foreach (var item in plan.Items)
        {
            foreach (var warning in item.Warnings)
            {
                if (warning.Kind == BackupRestoreWarningKind.BackupIntegrityFailed)
                {
                    continue;
                }

                if (!string.IsNullOrWhiteSpace(warning.Message) && seen.Add(warning.Message))
                {
                    messages.Add(warning.Message);
                }
            }
        }

        return messages;
    }

    private static Border CreateDialogNoticeBlock(
        string heading,
        IReadOnlyList<string> lines,
        Symbol iconSymbol,
        string backgroundResourceKey,
        string borderResourceKey,
        string foregroundResourceKey)
    {
        var icon = new SymbolIcon
        {
            Symbol = iconSymbol,
            IconVariant = IconVariant.Filled,
            FontSize = 14,
            VerticalAlignment = VerticalAlignment.Center
        };
        icon[!SymbolIcon.ForegroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension(foregroundResourceKey);
        AutomationProperties.SetAccessibilityView(icon, AccessibilityView.Raw);

        var headerText = new TextBlock
        {
            Text = heading,
            FontWeight = FontWeight.SemiBold,
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center
        };
        headerText[!TextBlock.ForegroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension(foregroundResourceKey);

        var headerRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Children = { icon, headerText }
        };

        var body = new StackPanel
        {
            Spacing = 4,
            Children = { headerRow }
        };

        foreach (var line in lines)
        {
            var itemText = new TextBlock
            {
                Text = $"• {line}",
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap
            };
            itemText[!TextBlock.ForegroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension(foregroundResourceKey);
            body.Children.Add(itemText);
        }

        var border = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(10, 8),
            Child = body
        };
        border[!Border.BackgroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension(backgroundResourceKey);
        border[!Border.BorderBrushProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension(borderResourceKey);
        return border;
    }
}
