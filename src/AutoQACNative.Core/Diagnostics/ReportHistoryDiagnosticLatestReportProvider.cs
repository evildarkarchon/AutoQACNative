using System.Text.Json;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace AutoQACNative.Core.Diagnostics;

/// <summary>
/// Bridges <see cref="IDiagnosticBundleService"/> to <see cref="IReportHistoryService"/> and
/// <see cref="IJsonReportFormatter"/>, providing the latest persisted Cleaning Report JSON
/// re-truncated to the bundle's uncompressed byte cap and failing open cleanly on I/O or parse errors.
/// </summary>
public sealed class ReportHistoryDiagnosticLatestReportProvider : IDiagnosticLatestReportProvider
{
    private const string DefaultReportFileName = "latest-report.json";

    private readonly IReportHistoryService _reportHistoryService;
    private readonly IJsonReportFormatter _jsonReportFormatter;
    private readonly ILogger<ReportHistoryDiagnosticLatestReportProvider> _logger;

    public ReportHistoryDiagnosticLatestReportProvider(
        IReportHistoryService reportHistoryService,
        IJsonReportFormatter jsonReportFormatter,
        ILogger<ReportHistoryDiagnosticLatestReportProvider>? logger = null)
    {
        _reportHistoryService = reportHistoryService ?? throw new ArgumentNullException(nameof(reportHistoryService));
        _jsonReportFormatter = jsonReportFormatter ?? throw new ArgumentNullException(nameof(jsonReportFormatter));
        _logger = logger ?? NullLogger<ReportHistoryDiagnosticLatestReportProvider>.Instance;
    }

    public async Task<DiagnosticLatestReportPayload?> GetLatestReportJsonAsync(
        TargetGame targetGame,
        int maxUncompressedBytes,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxUncompressedBytes);

        try
        {
            var latest = await _reportHistoryService
                .GetLatestReportAsync(targetGame, cancellationToken)
                .ConfigureAwait(false);

            if (latest is null)
            {
                return null;
            }

            cancellationToken.ThrowIfCancellationRequested();

            var formatted = _jsonReportFormatter.FormatDocument(latest.Document, maxUncompressedBytes);
            var fileName = string.IsNullOrWhiteSpace(latest.FileName)
                ? DefaultReportFileName
                : latest.FileName;

            return new DiagnosticLatestReportPayload(
                FileName: fileName,
                JsonContent: formatted.Json,
                RecordsTruncated: formatted.RecordsTruncated);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
        {
            _logger.LogWarning(
                ex,
                "Failed to load or truncate latest persisted Cleaning Report for {TargetGame} during Diagnostic Bundle export.",
                targetGame);
            return null;
        }
    }
}
