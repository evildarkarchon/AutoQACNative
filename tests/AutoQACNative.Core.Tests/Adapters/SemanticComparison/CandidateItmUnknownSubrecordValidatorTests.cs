using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using AutoQACNative.Core.Adapters.SemanticComparison;
using AutoQACNative.Core.Domain;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Binary.Streams;
using Mutagen.Bethesda.Plugins.Masters;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;
using Shouldly;
using Xunit;

namespace AutoQACNative.Core.Tests.Adapters.SemanticComparison;

public sealed class CandidateItmUnknownSubrecordValidatorTests
{
    private static readonly ModKey SkyrimEsm = ModKey.FromNameAndExtension("Skyrim.esm");
    private static readonly ModKey PatchEsp = ModKey.FromNameAndExtension("Patch.esp");
    private static readonly FormKey WeaponKey = new(SkyrimEsm, 0x000800);

    [Fact]
    public void Validate_PassesWhenBothTargetAndMasterSlicesContainOnlyKnownSubrecords()
    {
        var masterSlice = BuildWeaponRawSlice(SkyrimEsm, WeaponKey, "IronSword", extraSubrecordSig: null, compressed: false);
        var targetSlice = BuildWeaponRawSlice(PatchEsp, WeaponKey, "IronSword", extraSubrecordSig: null, compressed: false);

        var masterWeapon = new Weapon(WeaponKey, SkyrimRelease.SkyrimSE) { EditorID = "IronSword" };
        var targetWeapon = new Weapon(WeaponKey, SkyrimRelease.SkyrimSE) { EditorID = "IronSword" };

        var validator = new CandidateItmUnknownSubrecordValidator();
        var comparator = new CompiledSemanticItmComparator(new SemanticRuleRegistryBuilder().Build(), validator);

        var result = comparator.Evaluate(
            new SemanticChainEntry(targetWeapon, PatchEsp, targetSlice.MasterReferences, targetSlice),
            [new SemanticChainEntry(masterWeapon, SkyrimEsm, masterSlice.MasterReferences, masterSlice)]);

        result.IsItm.ShouldBeTrue();
        result.Reason.ShouldBe(SemanticItmDecisionReason.IdenticalToOriginatingMaster);
        result.Warning.ShouldBeNull();
    }

    [Fact]
    public void Validate_DemotesCandidateItmWithWarningWhenTargetSliceHasUnknownSubrecord()
    {
        var masterSlice = BuildWeaponRawSlice(SkyrimEsm, WeaponKey, "IronSword", extraSubrecordSig: null, compressed: false);
        var targetSlice = BuildWeaponRawSlice(PatchEsp, WeaponKey, "IronSword", extraSubrecordSig: "ZZZZ", compressed: false);

        var masterWeapon = new Weapon(WeaponKey, SkyrimRelease.SkyrimSE) { EditorID = "IronSword" };
        var targetWeapon = new Weapon(WeaponKey, SkyrimRelease.SkyrimSE) { EditorID = "IronSword" };

        var validator = new CandidateItmUnknownSubrecordValidator();
        var comparator = new CompiledSemanticItmComparator(new SemanticRuleRegistryBuilder().Build(), validator);

        var result = comparator.Evaluate(
            new SemanticChainEntry(targetWeapon, PatchEsp, targetSlice.MasterReferences, targetSlice),
            [new SemanticChainEntry(masterWeapon, SkyrimEsm, masterSlice.MasterReferences, masterSlice)]);

        result.IsItm.ShouldBeFalse();
        result.Reason.ShouldBe(SemanticItmDecisionReason.UnknownSubrecordPreserved);
        result.Warning.ShouldNotBeNull();
        result.Warning.Category.ShouldBe(CleaningWarningCategory.UnknownSubrecordPreserved);
        result.Warning.Record.ShouldNotBeNull();
        result.Warning.Record.Signature.ShouldBe("WEAP");
        result.Warning.Message.ShouldContain("ZZZZ");
    }

    [Fact]
    public void Validate_DemotesCandidateItmWithWarningWhenOriginatingMasterSliceHasUnknownSubrecord()
    {
        // Dual-side guard: target slice is clean, but originating Master carries an unknown subrecord (compressed!)
        var masterSlice = BuildWeaponRawSlice(SkyrimEsm, WeaponKey, "IronSword", extraSubrecordSig: "QXYZ", compressed: true);
        var targetSlice = BuildWeaponRawSlice(PatchEsp, WeaponKey, "IronSword", extraSubrecordSig: null, compressed: false);

        var masterWeapon = new Weapon(WeaponKey, SkyrimRelease.SkyrimSE) { EditorID = "IronSword" };
        var targetWeapon = new Weapon(WeaponKey, SkyrimRelease.SkyrimSE) { EditorID = "IronSword" };

        var validator = new CandidateItmUnknownSubrecordValidator();
        var comparator = new CompiledSemanticItmComparator(new SemanticRuleRegistryBuilder().Build(), validator);

        var result = comparator.Evaluate(
            new SemanticChainEntry(targetWeapon, PatchEsp, targetSlice.MasterReferences, targetSlice),
            [new SemanticChainEntry(masterWeapon, SkyrimEsm, masterSlice.MasterReferences, masterSlice)]);

        result.IsItm.ShouldBeFalse();
        result.Reason.ShouldBe(SemanticItmDecisionReason.UnknownSubrecordPreserved);
        result.Warning.ShouldNotBeNull();
        result.Warning.Category.ShouldBe(CleaningWarningCategory.UnknownSubrecordPreserved);
        result.Warning.Message.ShouldContain("QXYZ");
        result.Warning.Message.ShouldContain("OriginatingMaster");
    }

    [Fact]
    public void Validate_DoesNotRunOnNonItmRecordsAndHandlesCorruptSliceFailSafe()
    {
        var validator = new CandidateItmUnknownSubrecordValidator();
        var comparator = new CompiledSemanticItmComparator(new SemanticRuleRegistryBuilder().Build(), validator);

        var corruptTargetSlice = new RawRecordValidationSlice(
            PatchEsp,
            new byte[] { (byte)'W', (byte)'E', (byte)'A', (byte)'P', 0xFF, 0xFF }, // truncated header
            GameRelease.SkyrimSE,
            CreateMasterPackage(PatchEsp),
            SliceRole: ValidationSliceRole.Target);

        // Non-ITM record (different EditorID): validator MUST NOT run, so no warning emitted!
        var nonItmResult = comparator.Evaluate(
            new SemanticChainEntry(new Weapon(WeaponKey, SkyrimRelease.SkyrimSE) { EditorID = "ChangedSword" }, PatchEsp, corruptTargetSlice.MasterReferences, corruptTargetSlice),
            [new SemanticChainEntry(new Weapon(WeaponKey, SkyrimRelease.SkyrimSE) { EditorID = "IronSword" }, SkyrimEsm)]);
        nonItmResult.IsItm.ShouldBeFalse();
        nonItmResult.Reason.ShouldBe(SemanticItmDecisionReason.ConflictPreserved);
        nonItmResult.Warning.ShouldBeNull();

        // Candidate ITM with corrupt/truncated slice: fails safe to preserved with RecordParseSkipped warning
        var corruptItmResult = comparator.Evaluate(
            new SemanticChainEntry(new Weapon(WeaponKey, SkyrimRelease.SkyrimSE) { EditorID = "IronSword" }, PatchEsp, corruptTargetSlice.MasterReferences, corruptTargetSlice),
            [new SemanticChainEntry(new Weapon(WeaponKey, SkyrimRelease.SkyrimSE) { EditorID = "IronSword" }, SkyrimEsm)]);
        corruptItmResult.IsItm.ShouldBeFalse();
        corruptItmResult.Reason.ShouldBe(SemanticItmDecisionReason.RecordParseErrorPreserved);
        corruptItmResult.Warning.ShouldNotBeNull();
        corruptItmResult.Warning.Category.ShouldBe(CleaningWarningCategory.RecordParseSkipped);
    }

    private static RawRecordValidationSlice BuildWeaponRawSlice(
        ModKey sourceMod,
        FormKey formKey,
        string editorId,
        string? extraSubrecordSig,
        bool compressed)
    {
        var masters = CreateMasterPackage(sourceMod);
        using var payload = new MemoryStream();
        WriteSubrecord(payload, "EDID", Encoding.ASCII.GetBytes(editorId + "\0"));
        if (extraSubrecordSig is not null)
        {
            WriteSubrecord(payload, extraSubrecordSig, [0xDE, 0xAD, 0xBE, 0xEF]);
        }

        var uncompressedBytes = payload.ToArray();
        byte[] contentBytes;
        uint flags = 0;

        if (compressed)
        {
            flags |= 0x0004_0000u;
            using var compressedStream = new MemoryStream();
            Span<byte> decompressedLen = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(decompressedLen, (uint)uncompressedBytes.Length);
            compressedStream.Write(decompressedLen);
            using (var zlib = new ZLibStream(compressedStream, CompressionLevel.Optimal, leaveOpen: true))
            {
                zlib.Write(uncompressedBytes);
            }

            contentBytes = compressedStream.ToArray();
        }
        else
        {
            contentBytes = uncompressedBytes;
        }

        // Skyrim SE MajorRecord header is 24 bytes: Sig(4) + Len(4) + Flags(4) + FormID(4) + VC1(4) + FormVer(2) + VC2(2)
        var rawRecord = new byte[24 + contentBytes.Length];
        Encoding.ASCII.GetBytes("WEAP").CopyTo(rawRecord, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(rawRecord.AsSpan(4, 4), (uint)contentBytes.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(rawRecord.AsSpan(8, 4), flags);
        BinaryPrimitives.WriteUInt32LittleEndian(rawRecord.AsSpan(12, 4), formKey.ID);
        BinaryPrimitives.WriteUInt32LittleEndian(rawRecord.AsSpan(16, 4), 0u);
        BinaryPrimitives.WriteUInt16LittleEndian(rawRecord.AsSpan(20, 2), 44);
        BinaryPrimitives.WriteUInt16LittleEndian(rawRecord.AsSpan(22, 2), 0);
        contentBytes.CopyTo(rawRecord, 24);

        var role = sourceMod == PatchEsp ? ValidationSliceRole.Target : ValidationSliceRole.OriginatingMaster;
        return new RawRecordValidationSlice(
            sourceMod,
            rawRecord,
            GameRelease.SkyrimSE,
            masters,
            SliceRole: role);
    }

    private static IReadOnlySeparatedMasterPackage CreateMasterPackage(ModKey sourceMod)
    {
        var masterRefs = sourceMod == SkyrimEsm
            ? new MasterReferenceCollection(sourceMod)
            : new MasterReferenceCollection(sourceMod, [new MasterReference { Master = SkyrimEsm }]);

        return SeparatedMasterPackage.Factory(
            GameRelease.SkyrimSE,
            sourceMod,
            MasterStyle.Full,
            masterRefs,
            masterFlagLookup: null);
    }

    private static void WriteSubrecord(Stream stream, string signature, byte[] data)
    {
        Span<byte> header = stackalloc byte[6];
        Encoding.ASCII.GetBytes(signature).CopyTo(header[0..4]);
        BinaryPrimitives.WriteUInt16LittleEndian(header[4..6], (ushort)data.Length);
        stream.Write(header);
        stream.Write(data);
    }
}
