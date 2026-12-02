namespace AutoQACNative.Core.Domain;

/// <summary>
/// Lightweight, Mutagen-free identity of a Bethesda major record for Cleaning Reports,
/// warnings, and UI inspection.
/// </summary>
public sealed record RecordIdentity
{
    public PluginKey OriginatingPlugin { get; }
    public uint FormId { get; }
    public string Signature { get; }
    public string? EditorId { get; }

    public string DisplayLabel => string.IsNullOrWhiteSpace(EditorId)
        ? $"[{Signature}:{FormId:X6}:{OriginatingPlugin.FileName}]"
        : $"[{Signature}:{FormId:X6}:{OriginatingPlugin.FileName}] {EditorId}";

    public RecordIdentity(
        PluginKey originatingPlugin,
        uint formId,
        string signature,
        string? editorId = null)
    {
        if (originatingPlugin.IsNull)
        {
            throw new ArgumentException("Originating plugin must not be null.", nameof(originatingPlugin));
        }

        if (string.IsNullOrWhiteSpace(signature))
        {
            throw new ArgumentException("Record signature must not be empty or whitespace.", nameof(signature));
        }

        OriginatingPlugin = originatingPlugin;
        FormId = formId;
        Signature = signature.Trim().ToUpperInvariant();
        EditorId = string.IsNullOrWhiteSpace(editorId) ? null : editorId;
    }

    public override string ToString() => DisplayLabel;
}
