using AutoQACNative.Core.Abstractions;

namespace AutoQACNative.Core.Runtime;

/// <summary>
/// Default ADR-0003 atomic file mover delegating strictly to <see cref="File.Move(string, string, bool)"/>
/// with <c>overwrite: true</c> (<c>MoveFileExW</c> + <c>MOVEFILE_REPLACE_EXISTING</c>).
/// </summary>
public sealed class SystemAtomicFileMover : IAtomicFileMover
{
    public static SystemAtomicFileMover Instance { get; } = new();

    public void MoveOverwrite(string sourceFilePath, string destinationFilePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceFilePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationFilePath);
        File.Move(sourceFilePath, destinationFilePath, overwrite: true);
    }
}
