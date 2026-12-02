using System.IO.Hashing;
using System.Text;
using AutoQACNative.Core.Abstractions;

namespace AutoQACNative.Core.Runtime;

/// <summary>
/// Crash-safe atomic file writer and durable file-copy helpers using same-directory temporary files
/// with WriteThrough flush followed by atomic replace (<see cref="File.Move(string, string, bool)"/>).
/// </summary>
internal static class AtomicFileWriter
{
    private const int DefaultStreamBufferSize = 65_536;
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public static Task WriteAllTextUtf8Async(
        string targetPath,
        string content,
        CancellationToken cancellationToken = default)
        => WriteAllBytesAsync(targetPath, Utf8NoBom.GetBytes(content), cancellationToken);

    public static async Task WriteAllBytesAsync(
        string targetPath,
        byte[] payload,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetPath);
        ArgumentNullException.ThrowIfNull(payload);

        var directory = Path.GetDirectoryName(targetPath)
            ?? throw new InvalidOperationException($"Target path '{targetPath}' has no parent directory.");
        Directory.CreateDirectory(directory);

        var tempPath = Path.Combine(directory, $"{Path.GetFileName(targetPath)}.tmp.{Guid.NewGuid():N}");
        try
        {
            await using (var stream = new FileStream(
                tempPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 16_384,
                FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await stream.WriteAsync(payload, cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
                stream.Flush(flushToDisk: true);
            }

            File.Move(tempPath, targetPath, overwrite: true);
        }
        finally
        {
            TryDeleteFile(tempPath);
        }
    }

    public static async Task<(long BytesCopied, uint Crc32)> CopyFileDurableWithCrc32Async(
        string sourcePath,
        string destinationPath,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);

        var directory = Path.GetDirectoryName(destinationPath)
            ?? throw new InvalidOperationException($"Destination path '{destinationPath}' has no parent directory.");
        Directory.CreateDirectory(directory);

        var buffer = new byte[DefaultStreamBufferSize];
        var crc = new Crc32();
        long totalBytes = 0;

        await using var source = new FileStream(
            sourcePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete,
            bufferSize: DefaultStreamBufferSize,
            FileOptions.Asynchronous | FileOptions.SequentialScan);

        await using var destination = new FileStream(
            destinationPath,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None,
            bufferSize: DefaultStreamBufferSize,
            FileOptions.Asynchronous | FileOptions.WriteThrough);

        int bytesRead;
        while ((bytesRead = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            var chunk = buffer.AsMemory(0, bytesRead);
            crc.Append(chunk.Span);
            await destination.WriteAsync(chunk, cancellationToken).ConfigureAwait(false);
            totalBytes += bytesRead;
        }

        await destination.FlushAsync(cancellationToken).ConfigureAwait(false);
        destination.Flush(flushToDisk: true);

        return (totalBytes, crc.GetCurrentHashAsUInt32());
    }

    public static async Task<(long BytesCopied, uint VerifiedCrc32)> CopyFileVerifiedAtomicAsync(
        string sourcePath,
        string destinationPath,
        uint expectedCrc32,
        string tempInfix,
        IAtomicFileMover atomicFileMover,
        CancellationToken cancellationToken = default)
    {
        var directory = Path.GetDirectoryName(destinationPath)
            ?? throw new InvalidOperationException($"Destination path '{destinationPath}' has no parent directory.");
        var fileName = Path.GetFileName(destinationPath);
        Directory.CreateDirectory(directory);

        var tempPath = BuildPluginTempFilePath(directory, fileName, tempInfix);
        try
        {
            var (bytesCopied, copiedCrc32) = await CopyFileDurableWithCrc32Async(
                sourcePath,
                tempPath,
                cancellationToken).ConfigureAwait(false);

            if (copiedCrc32 != expectedCrc32)
            {
                throw new InvalidDataException(
                    $"CRC-32 mismatch while copying '{fileName}': expected 0x{expectedCrc32:X8}, copied 0x{copiedCrc32:X8}.");
            }

            atomicFileMover.MoveOverwrite(tempPath, destinationPath);
            return (bytesCopied, copiedCrc32);
        }
        finally
        {
            TryDeleteFile(tempPath);
        }
    }

    public static string ResolveExactFileNameOnDisk(string directory, string fallbackFileName)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
        {
            return fallbackFileName;
        }

        try
        {
            foreach (var candidate in Directory.EnumerateFiles(directory, fallbackFileName, SearchOption.TopDirectoryOnly))
            {
                var actualName = Path.GetFileName(candidate);
                if (actualName.Equals(fallbackFileName, StringComparison.OrdinalIgnoreCase))
                {
                    return actualName;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Fall back to canonical filename if enumeration fails.
        }

        return fallbackFileName;
    }

    public static async Task WriteStreamDurableAsync(
        string filePath,
        Func<Stream, CancellationToken, Task> writer,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentNullException.ThrowIfNull(writer);

        var directory = Path.GetDirectoryName(filePath)
            ?? throw new InvalidOperationException($"File path '{filePath}' has no parent directory.");
        Directory.CreateDirectory(directory);

        await using var stream = new FileStream(
            filePath,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None,
            bufferSize: DefaultStreamBufferSize,
            FileOptions.Asynchronous | FileOptions.WriteThrough);

        await writer(stream, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        stream.Flush(flushToDisk: true);
    }

    public static bool IsFileReadOnly(string filePath)
        => File.Exists(filePath) && (File.GetAttributes(filePath) & FileAttributes.ReadOnly) != 0;

    public static string BuildPluginTempFilePath(string directory, string pluginFileName, string infix = "autoqac.tmp")
        => Path.Combine(directory, $"{pluginFileName}.{infix}.{Guid.NewGuid().ToString("N")[..8]}");

    public static void TryDeleteFile(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return;
        }

        try
        {
            File.Delete(filePath);
        }
        catch (IOException)
        {
            // Best-effort cleanup of abandoned temp file.
        }
        catch (UnauthorizedAccessException)
        {
            // Best-effort cleanup of abandoned temp file.
        }
    }

    public static void TryDeleteDirectoryRecursive(string? directoryPath)
    {
        if (string.IsNullOrWhiteSpace(directoryPath) || !Directory.Exists(directoryPath))
        {
            return;
        }

        try
        {
            Directory.Delete(directoryPath, recursive: true);
        }
        catch (IOException)
        {
            // Best-effort cleanup of temporary directory.
        }
        catch (UnauthorizedAccessException)
        {
            // Best-effort cleanup of temporary directory.
        }
    }
}
