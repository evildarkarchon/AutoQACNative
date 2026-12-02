# Mutagen Surgical Framing, Single-Record UDR Serialization, Schema Introspection & In-Memory Multi-Pass Overlays

> **Research Ticket**: [Investigate Mutagen surgical framing, single-record UDR serialization, and schema introspection](https://github.com/evildarkarchon/AutoQACNative/issues/12)  
> **Primary Source**: `Mutagen/` read-only submodule (`0.54.4`, commit `0188012c607ce8bb283d2704400d37737f089134`) and `Noggog.CSharpExt 4.3.0`  
> **Scope**: **Skyrim SE/AE** (`Mutagen.Bethesda.Skyrim`) and **Fallout 4** (`Mutagen.Bethesda.Fallout4`), plus shared core (`Mutagen.Bethesda.Core`)  
> **Note**: All relative file paths below are rooted at `Mutagen/`.

---

## Executive Summary of Critical Findings

Primary-source verification of `Mutagen/` surfaced **nine critical findings** that directly govern the design of AutoQACNative's hybrid surgical binary-patch writer, single-record **UDR** serializer, hybrid semantic **ITM** comparator, and in-memory multi-pass **Quick Auto Clean (QAC)** pipeline:

1. **`BinaryFileProcessor` has severe implementation bugs and should be replaced with a small custom sorted range-patcher.** `Config.HasProcessing` omits `_additions` (`BinaryFileProcessor.cs:22-23`); `SetRemove` caches every deleted byte in RAM permanently under `_activeMoves[long.MaxValue]` (`:43-48, 234-247`); clearing the entire first buffer at `_position == 0` freezes `_position` forever (`:128-132`); additions at EOF are silently dropped (`:138-142`); additions inside `(start, end]` of a removal corrupt output; and `source.Read` ignores short reads. Because AutoQACNative only needs non-overlapping range edits (excisions, variable-length replacements, 4-byte `GRUP` size patches) with no forward moves, a ~50-line sorted range-patcher (modeled on Mutagen's own `ModDecompressor.cs`) is cleaner, O(1) RAM, and bug-free. *(Flags an ADR-0001 amendment candidate in downstream design.)*
2. **`RecordLocator.GetLocations` MUST be called with `interest: null` (and `additionalCriteria: null`).** Only when `interest == null` does `PushGroup` (`RecordLocator.cs:229-237`) register already-empty `GRUP`s in `GrupLocations`. With `interest: null`, `RecordLocator` cleanly handles compressed records (without decompressing), orphaned Fallout 4 `QuestChildren` (`GroupType 10`) `GRUP`s, and exact `HEDR.NumRecords` (`remainingMajorRecords + remainingGrups`). Note `RangeInt64` is **both-ends inclusive** (`[Min, Max]`), and `GroupConstants.HasParentFormId` is an empty `// ToDo` array in both games.
3. **`WritingBundle.SeparatedMasterPackage` is `internal` (`WritingBundle.cs:24`), yet `FormKeyBinaryTranslation.Write` dereferences it with `!` (`FormKeyBinaryTranslation.cs:86`).** Calling `majorRecord.WriteToBinary(writer)` (or `modHeader.WriteToBinary(writer)` with non-empty `ONAM`/`TNAM`) throws `NullReferenceException` even if public `WritingBundle.MasterReferences` is set. Standalone single-record serialization must create `IReadOnlySeparatedMasterPackage` via public `SeparatedMasterPackage.Factory(...)` and assign `WritingBundle.SeparatedMasterPackage` via `[UnsafeAccessor]` (or cached reflection).
4. **`CompressionExport.Dispose()` closes the target stream when `IsCompressed == true`.** `CompressionExport.cs:51` constructs `new ZLibStream(OriginalWriter.BaseStream, CompressionMode.Compress)` without `leaveOpen: true`, causing `ObjectDisposedException` when `HeaderExport.Dispose()` seeks back to patch `ContentLength` on any `MemoryStream`/`FileStream`. Always clear `copy.IsCompressed = false` before single-record `WriteToBinary`.
5. **`MajorRecordFrame.Decompress()` (`MajorRecordHeader.cs:458-471`) does NOT clear `Constants.CompressedFlag` (`0x0004_0000`).** Writing a decompressed frame uncompressed without clearing bit `0x40000` corrupts the **Plugin**, and passing an already-decompressed `MajorRecordFrame` into `T.CreateFromBinary` or overlay factories attempts double-decompression.
6. **Across all 10 Skyrim/Fallout 4 non-`NAVM` UDR record types, `PlacedObject.MapMarker.Name` (`XMRK` -> `FULL`, `StringsSource.Normal`) is the ONLY `TranslatedString` property.** (`ACRE` does not exist in Skyrim or Fallout 4.) It is nullable in Skyrim (`MapMarker.Name`) and **non-nullable** in Fallout 4 (`PlacedObjectMapMarker.Name`). `StringBinaryTranslation.Write` ignores `TES4.Localized` and silently writes inline text when `StringsWriter == null`, and localized **Plugins** resolve string IDs exclusively from their own `.STRINGS` tables (never from a **Master**'s).
7. **`HeaderExt.TryFindSubrecord` has three broken overloads for `XXXX`-prefixed subrecords** (`HeaderExt.cs:382-428` drop `LengthOverrideRecordLocation` or truncate `OFST` to 0 bytes). Surgical `WRLD\OFST` and `TES4` patching must use `EnumerateSubrecords()` or single-type `TryFindSubrecord(RecordType, out SubrecordPinFrame)` (`HeaderExt.cs:348-358`).
8. **`RecordTriggerSpecs.AllRecordTypes` is `internal` and provably unsound for unknown-subrecord detection** (omits `EDID`, direct-Loqui subrecords like `MODT`/`MODS`/`DSTF`, custom-parsed subrecords like FO4 `RACE.RBPC` and `WTHR.00TX..M0TX`, and `XXXX` on >90% of types; while polluting `Cell` with child `REFR`/`LAND`/`NAVM` subrecords). Conversely, **`ThrowOnUnknownSubrecord = true` works per-record** in both lazy overlay mode (throwing on individual record materialization, never at mod-open) and isolated single-record `T.CreateFromBinary(MutagenFrame)` (the strictest 100% public validator, since overlay mode skips header validation on fixed-stride counted lists until indexed). **Never** place a `ThrowOnUnknownSubrecord = true` overlay inside an `ILinkCache` (it silently swallows `SubrecordException` and truncates that record category).
9. **In-memory multi-pass `CreateFromBinaryOverlay(ModPath, ..., BinaryReadParameters { FileSystem = ... })` has ZERO `IFileSystem` bypasses** across `ModHeaderFrame`, `MutagenBinaryReadStream`, `RecordTypeInfoCacheReader`, `StringsFolderLookupOverlay`, loose `Strings\*`, INI/`plugins.txt`, `BsaReader`, and `Ba2Reader`. A virtual delegating `IFileSystem` MUST intercept **both** `IFile.OpenRead` **and** `IFileStreamFactory.New` (returning a fresh `FileSystemStream` over a read-only `MemoryStream` on every call), and can reuse a cached **Masters**-only `ImmutableLoadOrderLinkCache` untouched across Passes 1–3.

---

## 1. `RecordLocator` & `BinaryFileProcessor` Surgical Mechanics

### 1.1 `RecordLocator` API, Exact Metadata & Edge Cases

**Primary sources:**
- `Mutagen.Bethesda.Core/Plugins/Analysis/RecordLocator.cs:15-315`
- `Mutagen.Bethesda.Core/Plugins/Analysis/RecordLocatorResults.cs:6-141`
- `Mutagen.Bethesda.Core/Plugins/Analysis/RecordLocationMarker.cs:7-58`
- `Mutagen.Bethesda.Core/Plugins/Utility/RecordInterest.cs:5-39`
- `Mutagen.Bethesda.Core/Plugins/Meta/GroupConstants.cs:7-130`
- `Mutagen.Bethesda.Core/Plugins/Meta/GameConstants.cs:263-470`

#### Entry Points (`RecordLocator.cs:61-110, 272-313`)
- `GetLocations(ModPath filePath, GameRelease release, ILoadOrderGetter<IModFlagsGetter>? loadOrder, RecordInterest? interest = null, IFileSystem? fileSystem = null)` (`:61-78`)
- `GetLocations(ModPath filePath, GameConstants constants, IReadOnlySeparatedMasterPackage masters, RecordInterest? interest = null, IFileSystem? fileSystem = null)` (`:80-97`)
- `GetLocations(IMutagenReadStream reader, RecordInterest? interest = null, Func<IMutagenReadStream, MajorRecordHeader, bool>? additionalCriteria = null)` (`:99-110`) — works directly on any in-memory `MutagenBinaryReadStream` / `MutagenMemoryReadStream` (for Passes 1–3).
- `ParseTopLevelGRUP(IMutagenReadStream reader, bool checkOverallGrupType = true)` (`:272-313`) — enumerates `(FormKey, long Position)` within a single top-level `GRUP`, skipping subgroups where `subGroupMeta.CanHaveSubGroups` is `true`.

#### Returned Structures
- `RecordLocationMarker(FormKey FormKey, RangeInt64 Location, RecordType Record)` (`RecordLocationMarker.cs:7`).
- `GroupLocationMarker` (`RecordLocationMarker.cs:9-58`):
  - `ImmutableStack<GroupLocationMarker> Parents` — outermost ancestor at bottom, immediate parent at top.
  - `RangeInt64 Location` — constructed via `RangeInt64.FromLength(pinHeader.Location, pinHeader.TotalLength)` (`:36`).
  - `RecordType ContainedRecordType` — raw 4 bytes at `GRUP` header offset `8..12`. For FormID-labeled groups (`GroupType` `1, 6, 7, 8, 9, 10`), `ContainedRecordType.TypeInt` holds the raw little-endian `uint32` `FormID`.
  - `int GroupType` — bytes `12..16`.
  - `internal bool Registered`.
- `RecordLocatorResults` (`RecordLocatorResults.cs:6-141`):
  - `ISortingListDictionaryGetter<long, GroupLocationMarker> GrupLocations` (keyed by `Location.Min`).
  - `SortingListDictionary<long, RecordLocationMarker> ListedRecords` (keyed by `Location.Min`).
  - `ICollectionGetter<FormKey> FormKeys`, indexer `RangeInt64 this[FormKey]`, `TryGetSection(FormKey, out RangeInt64)`, `TryGetRecord(FormKey, out RecordLocationMarker)`, `TryGetRecord(long loc, out RecordLocationMarker)`, `TryGetRecords(RangeInt64 section, out IEnumerable<RecordLocationMarker>)`, and `GetContainingGroupLocations(FormKey)` (returning `GroupPositions.Select(x => x.Location.Min)` from innermost to outermost).

#### Verified Behavioral Semantics & Edge Cases

1. **`TES4` mod header range:**
   - Immediately consumed and skipped at `RecordLocator.cs:114` (`reader.ReadModHeaderFrame();`).
   - **Not** included in `ListedRecords`, `FormKeys`, or `GrupLocations`. Read `TES4` separately at offset `0` via `ModHeaderFrame.FromPath(...)`, `ModHeaderFrame.FromStream(...)` (`Plugins/Binary/Headers/ModHeader.cs:179-206`), or `stream.ReadModHeaderFrame(readSafe: true)` (`TotalLength = 24 + ContentLength`).
2. **`RangeInt64` is BOTH-ENDS INCLUSIVE (`[Min, Max]`):**
   - Verified directly against `Noggog.CSharpExt 4.3.0`: `RangeInt64.FromLength(10, 5)` produces `Min = 10, Max = 14, Width = 5, Difference = 4`.
   - `RecordLocator.cs:205` builds major record ranges as `new RangeInt64(pos, pos + majorRecordMeta.TotalLength - 1)`.
   - `RecordLocationMarker.cs:36` builds `GRUP` ranges via `RangeInt64.FromLength(pinHeader.Location, pinHeader.TotalLength)` -> `[loc, loc + totalLen - 1]`.
   - **Trap:** `RangeInt64.FromLength(10, 0)` evaluates `new RangeInt64(10, 9)`, which auto-swaps to `Min = 9, Max = 10, Width = 2`. Never construct a zero-length `RangeInt64`.
3. **Duplicate `FormKey`s in a malformed Plugin:**
   - `FileLocationConstructor.Add` (`RecordLocator.cs:46-58`) overwrites `FromFormKeys[formKey]` with the latest entry, whereas `ListedRecords` (`_fromStart`) preserves **all** entries keyed by file offset. Always iterate `ListedRecords` by offset when constructing surgical edit plans.
4. **Nested `GroupLocationMarker` stacks (`GameConstants.cs:263-383` Skyrim, `:388-469` Fallout 4; `GroupConstants.cs:62-90`):**
   - **Skyrim SE/AE (`GameConstants.SkyrimSE`):**
     - `hasSubGroups = { 1, 2, 4, 6, 7 }` (`:277`).
     - `Cell = GroupCellConstants(6, SubTypes: { 8, 9 })` (`:271`) — **no `GroupType 10`** (`CellVisibleDistantChildren` is Oblivion/FO3/FNV only). A malformed Skyrim plugin containing `GroupType 10` under `6` causes `RecordLocator.cs:259-263` to throw `MalformedDataException`.
     - Nesting:
       - `2` (InteriorCellBlock) -> `3` (`CELL`, InteriorCellSubBlock) -> `6` (`CELL`, CellChildren) -> `{ 8 (Persistent), 9 (Temporary) }`
       - `7` (`DIAL`, TopicChildren)
       - `1` (`WRLD`, WorldChildren) -> `6` (persistent worldspace cell's CellChildren -> `8, 9`) and `4` (ExteriorCellBlock) -> `5` (`CELL`, ExteriorCellSubBlock) -> `6` -> `{ 8, 9 }`
   - **Fallout 4 (`GameConstants.Fallout4`):**
     - `hasSubGroups = { 1, 2, 4, 6, 7, 10 }` (`:402`); `Quest = new GroupQuestConstants(10)` (`:424`).
     - Nesting: identical `CELL`/`WRLD` hierarchy plus `10` (`QUST`, QuestChildren) -> `7` (`DIAL`, TopicChildren). Top-level `DIAL` + `GroupType 7` also remains valid because `GroupConstants` (`GroupConstants.cs:79-88`) pre-populates `_nesting[0..10]` with default `new GroupNesting(i)` and `7` is in `hasSubGroups`.
   - **Gotcha (`GroupConstants.HasParentFormId`):** In **both** Skyrim (`GameConstants.cs:278`) and Fallout 4 (`GameConstants.cs:403`), `hasParentFormId` is **`new int[] { } // ToDo`**. Never rely on `HasParentFormId` to test whether `GRUP` header bytes `8..12` contain a FormID; test `GroupType` directly (`1, 6, 7, 8, 9, 10`).
5. **Compressed major records (`0x0004_0000`):**
   - `RecordLocator` reads only the 24-byte `MajorRecordHeader` (`RecordLocator.cs:170`) and advances by `majorRecordMeta.TotalLength` (`:213`). It never decompresses payloads and reports exact on-disk byte ranges.
6. **Orphaned Fallout 4 `QuestChildren` GRUPs (`GroupType 10` without preceding `QUST`):**
   - `RecordLocator` **never checks** whether a preceding parent major record exists before descending into a subgroup `GRUP`.
   - At `RecordLocator.cs:173-188` and `HandleGroup` (`:239-268`), `TryGetGroupHeader` matches the `GroupType 10` header directly under top-level `GRUP (QUST)`, pushes its `GroupLocationMarker`, and cleanly indexes all child `DIAL`, `DLBR`, `SCEN` records as well as nested `GroupType 7` `TopicChildren` `GRUP`s and `INFO` records — without crashing, dropping, or synthesizing a fake `QUST`.
7. **Empty `GRUP`s already in input (`interest: null` is MANDATORY):**
   - In `PushGroup` (`RecordLocator.cs:229-237`):
     - When **`interest == null`** (even if `additionalCriteria != null`), `PushGroup` adds **every** `GRUP` to `_locs.GrupLocations` immediately upon entry — including 0-content (`TotalLength == 24`) empty `GRUP`s at every depth. *(Minor internal quirk: `PushGroup` does not set `register.Registered = true`, so `RegisterGroupLocations` (`:217-227`) re-adds non-empty `GRUP`s, which `SortingListDictionary` silently deduplicates by `Location.Min`.)*
     - When **`interest != null`**, `PushGroup` does **not** register `GRUP`s; a `GRUP` is registered only if at least one record inside it passes both `additionalCriteria` and `IsInterested`. Empty `GRUP`s (and `GRUP`s whose children were filtered out) are completely omitted.
   - **Rule for AutoQACNative:** Always invoke `RecordLocator.GetLocations` with `interest: null, additionalCriteria: null` so pre-existing empty `GRUP`s are visible for bottom-up empty-`GRUP` pruning and exact `HEDR.NumRecords` calculation.
8. **Container major record <-> child `GRUP` linkage:**
   - `RecordLocator` does **not** link container major records (`CELL`, `WRLD`, `DIAL`, `QUST`) to their immediately following child `GRUP` (`GroupType` `6, 1, 7, 10`), nor does `GroupLocationMarker` expose a typed parent `FormKey`.
   - Derive linkage explicitly: for `GroupType` in `{1, 6, 7, 10}`, decode the parent `FormKey` via `FormKey.Factory(masters, new FormID((uint)group.ContainedRecordType.TypeInt), reference: false)` (matching `SubgroupsBinaryTranslation.cs:73`) and/or match the immediately preceding major record ending at `group.Location.Min - 1`.
9. **Exact `HEDR.NumRecords`:**
   - `RecordLocatorResults` has no `NumRecords` property, but with `interest: null, additionalCriteria: null`, `ListedRecords.Count + GrupLocations.Count` is the exact on-disk `HEDR.NumRecords` (every major record excluding `TES4` plus every `GRUP` header at every nesting depth).

---

### 1.2 `BinaryFileProcessor` Deep Audit & Replacement Verdict

**Primary sources:**
- `Mutagen.Bethesda.Core/Plugins/Binary/Processing/BinaryFileProcessor.cs:1-422`
- `Mutagen.Bethesda.Core.UnitTests/Plugins/Binary/Processing/BinaryProcessorTests.cs:1-453`
- `Mutagen.Bethesda.Core/Plugins/Binary/Processing/ModDecompressor.cs:40-101`

#### Actual Public API (`BinaryFileProcessor.cs`)
- `public sealed class BinaryFileProcessor : Stream` (`:8`) — read-only, forward-only stream (`CanRead = true, CanSeek = false, CanWrite = false`). There is **no** `GetStream()` or `WriteToFile()` helper; callers drain it via `CopyTo(dest)`.
- `BinaryFileProcessor(Stream source, Config config, int bufferLen = 4096)` (`:101-114`) accepts any `Stream`; `Dispose()` unconditionally disposes `source` (`:116-120`).
- `Config` (`:11-70`) takes `byte[]` (not `ReadOnlyMemorySlice<byte>`):
  - `SetSubstitution(long loc, byte sub)` / `SetSubstitution(long loc, byte[] sub)` (`:25-36`) — stores byte-by-byte into `SortedList<long, byte> _substitutions` (silently overwrites collisions).
  - `SetAddition(long loc, byte[] addition)` (`:38-41`) — `_additions[loc] = addition` (silently overwrites prior additions at the same `loc`).
  - `SetRemove(RangeInt64 section)` (`:43-48`) — delegates directly to `SetMove(section, long.MaxValue)`.
  - `SetMove(RangeInt64 section, long loc)` (`:50-69`) — throws `NotImplementedException` if `loc <= section.Max`, `ArgumentException` if `_moveRanges.Collides(section)` (inclusive overlap; adjacent `[10..19]` and `[20..29]` do not collide), and `ArgumentException` if `_moveRanges.IsEncapsulated(loc)`.

#### Six Verified Bugs & Hazards in `BinaryFileProcessor`

| # | Bug / Hazard | Primary Source Location | Impact on AutoQACNative |
|---|---|---|---|
| 1 | **`HasProcessing` omits `_additions`** | `BinaryFileProcessor.cs:22-23` (`_moves?.Count > 0 \|\| _substitutions?.Count > 0`) | Any addition-only config silently bypasses all processing in `Read()` (`:345-350`). |
| 2 | **`SetRemove` leaks all removed bytes into RAM** | `BinaryFileProcessor.cs:43-48, 234-247` | Because `SetRemove` is `SetMove(section, long.MaxValue)`, every excised ITM/GRUP allocates `new byte[moveRange.Width]` and appends it to `_activeMoves[long.MaxValue]` for the entire stream lifetime. |
| 3 | **Offset-0 full-buffer removal infinite-position bug** | `BinaryFileProcessor.cs:128-132` (`if (bufferEnd != 0 \|\| _position != 0) _position += ...`) | If removals clear the entire first buffer (`_position == 0` -> `bufferEnd == 0`), `_position` stays `0` on the next `GetNextBuffer()`, re-applying `[0..bufferLen-1]` edits to subsequent chunks! |
| 4 | **`SetAddition` placement hazards around `SetRemove`** | `BinaryFileProcessor.cs:138-142, 225-306` | `SetRemove([start..end])` + `SetAddition(start, newBytes)` works *only* because `moveFromKey < additionKey` is strict `<` (`:225`), running the addition first. Placing an addition inside `(start, end]` corrupts the stream; placing an addition at `end + 1 == source.Length` (EOF) is **silently dropped** because `GetNextBuffer()` sets `done = true` immediately on `bufferEnd == 0` (`:138-142`). |
| 5 | **`SetSubstitution` dropped on cross-buffer `extraRead`** | `BinaryFileProcessor.cs:146-164`; `BinaryProcessorTests.cs:128-131` (`Substitutions_OnExtraRead` `//ToDo`) | Substitutions falling into a cross-buffer move's `extraRead` tail are never applied. |
| 6 | **Short-read corruption & broken `Length`/`Position`** | `BinaryFileProcessor.cs:93, 97, 131, 243` | Advances `_position += _buffer.Length + extraRead` instead of actual bytes read; single `source.Read` without looping; `Length` returns unpatched `source.Length`; `Position` drifts on size changes. |

#### Objective Verdict: Custom Sorted Range-Patcher vs. `BinaryFileProcessor`
**Do NOT use `BinaryFileProcessor`.** AutoQACNative's surgical writer never performs forward byte moves; every edit is a **non-overlapping source-range replacement** `[StartOffset, EndOffsetExclusive) -> ReadOnlyMemory<byte>`:
- **ITM / empty-GRUP excision:** `[start, endExcl) -> Empty`
- **Variable-length replacement (`TES4`, UDR record, stripped `WRLD`):** `[start, endExcl) -> replacementBytes`
- **4-byte `GRUP` size patch:** `[grupLoc + 4, grupLoc + 8) -> uint32LE`

A dedicated ~50-line sorted range-patcher (validate sorted & non-overlapping in source coordinates, stream untouched gaps directly from `source` to `dest` via chunked copy, emit replacement slices, verify exact total output bytes) — matching the pattern Mutagen itself uses in `ModDecompressor.cs:40-101` — uses **O(1) memory for deletions**, handles offset 0 and EOF cleanly, works identically on `MemoryStream` (Passes 1–3) and `FileStream` (atomic final write), and eliminates all six `BinaryFileProcessor` defects.

---

## 2. Single-Record UDR Serialization

### 2.1 Exact Mapping of the 11 Non-`NAVM` xEdit UDR Signatures

Verified across `Mutagen.Bethesda.Skyrim` and `Mutagen.Bethesda.Fallout4`:

| Signature | Skyrim Type (`Mutagen.Bethesda.Skyrim`) | Fallout 4 Type (`Mutagen.Bethesda.Fallout4`) | Base Class | Source Lines (Skyrim / FO4) |
| :--- | :--- | :--- | :--- | :--- |
| `REFR` | `PlacedObject` | `PlacedObject` | `SkyrimMajorRecord` / `Fallout4MajorRecord` | `PlacedObject_Generated.cs:3691` / `:4472` |
| `ACHR` | `PlacedNpc` | `PlacedNpc` | `SkyrimMajorRecord` / `Fallout4MajorRecord` | `PlacedNpc_Generated.cs:2101` / `:2402` |
| `ACRE` | **Does not exist** | **Does not exist** | *(Oblivion/FO3/FNV only)* | Verified absent repo-wide |
| `PGRE` | `PlacedTrap` | `PlacedTrap` | `APlacedTrap` | `PlacedTrap_Generated.cs:783` / `:815` |
| `PMIS` | `PlacedMissile` | `PlacedMissile` | `APlacedTrap` | `PlacedMissile_Generated.cs:783` / `:815` |
| `PARW` | `PlacedArrow` | `PlacedArrow` | `APlacedTrap` | `PlacedArrow_Generated.cs:783` / `:815` |
| `PBAR` | `PlacedBarrier` | `PlacedBarrier` | `APlacedTrap` | `PlacedBarrier_Generated.cs:783` / `:815` |
| `PBEA` | `PlacedBeam` | `PlacedBeam` | `APlacedTrap` | `PlacedBeam_Generated.cs:783` / `:815` |
| `PCON` | `PlacedCone` | `PlacedCone` | `APlacedTrap` | `PlacedCone_Generated.cs:783` / `:815` |
| `PFLA` | `PlacedFlame` | `PlacedFlame` | `APlacedTrap` | `PlacedFlame_Generated.cs:783` / `:815` |
| `PHZD` | `PlacedHazard` | `PlacedHazard` | `APlacedTrap` | `PlacedHazard_Generated.cs:783` / `:815` |

All 8 projectile/hazard types share `APlacedTrap`, which custom-serializes `NAME` (`APlacedTrap.cs:100-132` Skyrim / `:69-101` FO4: `Hazard` on `PlacedHazard`, `Projectile` on the other 7).

### 2.2 Standalone Single-Record `WriteToBinary(MutagenWriter)` Mechanics & Pitfalls

**Call chain:**
1. `MajorRecordBinaryTranslationMixIn.WriteToBinary(this IMajorRecordGetter item, MutagenWriter writer, TypedWriteParams translationParams = default)` (`Mutagen.Bethesda.Core/Plugins/Records/MajorRecord_Generated.cs:1741-1750`).
2. Concrete `*BinaryWriteTranslation.Write` (e.g., `PlacedObject_Generated.cs:6579-6591` Skyrim / `:7865-7877` FO4) -> `PluginUtilityTranslation.WriteMajorRecord(...)` (`PluginUtilityTranslation.cs:581-617`):
   - `using (HeaderExport.Record(writer, type))` writes 4-byte signature + 4-byte placeholder length (`HeaderExport.cs:48-71`) and backfills `ContentLength` on `Dispose()` (`HeaderIncludedInLength == false` for `ObjectType.Record`, `RecordConstants.cs:64`).
   - `WriteEmbedded` (`MajorRecord_Generated.cs:1635-1645`) writes: `MajorRecordFlagsRaw` (4 B), `FormKey` via `FormKeyBinaryTranslation.Write(writer, item, reference: false)` (4 B), `VersionControl` (4 B), `FormVersion` (2 B), `Version2` (2 B).
   - `if (item.IsDeleted) return;` (`PluginUtilityTranslation.cs:598`) — emits **zero** subrecords if `IsDeleted` is still set.
   - Sets `writer.MetaData.FormVersion = item.FormVersion` (`:600`), wraps compression via `CompressionExport.Compression(item.IsCompressed, writer, out var writerToUse)` (`:601-608`), invokes `writeRecordTypes`, and resets `FormVersion = null`.

#### Four Critical Pitfalls Verified in Primary Source

1. **`WritingBundle.SeparatedMasterPackage` is `internal` (`WritingBundle.cs:24`):**
   - `FormKeyBinaryTranslation.Write` (`FormKeyBinaryTranslation.cs:86`) does **not** consult public `WritingBundle.MasterReferences` (`WritingBundle.cs:22`); it executes:
     ```csharp
     var formID = writer.MetaData.SeparatedMasterPackage!.GetFormID(item.FormKey);
     ```
   - The sole assignment in `Mutagen.Bethesda.Core` is inside `internal sealed class ModHeaderWriteLogic` (`ModHeaderWriteLogic.cs:170`).
   - **Standalone workaround:** Construct `IReadOnlySeparatedMasterPackage` publicly via `SeparatedMasterPackage.Factory(release, modKey, masterStyle, masterRefCollection, masterFlagLookup: null)` (`SeparatedMasterPackage.cs:54-70`; `SeparateMasterLoadOrders` is `false` for both Skyrim and Fallout 4 at `GameConstants.cs:327, 458`, so `masterFlagLookup` is unused and `NotSeparatedMasterPackage` is returned). Assign `WritingBundle.SeparatedMasterPackage` using .NET 8+ `[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_SeparatedMasterPackage")]` (or a cached `PropertyInfo`) and guard with a startup/unit test against NuGet upgrades.
2. **`CompressionExport.Dispose()` disposes `OriginalWriter.BaseStream` (`CompressionExport.cs:46-54`):**
   - Line 51 creates `new ZLibStream(OriginalWriter.BaseStream, CompressionMode.Compress)` **without `leaveOpen: true`**. Disposing `ZLibStream` closes the underlying `MemoryStream`/`FileStream` right before `HeaderExport.Dispose()` (`HeaderExport.cs:137-138`) seeks back to backfill `ContentLength`, throwing `ObjectDisposedException`. (Mutagen's own tests avoid this only because `GroupBinaryWriteTranslation` writes into `Noggog.MemoryTributary`, whose `Dispose()` is a no-op.)
   - **Fix:** Always clear `copy.IsCompressed = false` after `DeepCopy()` of the winning **Master** placed reference. If compressed output is ever wanted, serialize uncompressed first and manually wrap with 4-byte LE uncompressed length + `ZLibStream(..., leaveOpen: true)` + set `0x0004_0000`.
3. **`WritingBundle.StringsWriter == null` silently writes inline text (`StringBinaryTranslation.cs:317-346`):**
   - When `StringsWriter == null`, `StringBinaryTranslation.Write` neither throws nor preserves numeric `.STRINGS` IDs — it writes `item.String ?? string.Empty` as an inline null-terminated non-localized string. On a localized **Plugin** (`TES4.Localized == true`), this corrupts the subrecord (the game engine reads the first 4 bytes as a `uint32` lstring ID).
   - When `StringsWriter != null`, it unconditionally registers a fresh sequential ID starting from `1` (`StringsWriter.cs:25, 71`).
4. **Transitive Master `FormKey`s throw `UnmappableFormIDException` (`SeparatedMasterPackage.cs:116-128`):**
   - `NotSeparatedMasterPackage.GetFormID(FormKey)` resolves `formKey.ModKey` strictly against the target **Plugin**'s direct `MAST` list + `CurrentMod`.
   - If the winning **Master**'s placed reference contains **any** `FormKey` (e.g., `NAME`, `XLKR`, `XOWN`, `XEZN`, `XLCN`, `XACT`, or a `VMAD` script property) belonging to a transitive **Master** not listed in the target **Plugin**'s direct `MAST` entries, `WriteToBinary` throws `UnmappableFormIDException`.
   - **Pre-flight guard:** Before serializing, check `copy.FormKey` and every `copy.EnumerateFormLinks()` entry (ignoring `FormKey.Null` / `FormKey.None`) against `targetSeparatedMasters.TryLookupModKey(fk.ModKey, reference: true, out _, out _)`. [Design surgical binary-patch writer and hybrid semantic ITM comparator](https://github.com/evildarkarchon/AutoQACNative/issues/13) must decide policy when an unmapped transitive **Master** `FormKey` is encountered (skip as un-undeletable warning to honor strict `MAST` preservation vs. fallback to an earlier declared-**Master** override vs. appending the missing `MAST`).

#### UDR Mutation & `DeepCopy()` Details (Skyrim vs. Fallout 4)
- `DeepCopy()` preserves `FormKey` (`MajorRecord_Generated.cs:1478-1481`), `MajorRecordFlagsRaw` (`:1521` — including `CompressedFlag`, which must be cleared!), `VersionControl` (`:1525`), `EditorID` (`:1529`), `FormVersion` (`SkyrimMajorRecord_Generated.cs:1553`, `Fallout4MajorRecord_Generated.cs:1553`), and `Version2` (`:1557`).
- **Skyrim vs. Fallout 4 placed-ref APIs:**
  - Skyrim `IPlaced` (`Mutagen.Bethesda.Skyrim/Interfaces/Link/IPlaced.cs:5-54`) exposes shared mutable `Placement?`, `EnableParent?`, etc.; Fallout 4 `IPlaced` (`Mutagen.Bethesda.Fallout4/Interfaces/Link/IPlaced_Generated.cs:15-19`) is an **empty marker interface** — dispatch per concrete type (`PlacedObject`, `PlacedNpc`, `APlacedTrap`).
  - Skyrim uses nullable `Placement? Placement` (`PlacedObject_Generated.cs:6557`, omitted when `null`); Fallout 4 uses inline non-nullable `P3Float Position` & `P3Float Rotation` (`PlacedObject_Generated.cs:720-724, 7836-7844`, always emits `DATA`).
- **Flags:** There is no `IsInitiallyDisabled` property on `MajorRecord`. Set `copy.IsDeleted = false`, `copy.IsCompressed = false`, and `copy.MajorRecordFlagsRaw |= Constants.InitiallyDisabled` (`0x0000_0800`). Test persistence via `(copy.MajorRecordFlagsRaw & 0x0000_0400) != 0` (`Persistent` is not on `SkyrimMajorRecordFlag` / `Fallout4MajorRecordFlag`, only on concrete placed-ref `MajorFlag` enums).
- **Do NOT use `Mutagen.Bethesda.Skyrim.IPlacedExt.Disable()` (`Extensions/IPlacedExt.cs:15-44`):** (a) it guards on `if (placed.EnableParent != null)` (`:36`) and fails to create `XESP` when `EnableParent == null`; (b) it sets `Z = -30000` unconditionally without checking `Persistent`; (c) it does not clear `TeleportDestination` (`XTEL`); (d) it does not exist in Fallout 4.
- **`EnableParent` (`XESP`) & `TeleportDestination` (`XTEL`):** Assign `new EnableParent { Flags = EnableParent.Flag.SetEnableStateToOppositeOfParent }` with `Reference.FormKey = new FormKey(Skyrim/Fallout4.esm, 0x000014)` (`Mutagen.Bethesda.Skyrim.Constants.Player` `:12` / `Mutagen.Bethesda.Fallout4.Constants.Player` `:14`; `Unknown` defaults to 3 zero bytes). Clear `placedObj.TeleportDestination = null` on `PlacedObject`.
- **`FormVersion`:** Verified none of the 10 placed-ref types branch on `FormVersion` during binary read or write in either game.
- **Fallout 4 `PlacedObject` quirks:**
  - `PlacedObject.xml:53, 61` defines two `XLIB` fields (`LeveledItemBaseObject` and `LocationRefType`); parser disambiguates by `lastParsed.ParsedIndex` / `recordParseCount` (`PlacedObject_Generated.cs:8147-8170`).
  - `PlacedObjectMapMarker.Name` (`PlacedObject.xml:213`, `PlacedObjectMapMarker_Generated.cs:63, 1152-1157`) is **non-nullable** (`TranslatedString Name = string.Empty`), so any Fallout 4 `PlacedObject` with `MapMarker != null` unconditionally writes a `FULL` subrecord.

---

### 2.3 Exhaustive `TranslatedString` Audit Across All UDR Types & Localized `.STRINGS` Rules

Verified across all XML definitions (`PlacedObject.xml`, `PlacedNpc.xml`, `PlacedTrap.xml`) and every transitively referenced subrecord type (`VirtualMachineAdapter`, `Patrol`, `ActivateParents`, `EnableParent`, `LinkedReferences`, `LockData`, `TeleportDestination`, `WaterVelocity`, `PlacedObjectLighting`, `PlacedObjectRadio`, `PlacedObjectSpline`, `ProjectedDecal`, `NavigationDoorLink`, `MapMarker`/`PlacedObjectMapMarker`, `Ownership`, etc.):

| UDR Type(s) | Skyrim `TranslatedString` Fields | Fallout 4 `TranslatedString` Fields |
| :--- | :--- | :--- |
| `PlacedNpc` (`ACHR`) | **None** | **None** |
| `APlacedTrap` (`PGRE`, `PMIS`, `PARW`, `PBAR`, `PBEA`, `PCON`, `PFLA`, `PHZD`) | **None** | **None** |
| `PlacedObject` (`REFR`) | **`MapMarker?.Name`** (`XMRK` -> `FULL`, `StringsSource.Normal`, nullable `TranslatedString?`; `PlacedObject.xml:163`, `MapMarker_Generated.cs:63, 1123-1125`) | **`MapMarker?.Name`** (`XMRK` -> `FULL`, `StringsSource.Normal`, **non-nullable** `TranslatedString`; `PlacedObject.xml:213`, `PlacedObjectMapMarker_Generated.cs:63, 1152-1157`) |

- `XATO` (`ActivationPrompt`) exists only in `Mutagen.Bethesda.Fallout3`; `ActivateTextOverride` (`RNAM`/`ATTX`) lives on base forms, not placed references; FO4 `Comments` (`MNAM`) and `VMAD` strings are non-translated plain strings.
- **Per-Plugin `.STRINGS` Isolation (`StringsFolderLookupFactory.cs:64-138`):** `StringsFolderLookupFactory.InternalFactory(ModKey)` filters loose and archived `strings/` files strictly by `modKey.Name.Equals(modName, StringComparison.OrdinalIgnoreCase)` (`:73, 107`). A localized **Plugin** resolves numeric `.STRINGS` IDs **exclusively from its own `<ModName>_<Lang>.STRINGS` table** — it can never reference a **Master**'s `.STRINGS` ID. Also note `TranslatedString.DeepCopy()` (`TranslatedString.cs:308-322`) drops `StringsKey`.
- **Exact Localized-Plugin UDR Guard (`(tes4Header.Flags & 0x80) != 0`):**
  - `PlacedNpc` & all 8 `APlacedTrap` types: **0 localized strings — always safe** for standalone `WriteToBinary` (`StringsWriter = null`).
  - `PlacedObject` (Skyrim): safe iff `placedObj.MapMarker?.Name == null`; triggers localized `FULL` guard iff `placedObj.MapMarker?.Name != null`.
  - `PlacedObject` (Fallout 4): safe iff `placedObj.MapMarker == null`; triggers localized `FULL` guard whenever `placedObj.MapMarker != null` (since `PlacedObjectMapMarker.Name` is non-nullable and unconditionally emits `FULL`).

---

## 3. `TES4` Header & `WRLD\OFST` Surgical Patching

### 3.1 `TES4` Structure, Standalone Round-Trip Hazards, `ONAM`, `HEDR.NumRecords`, `INCC`, and Master/ESL Validation

**Primary sources:**
- `Mutagen.Bethesda.Skyrim/Records/SkyrimModHeader.{xml,cs}` & `SkyrimModHeader_Generated.cs`
- `Mutagen.Bethesda.Fallout4/Records/Fallout4ModHeader.{xml,cs}` & `Fallout4ModHeader_Generated.cs`
- `Mutagen.Bethesda.Core/Plugins/Binary/Translations/ModHeaderWriteLogic.cs`
- `Mutagen.Bethesda.Core/Plugins/Binary/Translations/ExtraLengthHeaderExport.cs`
- `Mutagen.Bethesda.Core/Plugins/Binary/Translations/ListBinaryTranslation.cs:934-970`
- `Mutagen.Bethesda.Core/Plugins/Records/MasterReference_Generated.cs:1008-1021`
- `Mutagen.Bethesda.Core/Plugins/Utility/HeaderVersionHelper.cs`
- `Mutagen.Bethesda.Core/Plugins/Analysis/DI/RecordCompactionCompatibilityDetector.cs`
- `Mutagen.Bethesda.Core/Plugins/Masters/MasterStyle.cs`

#### `TES4` Layout
- **24-byte header** (`ModHeaderLength = 24`, `GameConstants.cs:265, 390`): `TES4` (`0..4`), `uint32 ContentLength` (`4..8`), `HeaderFlag Flags` (`8..12`: `Master = 0x01`, `Localized = 0x80`, `Small = 0x200`), `FormID` (`12..16`), `Version` (`16..20`), `ushort FormVersion` (`20..22`), `ushort Version2` (`22..24`).
- **Modeled subrecords (write order):**
  - **Skyrim (`SkyrimModHeader_Generated.cs:1976-2026`):** `HEDR` (`float Version`, `uint NumRecords`, `uint NextFormID`), `OFST`, `DELE`, `CNAM`, `SNAM`, repeated `MAST` + optional `DATA` (`UInt64`), `[XXXX+]ONAM`, `INTV` (`Int32?`), `INCC` (`Int32?`).
  - **Fallout 4 (`Fallout4ModHeader_Generated.cs:2226-2291`):** `HEDR`, `OFST`, `DELE`, `CNAM`, `SNAM`, repeated `MAST` + optional `DATA`, `[XXXX+]ONAM`, `SCRN` (`ByteArray?`), repeated `TNAM` (`uint32 FormType` + `FormLink[]`), `INTV` (`ByteArray?` — byte array in FO4 vs. `Int32` in Skyrim), `INCC` (`Int32?`).

#### Why Surgical Subrecord Patching Beats `ModHeader.CreateFromBinary` -> `WriteToBinary`
While `SkyrimModHeader.CreateFromBinary`/`Fallout4ModHeader.CreateFromBinary` + `WriteToBinary` do not alter `MAST`/`DATA`, `HEDR.Version`, or `NextFormID`, round-tripping `TES4` via typed Mutagen objects has **three hazards**:
1. **Silently drops unmodeled/unknown `TES4` subrecords** (`SkyrimModHeader_Generated.cs:2172-2174`, `Fallout4ModHeader_Generated.cs:2453-2455` — e.g., `SCRN` or `TNAM` in Skyrim).
2. **Requires internal `WritingBundle.SeparatedMasterPackage`** whenever `ONAM` or FO4 `TNAM` is non-empty.
3. **Reorders non-canonical subrecords.**

**Recommended zero-loss approach:** Enumerate `ModHeaderFrame.EnumerateSubrecords()` (`HeaderExt.cs:604-607`, which handles `XXXX` automatically), rewrite `HEDR.NumRecords` (bytes `4..8` of `HEDR`), update/insert/remove `INCC` and `[XXXX+]ONAM`, copy all other subrecords byte-for-byte untouched, patch `Flags` (offset `8..12`) and `ContentLength` (offset `4..8`) in the 24-byte `TES4` header.

#### `ONAM` Overflow (`> 65,535` Bytes / `>= 16,384` FormIDs) & Per-Game Rules
- Both `SkyrimModHeader.xml:16` and `Fallout4ModHeader.xml:16` declare `overflowRecordType="XXXX"`.
- `ListBinaryTranslation.Write(..., overflowRecord: RecordTypes.XXXX)` (`ListBinaryTranslation.cs:934-970`) -> `ExtraLengthHeaderExport.Dispose()` (`ExtraLengthHeaderExport.cs:26-46`):
  - If `N * 4 <= 65,535` (`<= 16,383` FormIDs): writes `ONAM` + `uint16(N * 4)` + `N * 4` FormID bytes.
  - If `N * 4 > 65,535` (`>= 16,384` FormIDs): writes `XXXX` (10 bytes: `XXXX` + `0x0004` + `uint32(N * 4)`), then `ONAM` with 2-byte length `0x0000`, then `N * 4` FormID bytes.
- Both mutable (`SkyrimModHeader_Generated.cs:2167-2171`, `Fallout4ModHeader_Generated.cs:2448-2452`) and overlay (`SkyrimModHeader_Generated.cs:2403-2407`) readers parse `XXXX` via `ParseResult.OverrideLength`.
- **Policy mismatch in `ModHeaderWriteLogic`:** `ModHeaderWriteLogic.cs:429-470` checks `mod.ListsOverriddenForms` (always `true` in `SkyrimMod.cs:30` and `Fallout4Mod.cs:45`) and defaults to `OverriddenFormsOption.NoCheck` (`BinaryWriteParameters.cs:119`). AutoQACNative must rebuild `ONAM` itself per the settled xEdit rules from [Decide QAC parity and Mutagen divergence policy](https://github.com/evildarkarchon/AutoQACNative/issues/5) (non-persistent overridden **Master** records of `NAVM`, `LAND`, placed-ref signatures, `SCEN`, `DLBR`, `DIAL`, `INFO` — emitted on ESM/ESL and stripped on `.esp` in Skyrim SE/AE; emitted on **all** Fallout 4 **Plugins** including `.esp`).

#### `HEDR.NumRecords` & `INCC`
- **`INCC`:** Mutagen **never computes or updates `INCC`** anywhere in `ModHeaderWriteLogic.cs` or `SkyrimMod`/`Fallout4Mod`. AutoQACNative must compute it directly (count of surviving interior `CELL` records).
- **`HEDR.NumRecords`:** Mutagen's `SkyrimModCommon.GetRecordCount` (`SkyrimMod_Generated.cs:11936-12055`, `SkyrimMod.cs:565-612`) and `Fallout4ModCommon.GetRecordCount` (`Fallout4Mod_Generated.cs:12642-12773`, `Fallout4Mod.cs:531-582`) contain counting bugs (omitting `WorldChildren` GroupType 1 and `TopCell` child groups, and overcounting `DIAL`/`QUST` without child groups). Surgical patching with `RecordLocator` (`interest: null`) avoids this completely: `HEDR.NumRecords = survivingMajorRecords + survivingGrups` (excluding `TES4`).

#### `.esm` / `.esl` Flags & Lower-Range ESL FormID Bounds
- **Flags (`SkyrimModHeader.cs:14-19`, `Fallout4ModHeader.cs:14-19`, `Constants.cs:13-15`, `GameConstants.cs:329, 460`):** `Master = 0x0000_0001`, `Localized = 0x0000_0080`, `Small = 0x0000_0200` (`MediumMasterFlag` is `null` for SSE & FO4).
- **`ModHeader.MasterStyle`** (`ModHeader.cs:78`, `MasterStyle.cs:9-23`): Derived solely from `Flags & 0x200`, not from filename extension. `BinaryWriteParameters` (`:131-154`) does not enforce `.esm -> Master` or `.esl -> Master + Small`; AutoQACNative must enforce extension-derived flags itself per [Decide QAC parity and Mutagen divergence policy](https://github.com/evildarkarchon/AutoQACNative/issues/5).
- **Lower-Range ESL Bounds (`HeaderVersionHelper.cs:7-52`, `RecordCompactionCompatibilityDetector.cs:58-101`, `ModHeaderWriteLogic.cs:384-423`):**
  - Upper mask: `FormID.SmallIdMask = 0x0000_0FFF` (`FormID.cs:30`); high lower-bound: `DefaultHighRangeFormID = 0x800` (`GameConstants.cs:323, 454`).
  - **Skyrim SE/AE:** `UseLowerRangeFormIDVersion = 1.71f` (`GameConstants.cs:324, 348`); `_allowedLowerRangeReleases = { SkyrimSE, SkyrimSEGog, EnderalSE }` (`SkyrimMod.cs:55-60` — excludes `SkyrimLE`, `SkyrimVR`, and `EnderalSEGog`!). Allowed local ID range is `0x000..0xFFF` iff `HEDR.Version >= 1.71f` on an allowed release **and** `MasterCount > 0`; otherwise `0x800..0xFFF`.
  - **Fallout 4:** `UseLowerRangeFormIDVersion = 1.00f` (`GameConstants.cs:453, 455`), `allowedReleases: null` (`Fallout4Mod.cs:52-60`). Allowed local ID range is `0x000..0xFFF` iff `HEDR.Version >= 1.00f` **and** `MasterCount > 0`; for `0.95f`, `0x800..0xFFF`.
  - Note: Both Skyrim and Fallout 4 have `SeparateMasterLoadOrders == false`, so `NotSeparatedMasterPackage` encodes all masters in a flat `0..254` table (`SeparatedMasterPackage.cs:155-167`); ESL bounds constrain local FormIDs of new records originating in `CurrentMod`.

---

### 3.2 `WRLD` & `WRLD\OFST` Surgical Stripping

**Primary sources:**
- `Mutagen.Bethesda.Skyrim/Records/Major Records/Worldspace.xml:45`, `Mutagen.Bethesda.Fallout4/Records/Major Records/Worldspace.xml:45`
- `Mutagen.Bethesda.Core/Plugins/Binary/Headers/MajorRecordHeader.cs:250-541`
- `Mutagen.Bethesda.Core/Plugins/Binary/Headers/SubrecordHeader.cs:164-450`
- `Mutagen.Bethesda.Core/Plugins/Binary/Headers/HeaderExt.cs:276-607`
- `Mutagen.Bethesda.Core/Plugins/Binary/Translations/RecordSpanExtensions.cs:9-48, 272-343`
- `Mutagen.Bethesda.Core/Plugins/Binary/Streams/Decompression.cs:11-78`
- `Mutagen.Bethesda.Core/Plugins/Binary/Translations/ByteArrayBinaryTranslationExt.cs:8-53`

#### Compression & `XXXX` Framing Facts
- **Compression library:** All major-record decompression and compression in `Mutagen.Bethesda.Core` uses BCL **`System.IO.Compression.ZLibStream`** (`Decompression.cs:17, 39, 66`, `CompressionExport.cs:51`, `AListGroupOverlay.cs:48`). (`ICSharpCode.SharpZipLib` is used solely for BSA/BA2 archives.)
- **`WRLD\OFST` overflow:** Both Skyrim and Fallout 4 define `<ByteArray name="OffsetData" recordType="OFST" overflowRecordType="XXXX" />` (`Worldspace.xml:45`). When `OFST` exceeds 65,535 bytes, a 10-byte `XXXX` subrecord immediately precedes `OFST` (`Header.ContentLength == 0`).
- **`RecordSpanExtensions.EnumerateSubrecords` (`RecordSpanExtensions.cs:9-48`):** Transparently absorbs `XXXX` via `HandleOverflow` (`GameConstants.HeaderOverflow` contains `RecordTypes.XXXX` at `GameConstants.cs:47`), yielding a single `SubrecordPinFrame` with:
  - `pin.Location`: offset of `OFST` header relative to start of `MajorRecordFrame` (includes 24-byte major header)
  - `pin.LengthOverrideRecordLocation`: `int?` offset of the preceding `XXXX` subrecord (non-null iff `XXXX` was present)
  - `pin.TotalLength`: `6 + uint32OverflowLen`
  - `pin.EndLocation`: `pin.Location + pin.TotalLength`

#### Safe vs. Broken `HeaderExt` Overloads for `XXXX`-Prefixed Subrecords

| API | Status | Reason & Citation |
|---|---|---|
| `majorFrame.EnumerateSubrecords()` / `foreach (var sub in majorFrame)` | **SAFE** | Preserves `LengthOverrideRecordLocation` and full 32-bit `TotalLength` (`HeaderExt.cs:594-597`, `RecordSpanExtensions.cs:9-48`). |
| `majorFrame.TryFindSubrecord(RecordTypes.OFST, out SubrecordPinFrame pin)` | **SAFE** | Calls `find.Value.Shift(majorFrame.HeaderLength)` (`HeaderExt.cs:348-358`, `SubrecordHeader.cs:435-441`), shifting both `Location` and `LengthOverrideRecordLocation`. |
| `TryFindSubrecord(this MajorRecordFrame, params RecordType[])` | **BROKEN** | Calls `.Frame.Pin(...)`, **dropping `LengthOverrideRecordLocation`** (`HeaderExt.cs:382-390`). |
| `TryFindSubrecordAfter(...)` | **BROKEN** | **Drops `LengthOverrideRecordLocation`** (`HeaderExt.cs:399-408`). |
| `TryFindSubrecord(this MajorRecordFrame, RecordType, int offset, out SubrecordPinFrame)` | **BROKEN** | Reconstructs `SubrecordPinFrame` from the 16-bit header length (`0`), **truncating `OFST` to 0 bytes AND dropping `LengthOverrideRecordLocation`** (`HeaderExt.cs:418-428`). |

#### Exact Surgical Algorithm to Strip `WRLD\OFST`
Given a `WRLD` `RecordLocationMarker` at `[wrldStart..wrldEnd]` (`origTotalLen = wrldEnd - wrldStart + 1`) inside top-level `GRUP (WRLD)` at `wrldParentGrupLoc`:
1. Wrap raw bytes `[wrldStart..wrldEnd]` in `MajorRecordFrame rawFrame = new(constants, rawBytes)` and record `bool wasCompressed = rawFrame.IsCompressed`.
2. If `wasCompressed`, decompress via `MajorRecordFrame workFrame = rawFrame.Decompress(out _)` — remembering `workFrame.HeaderData` still has `CompressedFlag` (`0x40000`) set (`MajorRecordHeader.cs:463`)! Otherwise `workFrame = rawFrame`.
3. Locate `OFST` via `workFrame.TryFindSubrecord(RecordTypes.OFST, out SubrecordPinFrame ofstPin)` (or loop `EnumerateSubrecords()` if guarding against duplicate `OFST`). If absent, emit no edit.
4. Compute exact excise bounds relative to byte `0` of `workFrame.HeaderAndContentData`:
   - `int exciseStart = ofstPin.LengthOverrideRecordLocation ?? ofstPin.Location;` (captures preceding 10-byte `XXXX` automatically!)
   - `int exciseEnd = ofstPin.EndLocation;`
5. Concatenate `workFrame.HeaderAndContentData[24..exciseStart]` + `workFrame.HeaderAndContentData[exciseEnd..]` into `strippedContent`.
6. Build replacement `WRLD` bytes using `MajorRecordHeaderWritable` (`MajorRecordHeader.cs:250-404`):
   - **If recompressing (`wasCompressed == true`):** Write 4-byte LE `(uint)strippedContent.Length` + zlib-compressed `strippedContent` via `new ZLibStream(ms, CompressionLevel.Optimal, leaveOpen: true)` (**`leaveOpen: true` mandatory**), set `writable.ContentLength = (uint)compressedPayload.Length` and `writable.IsCompressed = true`.
   - **If emitting uncompressed:** Copy `strippedContent`, set `writable.ContentLength = (uint)strippedContent.Length`, and **explicitly set `writable.IsCompressed = false`**.
   - *(Fast path when `!wasCompressed`: patch only the 4-byte `ContentLength` at `wrldStart + 4` and excise `[wrldStart + exciseStart .. wrldStart + exciseEnd - 1]` directly via the sorted range-patcher without copying the rest of the `WRLD` record!)*
7. Propagate `long delta = newWrldBytes.Length - origTotalLen` to `wrldParentGrupLoc + 4` (top-level `GRUP (WRLD)` only; the sibling `GroupType 1` `WorldChildren` `GRUP` and `HEDR.NumRecords` are unaffected).

---

## 4. Known-Subrecord Schema Introspection & Unknown Subrecord Detection

### 4.1 `ILoquiRegistration` & `RecordTriggerSpecs` Audit

**Primary sources:**
- `Mutagen.Bethesda.Core/Plugins/Records/Mapping/` (`RecordTypeLookup.cs:7-45`, `AssociatedRecordTypesAttribute.cs:5-9`, `MajorRecordTypeEnumerator.cs:11-56`)
- `Mutagen.Bethesda.Core/Plugins/Internals/RecordTriggerSpecs.cs:3-36` & `RecordCollection.cs:6-155`
- `Mutagen.Bethesda.Core/InternalsPermissions.cs:3-13`
- `Mutagen.Bethesda.Generation/Modules/Plugin/TriggeringRecordModule.cs:141-353`
- Sample generated registrations verified: `Skyrim/{Weapon,Cell,Worldspace,PlacedObject,Npc,Quest,Race,Weather}_Generated.cs` and `Fallout4/{Weapon,Cell,Worldspace,PlacedObject,Npc,Quest,Race,Weather}_Generated.cs`

1. **`ILoquiRegistration` does not expose subrecords:** All `*_Registration` classes are `internal`, and `ILoquiRegistration` exposes only C# type metadata. Public mapping helpers (`RecordTypeLookup`, `MajorRecordTypeEnumerator`) map only major-record `RecordType`s (e.g., `WEAP`, `CELL`).
2. **`RecordTriggerSpecs` (`TriggerSpecs`) is `internal` AND provably defective for unknown-subrecord checking (`TriggeringRecordModule.cs:141-276`):**
   - **Defect 1 (False positives — omits `EDID`):** Base `MajorRecord` subrecords (`EDID`) are omitted from `AllRecordTypes` on every concrete record (`Weapon_Generated.cs:2323-2361` Skyrim / `:4036-4085` FO4).
   - **Defect 2 (False positives — omits non-triggering subrecords of direct `LoquiType` fields):** `GetAllRecordTypes` recurses only on `ContainerType` (`:203`) and `DictType` (`:241`), NOT direct `LoquiType` properties. Verified: `Weapon_Registration.TriggerSpecs.AllRecordTypes` omits `Model`'s `MODT`/`MODS` (`Model_Generated.cs:690-697`) and `Destructible`/`DestructionStage`'s `DSTF`/`DMDT`/`DMDS` (`Destructible_Generated.cs:783-797`, `DestructionStage_Generated.cs:738-765`).
   - **Defect 3 (False positives — omits custom-parsed subrecords):** FO4 `Race_Registration.TriggerSpecs.AllRecordTypes` (`Fallout4/Race_Generated.cs:5246-5325`) omits `RBPC` (consumed imperatively in `Fallout4/Race.cs:129`); `Weather_Registration.TriggerSpecs.AllRecordTypes` (`Skyrim/Weather_Generated.cs:3465-3491`) omits all 30 cloud texture subrecords (`00TX`..`M0TX`).
   - **Defect 4 (False negatives — child major-record pollution):** Recursing `ContainerType` causes `Cell_Registration.TriggerSpecs.AllRecordTypes` (`Skyrim/Cell_Generated.cs:2771-2820`) to include `LAND`, `NAVM`, `NVNM`, `REFR`, `NAME`, `XESP`, `XLKR`, `XSCL`, etc. Corrupt subrecords placed directly inside a `CELL` would falsely pass.
   - **Defect 5 (Sparse `XXXX`):** `XXXX` appears in `AllRecordTypes` only when a field declares `overflowRecordType="XXXX"` (`TriggeringRecordModule.cs:180-183`) — only **28 of 365** Skyrim and **34 of 438** Fallout 4 generated major-record files.

---

### 4.2 Exact Mechanics of `ThrowOnUnknownSubrecord` (Overlay vs. Mutable Mode)

**Primary sources:**
- `Mutagen.Bethesda.Core/Plugins/Binary/Parameters/BinaryReadParameters.cs:33` & `ParsingMeta.cs:74, 138`
- `Mutagen.Bethesda.Generation/Modules/Plugin/PluginTranslationModule.cs:1224-1291, 1358-1378, 1973-2023`
- `Mutagen.Bethesda.Core/Plugins/Records/MajorRecord_Generated.cs:1717-1730, 1845-1857`
- `Mutagen.Bethesda.Core/Plugins/Binary/Overlay/PluginBinaryOverlay.cs:68-107, 252-257, 314-321, 439-653`
- `Mutagen.Bethesda.Core/Plugins/Binary/Overlay/BinaryOverlayList.cs:375-408, 851-867`
- `Mutagen.Bethesda.Core/Plugins/Binary/Translations/ListBinaryTranslation.cs:660-701`
- `Mutagen.Bethesda.Core/Plugins/Cache/Internals/Implementations/Internal/ImmutableLoadOrderLinkCacheCategory.cs:100-103`

#### How Unknown Subrecords Propagate
- In both mutable (`MajorRecordBinaryCreateTranslation.FillBinaryRecordTypes`, `MajorRecord_Generated.cs:1717-1730`) and overlay (`MajorRecordBinaryOverlay.FillRecordType`, `MajorRecord_Generated.cs:1845-1857`), derived records chain `default:` down to `MajorRecord`, which throws `new SubrecordException(subRecord, formKey, majorRecordType, modKey, edid, "Unexpected subrecord")` whenever `ThrowOnUnknown == true`.
- Nested `ObjectType.Subrecord` types return `ParseResult.Stop` on `default:` (rewinding any preceding `XXXX` header), handing the unrecognized subrecord back to the parent `MajorRecord`'s loop, which then hits `default:` and throws `SubrecordException`.

#### Crucial Finding: `ThrowOnUnknownSubrecord = true` Works Per-Record in Overlay Mode!
1. **Opening the Plugin (`CreateFromBinaryOverlay`):** `PluginBinaryOverlay.FillModTypes` (`PluginBinaryOverlay.cs:68-107`) scans only `TES4` and top-level `GRUP` byte offsets. **Zero major-record subrecords are parsed.** Opening a **Plugin** with `ThrowOnUnknownSubrecord = true` will never abort due to an unknown subrecord in a major record. (Unknown subrecords in `TES4` do not throw either, because `*ModHeader` is not a `MajorRecord`.)
2. **Accessing a top-level group (`mod.Weapons`, `mod.Cells`):** `GroupMajorRecordCacheWrapper<T>.Factory` (`AGroup.cs:286-350`) and `CellBinaryOverlay.ParseRecordLocations` (`Cell.cs:442-460`) scan only 24-byte major-record headers. Still zero subrecords parsed.
3. **Materializing a single record (`group.TryGetValue(fk, out var rec)`, `cellSubBlock.Cells[i]`):** `*BinaryOverlay.*Factory` decompresses the record and **eagerly runs `ret.FillSubrecordTypes(..., fill: ret.FillRecordType)` across every subrecord header in that single major record** (leaving child major records in `CELL`/`WRLD`/`DIAL`/FO4 `QUST` lazy). Thus `try { ... } catch (SubrecordException)` isolates unknown-subrecord detection to that single record.

#### Five Verified Edge Cases & Caveats
1. **Overlay skips header-checking fixed-stride counted lists (`BinaryOverlayList.FactoryByCountPerItem` with `itemLength`, `BinaryOverlayList.cs:375-408`):** Advances `stream.Position` by `(itemLength + 6) * count` blindly; malformed subrecord types inside those bytes only throw `ArgumentException` lazily upon indexing `list[i]` (`:851-867`). Affected properties: Skyrim/FO4 `Npc.ActorEffect` (`SPCT`/`SPLO`), `Npc.Perks` (`PRKZ`/`PRKR`), `Race.ActorEffect` (`SPCT`/`SPLO`), FO4 `Terminal.Holotapes` (`COCT`/`CNTO`), FO4 `PlacedObject.PowerGridConnections` (`XWPG`/`XWPN`). **Mutable mode (`ListBinaryTranslation.ParsePerItem`, `ListBinaryTranslation.cs:660-701`) checks every element eagerly and throws `SubrecordException`.**
2. **`Weather.CustomRecordFallback` (`Skyrim/Weather.cs:194-216`, `Fallout4/Weather.cs:188-210`):** The sole record with `CustomRecordFallback` in both games. Unmatched subrecords (except `EDID`) are tested against `00TX`..`M0TX` (`0x58543030 + 0..29`); any other type **unconditionally throws `ArgumentException`** (wrapped in `SubrecordException` by `FillSubrecordTypes` / `MajorRecordParse`), even when `ThrowOnUnknown == false`.
3. **`XXXX` on records without `overflowRecordType="XXXX"` (`PluginTranslationModule.cs:1358-1378`):** Only 28/365 Skyrim and 34/438 Fallout 4 major-record types emit `case RecordTypeInts.XXXX:`. An unexpected `XXXX` on any other record throws `SubrecordException(..., XXXX)` when `ThrowOnUnknown == true` (fail-safe: preserves the record untouched rather than risking false ITM removal).
4. **Contextual subrecord shadowing:** If an unknown subrecord inside a nested sub-object shares a `RecordType` with a valid top-level subrecord on the parent `MajorRecord`, `ParseResult.Stop` causes the parent to consume it as that top-level field.
5. **NEVER insert a `ThrowOnUnknownSubrecord = true` overlay into an `ILinkCache`:** `ImmutableLoadOrderLinkCacheCategory.FillNextCacheDepth` (`ImmutableLoadOrderLinkCacheCategory.cs:100-103`) executes `.Catch((Exception ex) => { })`, silently swallowing `SubrecordException` and aborting enumeration of all remaining records of that type in that **Plugin**!

---

### 4.3 Evaluation of Unknown-Subrecord Detection Strategies

| Strategy | Public API? | Verdict & Operational Notes |
|---|---|---|
| **A: `RecordTriggerSpecs.AllRecordTypes` vs. raw `MajorRecordFrame`** | No (`internal`) | **Reject.** Proven both unsound (false positives on `EDID`, `MODT`/`MODS`, `DSTF`, `RBPC`, `00TX..M0TX`, `XXXX`) and incomplete (false negatives on `CELL` polluted with child record subrecords). |
| **B1: Per-record lazy overlay (`CreateFromBinaryOverlay(..., ThrowOnUnknownSubrecord = true)`)** | Yes (100% public) | **Viable with caveats:** Must never feed this overlay into `ILinkCache`; must still handle `CellBinaryOverlay.CustomEnd` interleaved `NAVM` bug (§5.3.2); and misses unknown subrecords inside the 5 fixed-stride counted lists unless those lists are enumerated. |
| **B2: Isolated single-record `T.CreateFromBinary(MutagenFrame)` on raw `MajorRecordFrame` slice (`ParsingMeta { ThrowOnUnknown = true }`)** | Yes (100% public) | **Strictest & cleanest validator.** Every major record (including polymorphic `GameSetting.CreateFromBinary` at `Skyrim/GameSetting.cs:18-41` and `ADamageType.CreateFromBinary` at `Fallout4/ADamageType.cs:10-21`) exposes `public [new] static T CreateFromBinary(MutagenFrame, TypedParseParams)`. Build a one-time `Dictionary<RecordType, Action<MutagenFrame>>` via `MajorRecordTypeEnumerator` + `RecordTypeLookup`. Handles `IsCompressed` automatically (`PluginUtilityTranslation.cs:98-101` — pass raw, un-decompressed bytes!), stops cleanly on single-record slices for `Cell`/`Worldspace`/`DialogTopic`/FO4 `Quest` (all check `if (frame.Reader.Complete) return;`), and strictly validates fixed-stride counted lists (`ListBinaryTranslation.cs:672`). Configure `ParsingMeta` with `MasterReferences`, `ModHeaderVersion`, `ThrowOnUnknown = true`, and `RecordInfoCache` (needed for `COED` / `ExtraData.FillBinaryOwnerCustom` and FO4 `RACE < 78`; note if `RecordInfoCache` has `linkCache != null` and a referenced FormKey is missing, `IsOfRecordType` throws `MissingRecordException` at `RecordTypeInfoCacheReader.cs:62`, which `ExtraData` does not catch!). Only run B2 on **candidate ITMs** (or records passing fast header/raw-byte prechecks) to keep overhead minimal. |
| **C: Built-in issue hooks / callbacks** | N/A | **None exist.** `ParsingMeta.ReportIssue` (`ParsingMeta.cs:93-96`) is an unimplemented no-op; `BinaryOverlayFactoryPackage` carries only `ParsingMeta` and `IFormVersionGetter?`. |

#### Raw `MajorRecordFrame` Subrecord Scanning Rules
- **No auto-decompression:** Check `if (frame.IsCompressed) frame = frame.Decompress(out _);` before `foreach (var sub in frame)`.
- **Never feed `frame.Decompress()` output to `T.CreateFromBinary` or overlay factories:** Because `Decompress` leaves `CompressedFlag` (`0x40000`) set (`MajorRecordHeader.cs:463`), pass the **original raw bytes** to Mutagen parsers/overlays.
- **`XXXX` is absorbed automatically:** `MajorRecordFrame.EnumerateSubrecords()` skips `XXXX` and sets `SubrecordPinFrame.LengthOverrideRecordLocation` and full 32-bit `Content.Length` (`RecordSpanExtensions.cs:9-48`).

---

## 5. In-Memory Multi-Pass Overlay Re-Evaluation via `IFileSystem`

### 5.1 `CreateFromBinaryOverlay(Stream)` vs. `CreateFromBinaryOverlay(ModPath)` vs. `ModFactory.ImportGetter`

| Capability | `CreateFromBinaryOverlay(Stream, release, modKey, param)` | `CreateFromBinaryOverlay(ModPath, release, param)` / `ModFactory.ImportGetter` |
|---|---|---|
| **Primary Sources** | `SkyrimMod_Generated.cs:6123-6136`<br>`Fallout4Mod_Generated.cs:6699-6712` | `SkyrimMod_Generated.cs:6112-6121, 23611-23644`<br>`Fallout4Mod_Generated.cs:6688-6697, 25282-25315`<br>`ModFactory.cs:169-172, 527-556` |
| **`ParsingMeta` / `MasterReferences`** | `ParsingMeta.Factory(param, release, modKey, stream)` (`ParsingMeta.cs:171-186`) | `ParsingMeta.Factory(param, release, path)` (`ParsingMeta.cs:156-169`) |
| **`RecordInfoCache`** | **`null`!** Throws **`NullReferenceException`** on `COED` (`ExtraData.Owner`) or FO4 `RACE < 78`. | **Populated:** `new RecordTypeInfoCacheReader(() => new MutagenBinaryReadStream(path, meta), path.ModKey, meta.LinkCache)` (`SkyrimMod_Generated.cs:23618`, `Fallout4Mod_Generated.cs:25289`). |
| **`StringsLookup`** | **`null`!** Localized plugins (`0x80`) silently mis-decode 4-byte string IDs as Windows-1252 garbage (`StringBinaryTranslation.cs:194-197`). | **Populated when `Localized` (`0x80`) is set:** `StringsFolderLookupOverlay.TypicalFactory(release.ToGameRelease(), path.ModKey, Path.GetDirectoryName(path.Path)!, param.StringsParam, fileSystem: param.FileSystem)` (`SkyrimMod_Generated.cs:23628-23632`, `Fallout4Mod_Generated.cs:25299-25303`). |
| **Disposal** | `shouldDispose: false` | `shouldDispose: true` (`Dispose()` disposes `_stream`). |

**Verdict:** `CreateFromBinaryOverlay(Stream)` is unsuitable for QAC multi-pass re-evaluation. Use `CreateFromBinaryOverlay(ModPath, release, param)` with a delegating `IFileSystem`.

---

### 5.2 Complete `IFileSystem` Audit & Virtual Wrapper Blueprint

#### Every Call Site Opening the Target `ModPath`
1. **`ModHeaderFrame.FromPath`** (`ModHeader.cs:179-191`, called by `ParsingMeta.Factory` at `ParsingMeta.cs:161`): calls **`fileSystem.GetOrDefault().FileStream.New(path, FileMode.Open, FileAccess.Read)`** (`ModHeader.cs:184`) — **NOT** `File.OpenRead`! Reads `TES4` and disposes immediately.
2. **Main overlay `_stream`** (`SkyrimMod_Generated.cs:23619-23621`, `Fallout4Mod_Generated.cs:25290-25292`): `new MutagenBinaryReadStream(path.Path, meta)` calls **`metaData.FileSystem.File.OpenRead(path.Path)`** (`MutagenBinaryReadStream.cs:34`).
   - Uses Noggog's buffered `BinaryReadStream` (4 KB buffer, `IsPersistantBacking == false`) — **no `MemoryMappedFile`**, no eager full-file copy. `_stream` remains open until `modOverlay.Dispose()`.
   - Top-level properties (`ModHeader`, `Weapons`, `Cells`, etc.) are uncached expression-bodied properties invoking `PluginBinaryOverlay.LockExtractMemory(_stream, min, max)` (`PluginBinaryOverlay.cs:914-935`), which locks `_stream`, seeks, reads that `GRUP` slice into a `byte[]`, and wraps it in an `OverlayStream`.
3. **`RecordTypeInfoCacheReader` lazy factory** (`SkyrimMod_Generated.cs:23618`, `Fallout4Mod_Generated.cs:25289`): lazily invokes `() => new MutagenBinaryReadStream(path, meta)` (`File.OpenRead`) on first `COED`/FO4 `RACE < 78` lookup, runs `RecordLocator.GetLocations`, and disposes that stream immediately.
4. **`BinaryReadParameters.Parallel`:** Never used in overlay mode (verified repo-wide: only 6 mutable-mode `FillBinaryRecordTypes` methods read `MetaData.Parallel`, slicing into `MutagenMemoryReadStream` without extra file handles). Concurrent reads on one overlay synchronize on `lock (stream)` in `LockExtractMemory`.

#### Zero `IFileSystem` Bypasses Verified Across the Entire Load & Strings/Archive Chain
- **`StringsFolderLookupOverlay.TypicalFactory`** (`StringsFolderLookupOverlay.cs:12-35, 80-89`): injects `_fileSystem = fileSystem.GetOrDefault()` and `_dataDirectory = new DataDirectoryInjection(dataDirectory)` (lazy `Lazy<DictionaryBundle>(isThreadSafe: true)` at `StringsFolderLookupFactory.cs:57-140`).
- **Loose `Strings\*`** (`StringsFolderLookupFactory.cs:62-86`): uses `_fileSystem.Directory.Exists`, `EnumerateFiles(..., fileSystem: _fileSystem)`, and the 4-argument `StringsLookupOverlay(file.Path, StringsSource, ..., fileSystem: _fileSystem)` (`StringsLookupOverlay.cs:64-69` -> `fileSystem.File.ReadAllBytes(path)`).
- **BSA / BA2 Archives** (`StringsFolderLookupFactory.cs:87-138`):
  - Discovery (`GetApplicableArchivePaths.cs:66-83`): `_fileSystem.Directory.Exists` & `EnumerateFilePaths`.
  - Ordering (`GetArchiveIniListings.cs:81-88`, `EnabledPluginListingsProvider.cs:28-35`, `PluginRawListingsReader.cs:26-30`): all route through `_fileSystem.File.*` / `_fileSystem.FileStream.New` (safely handles missing `plugins.txt`, and `CachedArchiveListingDetailsProvider.cs:115-118` always includes the target mod's own BSA/BA2).
  - Readers (`Archive.cs:89-95` -> `ArchiveReaderProvider.cs:33-56`):
    - **`BsaReader`** (`Mutagen.Bethesda.Core/Archives/Bsa/BsaReader.cs:52-55`): `fileSystem.GetOrDefault().File.Open(path.Path, FileMode.Open, FileAccess.Read, FileShare.Read)`.
    - **`Ba2Reader`** (`Mutagen.Bethesda.Core/Archives/Ba2/Ba2Reader.cs:21-24`): `fileSystem.GetOrDefault().File.Open(filename.Path, FileMode.Open, FileAccess.Read, FileShare.Read)`.

#### Virtual `IFileSystem` Wrapper Blueprint for Passes 2 & 3
Wrap the real `System.IO.Abstractions.FileSystem` and intercept only normalized case-insensitive matches for `targetModPath` (passing through `Strings\*`, `*.bsa`, `*.ba2`, INI, `plugins.txt` to disk):
1. **MUST intercept BOTH `IFile.OpenRead(string)` AND `IFileStreamFactory.New(...)`** (plus `IFile.Open`, `IFile.Exists`, `IFile.ReadAllBytes`, `IFileInfoFactory.New` for defensive completeness). Missing `IFileStreamFactory.New` breaks `ModHeaderFrame.FromPath` (`ModHeader.cs:184`).
2. **Wrap `new MemoryStream(patchedBytes, writable: false)` in a tiny `FileSystemStream` subclass** (`: FileSystemStream(new MemoryStream(bytes, writable: false), path, isAsync: false)`).
3. **Return a brand-new stream instance on every call** — `CreateFromBinaryOverlay` opens `targetModPath` at least twice (header + `_stream`), and a third+ time if `RecordTypeInfoCacheReader` triggers.
4. **Keep the real `Data\TargetPlugin.esp` `ModPath`** so `Path.GetDirectoryName(path.Path)!` points at the real `Data\` directory for `StringsFolderLookupOverlay.TypicalFactory`.

#### Caching **Masters** & Reusing `ImmutableLoadOrderLinkCache` Across Passes 1–3
- `ImmutableLoadOrderLinkCache.Dispose()` (`ImmutableLoadOrderLinkCache.cs:882-951`, `InternalImmutableLoadOrderLinkCache.cs:514-516`) only sets `_disposed = true` — it **never disposes underlying `IModGetter` overlays**.
- `BinaryReadParameters.LinkCache` is forwarded solely into `RecordTypeInfoCacheReader` (`SkyrimMod_Generated.cs:23618`, `Fallout4Mod_Generated.cs:25289`), which queries `_linkCache` **only when `formKey.ModKey != _modKey`** (`RecordTypeInfoCacheReader.cs:41-66`) — i.e., exclusively for **Master** FormKeys.
- Therefore, a **Masters-only `ImmutableLoadOrderLinkCache`** built once from cached disk-backed **Master** overlays can be:
  1. Reused **completely untouched** across Passes 1, 2, and 3 (and across **Plugins** in a **Cleaning Queue** sharing the same **Master** prefix), preserving warm `DepthCache` dictionaries.
  2. Passed directly into `BinaryReadParameters { LinkCache = mastersLinkCache, FileSystem = passVirtualFs }` for each pass's target **Plugin** overlay.
  3. Used directly as the **ITM** baseline resolver (since the target **Plugin** is excluded, `ResolveTarget.Winner` always resolves the winning **Master** record).

---

### 5.3 Additional Overlay & ITM Comparator Traps Verified in `Mutagen/`

1. **`TranslatedString` All-Language Comparison & Missing-`.STRINGS` Trap (`TranslatedString.cs:19, 71-78, 242-288, 328-383`, `StringBinaryTranslation.cs:164-198`):**
   - `TranslatedString.DefaultLanguageComparisonOnly` defaults to `true` (`:19`), silently ignoring non-English languages; set it to `false` (or use a custom comparer).
   - **Missing-`.STRINGS` false-ITM trap:** When `StringsLookup != null` (localized **Plugin**) but `.STRINGS` files or an entry are missing across all languages, `ResolveAllStringSources()` populates an empty dictionary (`NumLanguages == 0`, `String == null`). `AllLanguageComparer.Equals` (`:363-383`) then returns **`true`** for two records with **different raw `StringsKey` IDs**, and returns **`false`** when comparing `key == 0` (`NumLanguages == 1` at `:76` with empty enumerator!) against a missing non-zero key (`NumLanguages == 0`)!
   - **Mitigation:** Compare all resolved `(Language, string)` entries, and when a localized `ITranslatedStringGetter` has an empty resolved map (`!str.Any()`), fall back to comparing `((IOptionalStringsKeyGetter)str).StringsKey` (`IOptionalStringsKeyGetter.cs`, `TranslatedString.cs:47`).
2. **`CellBinaryOverlay.CustomEnd` Interleaved `NAVM` Bug (`Skyrim/Cell.cs:568-578`, `Fallout4/Cell.cs:612-622`):**
   - Inside `case GroupTypeEnum.CellTemporaryChildren:`, `case RecordTypeInts.NAVM:` overwrites `this.NavigationMeshes = BinaryOverlayList.FactoryByArray(...)` on every non-contiguous `NAVM` run (`NAVM -> REFR -> NAVM` silently drops all earlier `NAVM`s!).
   - **Mitigation:** Drive **Plugin** record iteration from `RecordLocator` (`interest: null`) — which records every `NAVM`'s exact `RangeInt64` regardless of interleaving — and materialize individual `NAVM` records directly from their byte slice (or `RecordLocator` offset) rather than iterating `cell.NavigationMeshes`.
3. **Fallout 4 `PartialForm` (`0x4000`) & Orphaned `QuestChildren` Synthetic `QUST` Trap:**
   - There is no `IsPartialForm` property on `IMajorRecordGetter`, but `MajorRecordBinaryOverlay.MajorRecordFlagsRaw` (`MajorRecord_Generated.cs:1804`) preserves bit `0x0000_4000` (`Constants.PartialFormFlag` at `Constants.cs:16`) on every record.
   - Only **`Location` (`LCTN`)** (`Fallout4/Location.xml:3`, `Location.cs:9`) and **`Quest` (`QUST`)** (`Fallout4/Quest.xml:3`, `Quest.cs:22`) declare `partialForm="true"` (`IsPartialFormable => true`).
   - **Orphaned `QuestChildren` trap (`AGroup.cs:304-325`, `SubgroupsBinaryTranslation.cs:79-99`):** When a Fallout 4 **Plugin** contains a `GroupType 10` (`QuestChildren`) `GRUP` without a preceding `QUST` major record, `mod.Quests` still yields a synthetic `IQuestGetter` fabricated from a zeroed 24-byte `MajorRecordHeaderWritable` with **`MajorRecordFlagsRaw == 0` (NOT `0x4000`!) and `RecordType == 0`**. Driving record discovery from `RecordLocator` distinguishes genuine on-disk `QUST` records (`ListedRecords`) from orphaned `QuestChildren` `GRUP`s (`GrupLocations` only).

---

## 6. Downstream Design Inputs

These verified facts directly frame the decisions in [Design surgical binary-patch writer and hybrid semantic ITM comparator](https://github.com/evildarkarchon/AutoQACNative/issues/13):

1. **ADR-0001 refinement (Surgical Patcher Implementation):** Replace `BinaryFileProcessor` with a dedicated ~50-line sorted non-overlapping range-patcher (still preserving the hybrid surgical binary-patch writer architecture of ADR-0001, eliminating all 6 `BinaryFileProcessor` bugs and O(deleted bytes) RAM overhead).
2. **Single-Record UDR Writer:** Use `[UnsafeAccessor]` (with automated test verification) to bind `WritingBundle.SeparatedMasterPackage` from public `SeparatedMasterPackage.Factory(...)`; always clear `IsCompressed = false` before `WriteToBinary`; check `PlacedObject.MapMarker` (`Name != null` in SSE, `MapMarker != null` in FO4) for the localized-plugin `FULL` guard; and decide policy for **UDR** winning-**Master** records referencing an undeclared transitive **Master** `FormKey` (`UnmappableFormIDException`).
3. **Zero-Loss `TES4` & `WRLD\OFST` Patching:** Patch `TES4` via raw `ModHeaderFrame.EnumerateSubrecords()` (never round-trip through `SkyrimModHeader`/`Fallout4ModHeader` to avoid dropping unknown subrecords), compute `HEDR.NumRecords` directly from surviving `RecordLocator` counts, compute `INCC` directly from surviving interior `CELL`s, emit `XXXX` overflow on `ONAM` when `>= 16,384` FormIDs, and strip `WRLD\OFST` using `EnumerateSubrecords()` / single-type `TryFindSubrecord` with explicit `IsCompressed = false` (or `ZLibStream(..., leaveOpen: true)` recompression).
4. **Hybrid Unknown-Subrecord Detection:** Reject `RecordTriggerSpecs.AllRecordTypes`; validate candidate ITMs (and/or all overrides) via isolated single-record `T.CreateFromBinary(MutagenFrame)` with `ParsingMeta { ThrowOnUnknown = true }` (passing raw un-decompressed bytes) or carefully guarded per-record overlay validation (never placing a `ThrowOnUnknownSubrecord = true` overlay in `ILinkCache`).
5. **In-Memory Multi-Pass Execution:** Use `CreateFromBinaryOverlay(ModPath, ..., BinaryReadParameters { FileSystem = virtualFs, LinkCache = mastersLinkCache })` intercepting both `IFile.OpenRead` and `IFileStreamFactory.New` with fresh `FileSystemStream(MemoryStream)` instances, reusing disk-backed **Master** overlays and their `ImmutableLoadOrderLinkCache` across Passes 1–3, and driving record iteration from `RecordLocator` (`interest: null`) to avoid both `CellBinaryOverlay.CustomEnd`'s interleaved `NAVM` bug and FO4 orphaned `QuestChildren` synthetic `QUST`s.
