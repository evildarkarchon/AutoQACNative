namespace AutoQACNative.Core.Abstractions;

/// <summary>
/// OS-boundary atomic file replacement abstraction implementing ADR-0003:
/// <see cref="File.Move(string, string, bool)"/> with <c>overwrite: true</c>
/// (<c>MoveFileExW</c> + <c>MOVEFILE_REPLACE_EXISTING</c>), never <see cref="File.Replace(string, string, string)"/>.
/// </summary>
public interface IAtomicFileMover
{
    void MoveOverwrite(string sourceFilePath, string destinationFilePath);
}
