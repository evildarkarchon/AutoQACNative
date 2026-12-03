using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using AutoQACNative.Core.Adapters;
using AutoQACNative.Core.Adapters.SemanticComparison;
using AutoQACNative.Core.Adapters.Udr;
using AutoQACNative.Core.Domain;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Binary.Headers;
using Mutagen.Bethesda.Plugins.Binary.Streams;
using Mutagen.Bethesda.Plugins.Masters;
using Mutagen.Bethesda.Plugins.Meta;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;
using Noggog;
using Shouldly;
using Xunit;

namespace AutoQACNative.Core.Tests.Adapters.Udr;

public sealed class SingleRecordUdrSerializerTests
{
    private static readonly ModKey SkyrimEsm = ModKey.FromNameAndExtension("Skyrim.esm");
    private static readonly ModKey OtherMasterEsm = ModKey.FromNameAndExtension("OtherMaster.esm");
    private static readonly ModKey BaseAssetsEsm = ModKey.FromNameAndExtension("BaseAssets.esm");
    private static readonly ModKey TransitiveOnlyEsm = ModKey.FromNameAndExtension("TransitiveOnly.esm");
    private static readonly ModKey TargetEsp = ModKey.FromNameAndExtension("TargetPatch.esp");

    [Fact]
    public void TrySerialize_ForcesUncompressedAndRemapsFormKeysToTargetMasterTable()
    {
        // Target plugin has masters: [0]=Skyrim.esm, [1]=OtherMaster.esm, [2]=BaseAssets.esm
        // Winning master had BaseAssets.esm at a different index; output MUST use index 02!
        var targetPackage = CreateMasterPackage(TargetEsp, SkyrimEsm, OtherMasterEsm, BaseAssetsEsm);

        var refKey = new FormKey(BaseAssetsEsm, 0x001234);
        var baseKey = new FormKey(BaseAssetsEsm, 0x000900);
        var record = new PlacedObject(refKey, SkyrimRelease.SkyrimSE)
        {
            IsCompressed = true, // MUST be cleared to false to avoid CompressionExport stream disposal bug
            IsDeleted = false,
            MajorRecordFlagsRaw = unchecked((int)(UdrConstants.InitiallyDisabledFlag | UdrConstants.CompressedFlag)),
            Placement = new Placement
            {
                Position = new P3Float(10f, 20f, UdrConstants.DefaultTemporaryUdrZ),
                Rotation = new P3Float(0f, 0f, 0f)
            },
            EnableParent = new EnableParent
            {
                Reference = new FormLink<IPlacedGetter>(new FormKey(SkyrimEsm, UdrConstants.PlayerRefFormId)),
                Flags = EnableParent.Flag.SetEnableStateToOppositeOfParent
            }
        };
        record.Base.FormKey = baseKey;

        var serializer = new SingleRecordUdrSerializer();
        var identity = refKey.ToRecordIdentity("REFR");

        var outcome = serializer.TrySerialize(
            repairedRecord: record,
            winningMasterRecord: record,
            release: GameRelease.SkyrimSE,
            targetMasterReferences: targetPackage,
            identity: identity,
            winningMasterValidationSlice: null,
            passNumber: 1,
            modHeaderVersion: 1.70f,
            out var bytes);

        outcome.Status.ShouldBe(UdrRepairStatus.Repaired);
        outcome.Warning.ShouldBeNull();
        bytes.IsEmpty.ShouldBeFalse();

        // Inspect raw major record header
        var constants = GameConstants.Get(GameRelease.SkyrimSE);
        var frame = new MajorRecordFrame(constants, new ReadOnlyMemorySlice<byte>(bytes.ToArray()));
        frame.RecordType.ShouldBe(new RecordType("REFR"));
        frame.IsCompressed.ShouldBeFalse();
        frame.IsDeleted.ShouldBeFalse();
        ((uint)frame.MajorRecordFlags & UdrConstants.InitiallyDisabledFlag).ShouldNotBe(0u);

        // Verify FormID on header was remapped to BaseAssets.esm's master index in TargetEsp (index 0x02)
        frame.FormID.FullMasterIndex.ShouldBe((byte)2);
        frame.FormID.FullId.ShouldBe(0x001234u);

        // Parse back via Mutagen single-record CreateFromBinary using target's master table!
        var parseMeta = new ParsingMeta(constants, TargetEsp, targetPackage) { ThrowOnUnknown = true };
        using var readStream = new MutagenMemoryReadStream(bytes.ToArray(), parseMeta);
        var parsed = PlacedObject.CreateFromBinary(new MutagenFrame(readStream));
        parsed.FormKey.ShouldBe(refKey);
        parsed.Base.FormKey.ShouldBe(baseKey);
        parsed.IsCompressed.ShouldBeFalse();
        parsed.IsDeleted.ShouldBeFalse();
        parsed.Placement.ShouldNotBeNull();
        parsed.Placement.Position.Z.ShouldBe(UdrConstants.DefaultTemporaryUdrZ);
        parsed.EnableParent.ShouldNotBeNull();
        parsed.EnableParent.Reference.FormKey.ShouldBe(new FormKey(SkyrimEsm, UdrConstants.PlayerRefFormId));
        parsed.EnableParent.Flags.ShouldBe(EnableParent.Flag.SetEnableStateToOppositeOfParent);
    }

    [Fact]
    public void TrySerialize_SkipsWithWarningWhenRecordReferencesUnmappableTransitiveFormKey()
    {
        // Target only declares Skyrim.esm + BaseAssets.esm, NOT TransitiveOnly.esm
        var targetPackage = CreateMasterPackage(TargetEsp, SkyrimEsm, BaseAssetsEsm);

        var refKey = new FormKey(BaseAssetsEsm, 0x001235);
        var record = new PlacedObject(refKey, SkyrimRelease.SkyrimSE)
        {
            MajorRecordFlagsRaw = unchecked((int)UdrConstants.InitiallyDisabledFlag)
        };
        record.Base.FormKey = new FormKey(BaseAssetsEsm, 0x000900);
        // EncounterZone points to a transitive master absent from TargetEsp's MAST list!
        record.EncounterZone.FormKey = new FormKey(TransitiveOnlyEsm, 0x000AA0);

        var serializer = new SingleRecordUdrSerializer();
        var outcome = serializer.TrySerialize(
            repairedRecord: record,
            winningMasterRecord: record,
            release: GameRelease.SkyrimSE,
            targetMasterReferences: targetPackage,
            identity: refKey.ToRecordIdentity("REFR"),
            winningMasterValidationSlice: null,
            passNumber: 1,
            modHeaderVersion: null,
            out var bytes);

        outcome.Status.ShouldBe(UdrRepairStatus.SkippedWithWarning);
        bytes.IsEmpty.ShouldBeTrue();
        outcome.Warning.ShouldNotBeNull();
        outcome.Warning.Category.ShouldBe(CleaningWarningCategory.UnundeletableUdr);
        outcome.Warning.PassNumber.ShouldBe(1);
        outcome.Warning.Message.ShouldContain("TransitiveOnly.esm");
    }

    [Fact]
    public void TrySerialize_SkipsWithWarningWhenWinningMasterSliceContainsUnknownSubrecord()
    {
        var targetPackage = CreateMasterPackage(TargetEsp, SkyrimEsm, BaseAssetsEsm);
        var masterPackage = CreateMasterPackage(BaseAssetsEsm, SkyrimEsm);

        var refKey = new FormKey(BaseAssetsEsm, 0x001236);
        var record = new PlacedObject(refKey, SkyrimRelease.SkyrimSE);
        record.Base.FormKey = new FormKey(SkyrimEsm, 0x000900);

        var badMasterSlice = BuildPlacedObjectRawSlice(
            BaseAssetsEsm,
            masterPackage,
            refKey,
            baseFormIdRaw: 0x00000900u,
            unknownSubrecordSig: "ZZZZ",
            compressed: true);

        var serializer = new SingleRecordUdrSerializer();
        var outcome = serializer.TrySerialize(
            repairedRecord: record,
            winningMasterRecord: record,
            release: GameRelease.SkyrimSE,
            targetMasterReferences: targetPackage,
            identity: refKey.ToRecordIdentity("REFR"),
            winningMasterValidationSlice: badMasterSlice,
            passNumber: 2,
            modHeaderVersion: null,
            out var bytes);

        outcome.Status.ShouldBe(UdrRepairStatus.SkippedWithWarning);
        bytes.IsEmpty.ShouldBeTrue();
        outcome.Warning.ShouldNotBeNull();
        outcome.Warning.Category.ShouldBe(CleaningWarningCategory.UnknownSubrecordPreserved);
        outcome.Warning.PassNumber.ShouldBe(2);
        outcome.Warning.Message.ShouldContain("ZZZZ");
        outcome.Warning.Message.ShouldNotContain("candidate ITM");
    }

    [Fact]
    public void TrySerialize_SkipsWithWarningWhenWinningMasterSliceIsCorrupt()
    {
        var targetPackage = CreateMasterPackage(TargetEsp, SkyrimEsm, BaseAssetsEsm);
        var masterPackage = CreateMasterPackage(BaseAssetsEsm, SkyrimEsm);
        var refKey = new FormKey(BaseAssetsEsm, 0x001237);
        var record = new PlacedObject(refKey, SkyrimRelease.SkyrimSE);
        record.Base.FormKey = new FormKey(SkyrimEsm, 0x000900);

        var corruptSlice = new RawRecordValidationSlice(
            BaseAssetsEsm,
            new byte[] { (byte)'R', (byte)'E', (byte)'F', (byte)'R', 0x10, 0x00 }, // truncated header
            GameRelease.SkyrimSE,
            masterPackage,
            SliceRole: ValidationSliceRole.OriginatingMaster);

        var serializer = new SingleRecordUdrSerializer();
        var outcome = serializer.TrySerialize(
            repairedRecord: record,
            winningMasterRecord: record,
            release: GameRelease.SkyrimSE,
            targetMasterReferences: targetPackage,
            identity: refKey.ToRecordIdentity("REFR"),
            winningMasterValidationSlice: corruptSlice,
            passNumber: 1,
            modHeaderVersion: null,
            out var bytes);

        outcome.Status.ShouldBe(UdrRepairStatus.SkippedWithWarning);
        bytes.IsEmpty.ShouldBeTrue();
        outcome.Warning.ShouldNotBeNull();
        outcome.Warning.Category.ShouldBe(CleaningWarningCategory.RecordParseSkipped);
    }

    private static IReadOnlySeparatedMasterPackage CreateMasterPackage(ModKey currentMod, params ModKey[] masters)
    {
        var collection = new MasterReferenceCollection(
            currentMod,
            masters.Select(static m => (IMasterReferenceGetter)new MasterReference { Master = m }));
        return SeparatedMasterPackage.Factory(
            GameRelease.SkyrimSE,
            currentMod,
            MasterStyle.Full,
            collection,
            masterFlagLookup: null);
    }

    private static RawRecordValidationSlice BuildPlacedObjectRawSlice(
        ModKey sourceMod,
        IReadOnlySeparatedMasterPackage masterPackage,
        FormKey refKey,
        uint baseFormIdRaw,
        string? unknownSubrecordSig,
        bool compressed)
    {
        using var subStream = new MemoryStream();
        WriteSubrecord(subStream, "NAME", BitConverter.GetBytes(baseFormIdRaw));
        if (unknownSubrecordSig is not null)
        {
            WriteSubrecord(subStream, unknownSubrecordSig, [0xDE, 0xAD, 0xBE, 0xEF]);
        }

        var rawSubrecords = subStream.ToArray();
        byte[] payload;
        uint flags = 0;

        if (compressed)
        {
            flags = UdrConstants.CompressedFlag;
            using var compStream = new MemoryStream();
            Span<byte> lenBuf = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(lenBuf, (uint)rawSubrecords.Length);
            compStream.Write(lenBuf);
            using (var zlib = new ZLibStream(compStream, CompressionLevel.Optimal, leaveOpen: true))
            {
                zlib.Write(rawSubrecords, 0, rawSubrecords.Length);
            }

            payload = compStream.ToArray();
        }
        else
        {
            payload = rawSubrecords;
        }

        var rawRecord = new byte[24 + payload.Length];
        Encoding.ASCII.GetBytes("REFR").CopyTo(rawRecord, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(rawRecord.AsSpan(4, 4), (uint)payload.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(rawRecord.AsSpan(8, 4), flags);
        var rawFormId = masterPackage.GetFormID(refKey).Raw;
        BinaryPrimitives.WriteUInt32LittleEndian(rawRecord.AsSpan(12, 4), rawFormId);
        BinaryPrimitives.WriteUInt16LittleEndian(rawRecord.AsSpan(20, 2), 44);
        payload.CopyTo(rawRecord, 24);

        return new RawRecordValidationSlice(
            sourceMod,
            rawRecord,
            GameRelease.SkyrimSE,
            masterPackage,
            SliceRole: ValidationSliceRole.OriginatingMaster);
    }

    private static void WriteSubrecord(Stream stream, string signature, ReadOnlySpan<byte> content)
    {
        stream.Write(Encoding.ASCII.GetBytes(signature));
        Span<byte> lenBuf = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16LittleEndian(lenBuf, (ushort)content.Length);
        stream.Write(lenBuf);
        stream.Write(content);
    }
}
