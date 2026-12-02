using System.Text;

namespace AutoQACNative.Core.Runtime;

/// <summary>
/// Crash-safe atomic file writer using a same-directory temporary file with WriteThrough flush
/// followed by atomic replace (<see cref="File.Move(string, string, bool)"/>).
/// </summary>
internal static class AtomicFileWriter
{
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
            if (File.Exists(tempPath))
            {
                try
                {
                    File.Delete(tempPath);
                }
                catch (IOException)
                {
                    // Best-effort cleanup of abandoned temp file.
                }
            }
        }
    }
}
