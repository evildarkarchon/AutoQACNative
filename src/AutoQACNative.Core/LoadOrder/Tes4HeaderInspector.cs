using System.Buffers.Binary;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Adapters;
using AutoQACNative.Core.Domain;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Binary.Headers;
using Mutagen.Bethesda.Plugins.Binary.Translations;
using Mutagen.Bethesda.Plugins.Meta;

namespace AutoQACNative.Core.LoadOrder;

/// <summary>
/// Header-only TES4 inspector backed by Mutagen's ModHeaderFrame, reading strictly the TES4 header bytes
/// without loading subsequent GRUPs or full Plugin record graphs.
/// Resolves per-game binary layout constants dynamically through IGameAdapterRegistry (ADR-0004).
/// </summary>
internal sealed class Tes4HeaderInspector : IPluginHeaderInspector
{
    private const uint EsmFlagMask = 0x0000_0001u;
    private const uint LocalizedFlagMask = 0x0000_0080u;
    private static readonly RecordType Tes4RecordType = new("TES4");
    private static readonly RecordType HedrRecordType = new("HEDR");
    private static readonly RecordType MastRecordType = new("MAST");

    private readonly IGameAdapterRegistry _adapterRegistry;

    public Tes4HeaderInspector(IGameAdapterRegistry adapterRegistry)
    {
        _adapterRegistry = adapterRegistry ?? throw new ArgumentNullException(nameof(adapterRegistry));
    }

    public PluginHeaderInspectionResult Inspect(string filePath, TargetGame targetGame)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        var adapter = _adapterRegistry.GetAdapter(targetGame);
        var constants = GameConstants.Get(adapter.DefaultGameRelease);

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(filePath);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return Fail(PluginKey.Null, filePath, $"Invalid plugin path '{filePath}': {ex.Message}");
        }

        var fileName = Path.GetFileName(fullPath);
        if (!PluginKey.TryParse(fileName, out var pluginKey))
        {
            return Fail(
                PluginKey.Null,
                fullPath,
                $"'{fileName}' is not a valid Bethesda Plugin filename (.esm, .esp, or .esl).");
        }

        try
        {
            using var stream = new FileStream(
                fullPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite,
                bufferSize: 4096,
                FileOptions.SequentialScan);

            var lastWriteTimeUtc = new DateTimeOffset(File.GetLastWriteTimeUtc(fullPath), TimeSpan.Zero);
            var headerLength = constants.ModHeaderLength;

            if (stream.Length < headerLength)
            {
                return Fail(
                    pluginKey,
                    fullPath,
                    $"Plugin file '{pluginKey.FileName}' is truncated ({stream.Length} bytes; expected at least {headerLength} bytes for TES4 header).");
            }

            Span<byte> headerPrefix = stackalloc byte[headerLength];
            stream.ReadExactly(headerPrefix);

            var signature = new RecordType(BinaryPrimitives.ReadInt32LittleEndian(headerPrefix[0..4]));
            if (signature != Tes4RecordType)
            {
                return Fail(
                    pluginKey,
                    fullPath,
                    $"Plugin file '{pluginKey.FileName}' does not begin with a TES4 header record (found '{signature.Type}').");
            }

            var contentLength = BinaryPrimitives.ReadUInt32LittleEndian(headerPrefix[4..8]);
            var totalLengthLong = headerLength + (long)contentLength;
            if (contentLength > int.MaxValue - headerLength || totalLengthLong > stream.Length)
            {
                return Fail(
                    pluginKey,
                    fullPath,
                    $"TES4 header in '{pluginKey.FileName}' declares {contentLength} content bytes (total {totalLengthLong}), exceeding file length {stream.Length}.");
            }

            var totalLength = checked((int)totalLengthLong);
            var buffer = new byte[totalLength];
            headerPrefix.CopyTo(buffer);
            if (contentLength > 0)
            {
                stream.ReadExactly(buffer, headerLength, checked((int)contentLength));
            }

            var frame = new ModHeaderFrame(constants, buffer);
            var rawFlags = unchecked((uint)frame.Flags);
            var hasEsmFlag = (rawFlags & EsmFlagMask) != 0;
            var isLocalized = (rawFlags & LocalizedFlagMask) != 0;
            var hasEslFlag = constants.SmallMasterFlag is { } eslMask
                && (rawFlags & unchecked((uint)eslMask)) != 0;

            ushort? formVersion = constants.MajorConstants.FormVersionLocationOffset is { } formVersionOffset
                && formVersionOffset + 2 <= headerLength
                ? BinaryPrimitives.ReadUInt16LittleEndian(buffer.AsSpan(formVersionOffset, 2))
                : null;

            float? headerVersion = null;
            var declaredMasters = new List<PluginKey>();

            foreach (var subrecord in frame)
            {
                if (subrecord.RecordType == HedrRecordType && subrecord.ContentLength >= 4)
                {
                    headerVersion = BinaryPrimitives.ReadSingleLittleEndian(subrecord.Content.Slice(0, 4));
                }
                else if (subrecord.RecordType == MastRecordType)
                {
                    var masterName = BinaryStringUtility.ProcessWholeToZString(
                        subrecord.Content,
                        constants.Encodings.NonTranslated);

                    if (!PluginKey.TryParse(masterName, out var masterKey))
                    {
                        return Fail(
                            pluginKey,
                            fullPath,
                            $"TES4 header in '{pluginKey.FileName}' contains an invalid MAST entry '{masterName}'.");
                    }

                    declaredMasters.Add(masterKey);
                }
            }

            var header = new PluginHeaderInfo(
                Plugin: pluginKey,
                FilePath: fullPath,
                RawFlags: rawFlags,
                HasEsmFlag: hasEsmFlag,
                HasEslFlag: hasEslFlag,
                IsLocalized: isLocalized,
                HeaderVersion: headerVersion,
                FormVersion: formVersion,
                DeclaredMasters: declaredMasters,
                LastWriteTimeUtc: lastWriteTimeUtc);

            return new PluginHeaderInspectionResult(pluginKey, fullPath, header, ErrorMessage: null);
        }
        catch (Exception ex) when (ex is IOException
            or UnauthorizedAccessException
            or ArgumentException
            or ArgumentOutOfRangeException
            or OverflowException
            or EndOfStreamException
            or InvalidDataException)
        {
            return Fail(
                pluginKey,
                fullPath,
                $"Failed to read TES4 header for '{pluginKey.FileName}': {ex.Message}");
        }
    }

    private static PluginHeaderInspectionResult Fail(PluginKey pluginKey, string fullPath, string errorMessage)
        => new(pluginKey, fullPath, Header: null, ErrorMessage: errorMessage);
}
