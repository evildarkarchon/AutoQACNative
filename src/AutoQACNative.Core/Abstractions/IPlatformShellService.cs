namespace AutoQACNative.Core.Abstractions;

/// <summary>
/// Platform-neutral OS shell boundary isolating Windows Explorer / URL / file reveal actions.
/// </summary>
public interface IPlatformShellService
{
    void OpenFolder(string directoryPath);
    void RevealFileInExplorer(string filePath);
    void OpenFile(string filePath);
    void OpenUrl(Uri url);
}
