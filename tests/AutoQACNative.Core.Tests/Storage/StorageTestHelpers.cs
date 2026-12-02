namespace AutoQACNative.Core.Tests.Storage;

internal static class StorageTestHelpers
{
    public static void ClearReadOnlyAttributes(string directoryPath)
    {
        if (!Directory.Exists(directoryPath))
        {
            return;
        }

        foreach (var file in Directory.EnumerateFiles(directoryPath, "*", SearchOption.AllDirectories))
        {
            var attrs = File.GetAttributes(file);
            if ((attrs & FileAttributes.ReadOnly) != 0)
            {
                File.SetAttributes(file, attrs & ~FileAttributes.ReadOnly);
            }
        }
    }
}

internal sealed class FixedTimeProvider(DateTimeOffset initialUtc) : TimeProvider
{
    private DateTimeOffset _utcNow = initialUtc;
    public void Advance(TimeSpan delta) => _utcNow = _utcNow.Add(delta);
    public override DateTimeOffset GetUtcNow() => _utcNow;
}
