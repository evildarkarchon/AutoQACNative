# Mutagen Capabilities & Serialization Fidelity for Quick Auto Clean (QAC) Operations

> **Research Ticket**: Wayfinder #3 — *Investigate Mutagen capabilities and serialization fidelity for QAC operations*  
> **Primary Source**: `Mutagen/` submodule (read-only upstream C# source at `h:\AutoQACNative\Mutagen\`)  
> **Scope**: Skyrim (LE / SE / AE / GOG / VR / Enderal) and Fallout 4 (Pre-Next-Gen 0.95 / Next-Gen 1.00 / VR)

---

## Executive Summary

Mutagen (`net9.0;net10.0`, licensed **`GPL-3.0-only`**) provides a comprehensive typed object model, lazy read-only binary overlays, `LinkCache` override resolution, and low-level raw binary framing APIs (`ModHeaderFrame`, `RecordLocator`, `MajorRecordFrame`, `SubrecordFrame`, `BinaryFileProcessor`) for both Skyrim and Fallout 4. However, using Mutagen naively as a full load-mutate-save engine for **Quick Auto Clean (QAC)** introduces **material serialization fidelity hazards and several upstream bugs** that AutoQACNative's architecture must explicitly address:

1. **No byte-level passthrough on `WriteToBinary`**: Both mutable (`CreateFromBinary`) and read-only overlay (`CreateFromBinaryOverlay`) saves re-serialize every record from its parsed Loqui schema. Untouched records undergo subrecord reordering, `-0.0f` normalization, lossy 8-bit float-color quantization, and silent stripping of unknown subrecords (when `ThrowOnUnknownSubrecord == false`).
2. **Localized `.STRINGS` reindexing & loose-file emission**: Saving a localized **Plugin** unconditionally allocates brand-new sequential string IDs starting from `1` and writes loose `<OutputDir>\Strings\*.{STRINGS,DLSTRINGS,ILSTRINGS}` files, breaking original string-table indices for BSA/BA2-packed ESMs and translation patches.
3. **Fallout 4 orphaned `QuestChildren` corruption hazard**: Mutagen synthesizes an empty `QUST` major record (without `PartialForm = 0x4000`) when reading an orphaned `QuestChildren` GRUP, and emits that synthetic `QUST` on save—potentially overwriting the master quest in-game.
4. **Empty block/sub-block pruning & `Worldspace.Remove` bugs**: Neither sequential nor parallel writers prune empty `CellBlock`/`CellSubBlock`/`WorldspaceBlock`/`WorldspaceSubBlock` containers (emitting empty 24-byte `GRUP`s), and typed `Worldspace.Remove(keys, typeof(ICell))` fails to remove matching `TopCell` records or prune empty blocks in both Skyrim and Fallout 4.
5. **Upstream utility bugs affecting QAC loading & comparison**:
   - `TransitiveMasterLocator.cs:88` has an inverted `!masters.Add(parent)` check, halting traversal at 1 hop.
   - `TranslatedString.DefaultLanguageComparisonOnly` defaults to `true`, ignoring non-English translations during typed `Equals`.
   - `Implicits.Get(GameRelease.Fallout4VR)` returns `Fallout4` implicits instead of `Fallout4VR`, omitting `Fallout4_VR.esm`.
   - `Stream`-based `CreateFromBinary` overloads hardcode `GameRelease.Oblivion`; `Stream`-based `WriteToBinary` drops `StringsWriter`/`CleanNulls`/`Encodings`.
   - `SkyrimMod._allowedLowerRangeReleases` omits `EnderalSEGog` (and intentionally excludes `SkyrimVR`).
   - `Fallout4.IPlaced` is an empty marker interface with no `IPlacedExt.Disable` helper (unlike Skyrim's rich `IPlaced`).
6. **High-leverage alternative already inside Mutagen**: Mutagen exposes public `RecordLocator`, `MajorRecordFrame`, `SubrecordFrame`, and `BinaryFileProcessor` APIs that allow **hybrid or raw-frame comparison and surgical binary patching** (preserving untouched records and `.STRINGS` tables verbatim for pure ITM removal, or selectively re-serializing only UDR-modified records).

---

## 1. Target Frameworks, NuGet Packages, Licensing, and Game Releases

### 1.1 TFMs, Packaging, Versioning, and Licensing

| Attribute | Value | Primary Source |
|---|---|---|
| **Target Frameworks** | `net9.0;net10.0` across `Kernel`, `Core`, `Skyrim`, `Fallout4`, and metapackage | `Mutagen.Bethesda.Kernel/Mutagen.Bethesda.Kernel.csproj:4`, `Mutagen.Bethesda.Core/Mutagen.Bethesda.Core.csproj:4`, `Mutagen.Bethesda.Skyrim/Mutagen.Bethesda.Skyrim.csproj:4`, `Mutagen.Bethesda.Fallout4/Mutagen.Bethesda.Fallout4.csproj:4`, `Mutagen.Bethesda/Mutagen.Bethesda.csproj:4` |
| **License** | **`GPL-3.0-only`** (`PackageLicenseExpression`) | `Directory.Build.props:8,11` |
| **Versioning** | Dynamic via `GitVersion.MsBuild` `6.7.0`; CI release workflow publishes versions such as `0.54.0` and nightly feeds | `Directory.Build.props:24-27`, `Directory.Packages.props:18-21`, `.github/workflows/ci-publish.yml:9,109-126` |
| **Key Dependencies** | `Loqui` `3.7.0`, `Noggog.CSharpExt` `4.3.0`, `SharpZipLib` `1.4.2`, `K4os.Compression.LZ4.Streams` `1.3.8`, `StrongInject` `1.4.4`, `GameFinder.StoreHandlers.{GOG,Steam,Xbox}` `4.9.0`, `System.IO.Abstractions` | `Directory.Packages.props` |

**NuGet Dependency Graph**:
- `Mutagen.Bethesda.Kernel` — minimal value types (`GameRelease`, `GameCategory`, `ModKey`, `ModPath`, `ModType`, `MasterStyle`).
- `Mutagen.Bethesda.Core` → references `Mutagen.Bethesda.Kernel` (binary streams/headers, load orders, environments, `LinkCache`, strings, archives, `MajorRecord`, `IMod`).
- `Mutagen.Bethesda.Skyrim` → references `Mutagen.Bethesda.Core`.
- `Mutagen.Bethesda.Fallout4` → references `Mutagen.Bethesda.Core`.
- `Mutagen.Bethesda` → metapackage pulling `Core`, `Skyrim`, `Fallout4`, `Oblivion`, `Starfield`, and `Fallout3` (`Mutagen.Bethesda/Mutagen.Bethesda.csproj:22-27`). **Recommendation**: Reference `Mutagen.Bethesda.Skyrim` and `Mutagen.Bethesda.Fallout4` directly to avoid bundling Oblivion/Fallout 3/Starfield assemblies.

### 1.2 Supported `SkyrimRelease` and `Fallout4Release` Enums

Defined in `Mutagen.Bethesda.Kernel/GameRelease.cs:8-38`, `Mutagen.Bethesda.Skyrim/Records/SkyrimMod_Generated.cs:19874-19883`, and `Mutagen.Bethesda.Fallout4/Records/Fallout4Mod_Generated.cs:21200-21204`:

- **`SkyrimRelease`**: `SkyrimLE = 1`, `SkyrimSE = 2`, `SkyrimVR = 3`, `EnderalLE = 5`, `EnderalSE = 6`, `SkyrimSEGog = 7`, `EnderalSEGog = 11`.
- **`Fallout4Release`**: `Fallout4 = 4`, `Fallout4VR = 9`.

> [!NOTE]
> There are **no separate enum values** for Skyrim Anniversary Edition (AE) or Fallout 4 Next-Gen. Both reuse `SkyrimSE`/`SkyrimSEGog` and `Fallout4`, with binary format differences controlled by the plugin header version (`TES4.HEDR.Version` / `ModHeader.Stats.Version`).

### 1.3 Header Versions, Form Versions, and Master / ESL Ranges

From `Mutagen.Bethesda.Core/Plugins/Meta/GameConstants.cs:263-469,546-547`, `Mutagen.Bethesda.Core/Plugins/FormID.cs:28-30`, `Mutagen.Bethesda.Core/Plugins/Utility/HeaderVersionHelper.cs:7-36`, `Mutagen.Bethesda.Skyrim/Records/SkyrimMod.cs:43-73`, and `Mutagen.Bethesda.Fallout4/Records/Fallout4Mod.cs:31-60`:

| Release Group | `DefaultFormVersion` | `DefaultModHeaderVersion` | `UseLowerRangeFormIDVersion` | `DefaultHighRangeFormID` | Small Master Flag (`ESL`) | Medium Master Flag | Separate Master Load Orders | Lower Range (`0x000–0xFFF`) Gating |
|---|---:|---:|---:|---:|---|---|---|---|
| **SkyrimLE / EnderalLE** | `43` | `1.70f` | `1.71f` | `0x800` | `0x200` (`CanBeSmallMaster = false` on LE; `true` on SE/VR) | `null` (`false`) | `false` | Excluded (`_allowedLowerRangeReleases`) |
| **SkyrimSE / SkyrimSEGog / EnderalSE** | `44` | `1.71f` | `1.71f` | `0x800` | `0x200` (`0x000–0xFFF` for `>= 1.71f`, `0x800–0xFFF` for `1.70f`) | `null` (`false`) | `false` | Allowed when `HEDR.Version >= 1.71f` and plugin has masters |
| **SkyrimVR / EnderalSEGog** | `44` | `1.71f` | `1.71f` | `0x800` | `0x200` | `null` (`false`) | `false` | Excluded in `SkyrimMod._allowedLowerRangeReleases` (`SkyrimMod.cs:55-60`) — intentional for VR without ESL backport, **likely upstream bug for `EnderalSEGog`** |
| **Fallout4 / Fallout4VR** | `131` | `1.00f` (Next-Gen; pre-NG was `0.95f`) | `1.00f` | `0x800` | `0x200` (`0x000–0xFFF` for `>= 1.00f`, `0x800–0xFFF` for `0.95f`) | `null` (`false`) | `false` | `allowedReleases: null` (`Fallout4Mod.cs:56`) → allowed for **both** `Fallout4` and `Fallout4VR` when `HEDR.Version >= 1.00f` |

Key details:
- **FormID bitmasks** (`Core/Plugins/FormID.cs:28-30`): `SmallIdMask = 0xFFF` (4,096 IDs in `0x000–0xFFF` vs 2,048 in `0x800–0xFFF`), `MediumIdMask = 0xFFFF`, `FullIdMask = 0xFFFFFF`.
- **Medium Masters (`0xFD` / flag `0x400`)**: Starfield-only (`GameConstants.cs:546-547`). Both `SkyrimMod.CanBeMediumMaster` (`SkyrimMod.cs:43-48`) and `Fallout4Mod.CanBeMediumMaster` (`Fallout4Mod.cs:38-43`) return `false`.
- **Upstream `Implicits` bug for `Fallout4VR`**: `Mutagen.Bethesda.Core/Plugins/Implicit/Implicits.cs:187-192,240` maps `GameRelease.Fallout4VR => Fallout4` instead of `Fallout4VR`, silently dropping `Fallout4_VR.esm` from implicit base masters.

---

## 2. Environment & Load Order Loading

### 2.1 Full Load Order vs. Minimal QAC Loading (Target Plugin + Declared Masters)

xEdit's **Quick Auto Clean (QAC)** loads **only** the target **Plugin** and its transitive **Masters** (plus implicit masters when referenced), avoiding the memory and parse cost of an entire 2,000-plugin **Load Order**.

#### How `GameEnvironment` / `GameEnvironmentBuilder` Works (and Why Not to Use It Blindly for QAC)
- `GameEnvironment.Typical.Construct(...)` / `GameEnvironmentBuilder.Build()` (`Core/Environments/GameEnvironmentBuilder.cs:348-386,741-779`) imports every enabled listing in `Plugins.txt` + Creation Club + implicit masters.
- **Double-import penalty**: `GameEnvironmentBuilder.Build()` imports every mod in `listingsToUse` **twice** (`GameEnvironmentBuilder.cs:745-775`):
  1. First without a `LinkCache` into `lightweightMods` solely to construct `lightweightLinkCache`.
  2. Second via `LoadOrderImporter.Import` with `BinaryReadParameters { LinkCache = lightweightLinkCache }`.

#### Why `BinaryReadParameters.LinkCache` Is Still Required During Parsing
Skipping `LinkCache` during binary import causes **silent semantic corruption** on specific subrecords:
1. **`COED` (`ExtraData.Owner`)** in both Skyrim (`Skyrim/Records/Common Subrecords/ExtraData.cs:20-58`) and Fallout 4 (`Fallout4/Records/Common Subrecords/ExtraData.cs:20-58`): The 8-byte `COED` owner field is polymorphic (`NpcOwner` + `FormLink<Global>` vs `FactionOwner` + `int RequiredRank`). Without `LinkCache`, Mutagen catches `LinkCacheMissingException` and falls back to `UntypedOwner`, parsing the second 4 bytes (`RequiredRank` integer) as a `FormLink` via the plugin's master table—breaking ITM comparison and corrupting data on save!
2. **Fallout 4 `RACE` (`RBPC`) for `FormVersion < 78`** (`Fallout4/Records/Major Records/Race.cs:133-140,315-328`): Parses (and writes!) `ActorValueInformation` indices via `RecordInfoCache.GetNthFormKey<IActorValueInformationGetter>(i)`, backed by `meta.LinkCache`.

#### Cheap Master Discovery & Upstream `TransitiveMasterLocator` Bug
- **Fast header-only master listing**: `ModHeaderFrame.FromPath(modPath, release, fileSystem)` combined with `MasterReferenceCollection.FromModHeader(modKey, header)` (`Core/Plugins/Masters/MasterReferenceCollection.cs:149-154,174-181`) reads only the `TES4` header without parsing the plugin body.
- **CRITICAL BUG in `TransitiveMasterLocator`** (`Core/Plugins/Masters/DI/TransitiveMasterLocator.cs:88`):
  ```csharp
  if (masterKey != self && !masters.Add(parent))
  {
      remainingMasters.Enqueue(parent);
  }
  ```
  The boolean condition is **inverted**: newly discovered transitive masters return `masters.Add(parent) == true`, so `!true == false` and they are **never enqueued**. Discovery stops at depth 1 (direct masters only) and re-enqueues already-seen masters on diamond graphs. **AutoQACNative must implement its own transitive master BFS/DFS** using `MasterReferenceCollection.FromModHeader` and preserve Load Order (or topological master order).

#### Recommended Minimal QAC Loading Pattern
1. Compute the transitive master closure of the target **Plugin** via `MasterReferenceCollection.FromModHeader`, ordered according to the user's **Load Order** (or topological master dependency order when no `Plugins.txt` is supplied).
2. Load each **Master** **once** in order as a read-only overlay (`CreateFromBinaryOverlay(ModPath, release, new BinaryReadParameters { LinkCache = priorMastersCache })`), rebuilding an `ImmutableLoadOrderLinkCache` incrementally as masters load (so downstream masters like `Dawnguard.esm` can resolve `Skyrim.esm` `COED` owners).
3. Load the target **Plugin** with that `mastersLinkCache`:
   - As `CreateFromBinaryOverlay` for **Dry Run** / raw inspection, or
   - As mutable `CreateFromBinary` (or overlay + surgical `BinaryFileProcessor`) for cleaning.

#### Critical Bugs in `CreateFromBinary` / `CreateFromBinaryOverlay` Overloads
- **`Stream` overloads of `CreateFromBinary` hardcode `GameRelease.Oblivion`**: `SkyrimMod_Generated.cs:6062,6092` and `Fallout4Mod_Generated.cs:6638,6668` pass `GameRelease.Oblivion` into `ParsingMeta.Factory(...)` instead of `release.ToGameRelease()`. **Never use the `Stream` overloads of `CreateFromBinary`.**
- **`CreateFromBinary(ModPath)` omits `fileSystem` for strings**: `SkyrimMod_Generated.cs:5997` and `Fallout4Mod_Generated.cs:6573` omit `fileSystem: param.FileSystem` when calling `StringsFolderLookupOverlay.TypicalFactory(...)` (whereas `CreateFromBinaryOverlay(ModPath)` at `SkyrimMod_Generated.cs:23631` and `Fallout4Mod_Generated.cs:25302` forwards it).
- **`CreateFromBinaryOverlay(Stream)` skips `RecordInfoCache` and `StringsLookup`**: `SkyrimMod_Generated.cs:6123-6136` and `Fallout4Mod_Generated.cs:6699-6712`. **Always use `ModPath`-based overloads.**

### 2.2 Explicit Data Directory Overrides, MO2 USVFS, and Vortex `Data/`

- `GameEnvironmentBuilder.WithTargetDataFolder(path)` injects `DataDirectoryInjection(path)` (`Core/Environments/GameEnvironmentBuilder.cs:174-177`).
- **Leaking registry/store lookups**: Even with `WithTargetDataFolder(path)`, `GameEnvironmentBuilder.cs:262-273` still locates the Creation Club `.ccc` file via `GameDirectoryProvider(Release, GameLocatorLookupCache.Instance)` (Steam/GOG/Xbox/Registry in `Core/Installs/GameLocator.cs`) instead of `dataDirectory.Path.Directory`, and `PluginListingsPathProvider.cs:56-79` still reads `%LocalAppData%\<Game>\Plugins.txt` unless explicitly overridden via `WithLoadOrder(...)` or custom DI providers.
- **Strings & BSA/BA2 discovery**: `StringsFolderLookupFactory` (`Core/Strings/DI/StringsFolderLookupFactory.cs:45-143`, `Core/Strings/StringsFolderLookupOverlay.cs:20-34`) resolves both loose `<dataDir>\Strings\<ModName>_<Lang>.{STRINGS,DLSTRINGS,ILSTRINGS}` and BSA/BA2 archives inside `Path.GetDirectoryName(modPath.Path)` (overridable via `StringsReadParameters.StringsFolderOverride` and `BsaFolderOverride`).
- **Mod Organizer 2 (MO2) USVFS**: Because Mutagen uses `System.IO.Abstractions.FileSystem` backed by standard Win32 file APIs, USVFS is **transparent when AutoQACNative is launched as an executable through MO2**. If launched *outside* MO2, `WithTargetDataFolder` sees only physical files in that directory and will not see MO2's virtualized `mods/*` folders.
- **Vortex**: Vortex deploys hardlinks/symlinks physically into the game's `Data/` folder, so explicit `ModPath` / `WithTargetDataFolder(dataDir)` works seamlessly with the default `IFileSystem`.

---

## 3. ITM Comparison Primitives & Raw Overlay APIs

### 3.1 What Typed `Equals` / `GetEqualsMask` Compares vs. Ignores

Inspected in `Core/Plugins/Records/MajorRecord_Generated.cs:1258-1268,1332-1355`, `Skyrim/Records/SkyrimMajorRecord_Generated.cs:1232-1242,1322-1342`, and `Fallout4/Records/Fallout4MajorRecord_Generated.cs:1232-1242,1322-1342`:

| Aspect | Behavior in Typed `Equals` / `GetEqualsMask` | QAC / xEdit Parity Impact | Source Citation |
|---|---|---|---|
| **`FormKey`** | Compares normalized `(ModKey, uint ID)` | **Good**: Cross-master FormID index remapping is handled automatically for record FormKeys and all `IFormLinkGetter` properties. | `MajorRecord_Generated.cs:1261` |
| **`MajorRecordFlagsRaw`** | Compared verbatim **including `CompressedFlag = 0x40000`** | **Diverges from xEdit**: A record differing only by compression flag evaluates `false` unless masked out. | `MajorRecord_Generated.cs:1260` |
| **`SkyrimMajorRecordFlags` / `Fallout4MajorRecordFlags`** | Compared redundantly as a separate field (index 6) casting `MajorRecordFlagsRaw` | **Trap**: Masking only `MajorRecordFlagsRaw = false` still compares flags via `SkyrimMajorRecordFlags` / `Fallout4MajorRecordFlags`! Both must be masked out and flags compared manually as `(a.MajorRecordFlagsRaw & ~0x40000) == (b.MajorRecordFlagsRaw & ~0x40000)`. | `SkyrimMajorRecord_Generated.cs:1236`, `Fallout4MajorRecord_Generated.cs:1236` |
| **`VersionControl`** (bytes 16–19) | **Compared by default** | **Diverges from xEdit**: Timestamps/VCS info always differ between master and override; **must be masked out** (`VersionControl = false`). | `MajorRecord_Generated.cs:1262` |
| **`FormVersion`** (bytes 20–21) | **Compared by default** | **Diverges from xEdit**: Form 43 vs Form 44 (or FO4 version bumps) fail equality unless masked out (`FormVersion = false`). | `SkyrimMajorRecord_Generated.cs:1234`, `Fallout4MajorRecord_Generated.cs:1234` |
| **`Version2`** (bytes 22–23) | **Compared by default** | **Must be masked out** (`Version2 = false`) to match xEdit ITM semantics. | `SkyrimMajorRecord_Generated.cs:1235`, `Fallout4MajorRecord_Generated.cs:1235` |
| **`EditorID`** | Case-sensitive ordinal `string.Equals` | Matches binary bytes; check whether xEdit treats case differences as non-ITM (it does). | `MajorRecord_Generated.cs:1263` |
| **Floating-point fields** | Uses `FloatExt.EqualsWithin` (epsilon tolerance) for scalar floats; `.Equals(...)` for `P3Float`/`P2Float` | Can treat tiny float deltas as equal while rejecting exact NaN/bit differences; verify against xEdit float comparison threshold. | `Skyrim/Records/Major Records/Cell_Generated.cs:3610`, `Worldspace_Generated.cs:3507,3539,3547`, `DialogTopic_Generated.cs:1959` |
| **`TranslatedString`** | `TranslatedString.DefaultLanguageComparisonOnly` defaults to **`true`**! | **CRITICAL TRAP**: Compares **only** `TargetLanguage` (`English`) string value (ignoring `StringsKey` IDs, which is desirable, **but ignoring all other languages** such as French/German/Russian in localized plugins!). AutoQACNative **must set `TranslatedString.DefaultLanguageComparisonOnly = false`** globally (or compare all languages explicitly) to avoid deleting localization-only overrides as ITMs. | `Core/Strings/TranslatedString.cs:19,339-372` |
| **Subrecord ordering** | **Ignored** (compares parsed Loqui properties) | Generally matches xEdit ITM semantics (same logical record regardless of subrecord order), except for position-sensitive schemas (e.g., FO4 dual `XLIB`). | Generated `*Common.Equals` |
| **Unknown subrecords** | **Silently dropped** when `ThrowOnUnknownSubrecord == false` (default) | **DATA-LOSS HAZARD**: Two records differing only by an unknown/unmodeled subrecord compare **equal** in typed `Equals` and would be falsely deleted as ITMs! | `MajorRecord_Generated.cs:1717-1729,1845-1856`, `BinaryReadParameters.cs:33` |
| **Container child groups (`CELL`, `WRLD`, `DIAL`, FO4 `QUST`)** | **Compared by default**, including child lists **and** all GRUP `Timestamp`/`UnknownGroupData` fields! | **CRITICAL**: `CellCommon.Equals` compares `Landscape`, `NavigationMeshes`, `Persistent`, `Temporary`, plus 6 GRUP timestamp/unknown fields; `WorldspaceCommon.Equals` compares `TopCell`, `SubCells`, `SubCellsTimestamp`, `SubCellsUnknown`; `DialogTopicCommon.Equals` compares `Responses`, `Timestamp`, `Unknown`; FO4 `QuestCommon.Equals` compares `Timestamp`, `Unknown`, `DialogBranches`, `DialogTopics`, `Scenes`. Container ITM checks **must mask child groups & GRUP timestamps** (note: `Fallout4/Extensions/ModContextExt.cs:33-40` `QuestCopyMask` has a bug omitting `DialogTopics = false`) and preserve non-empty containers bottom-up. | `Skyrim/Cell_Generated.cs:3680-3724`, `Skyrim/Worldspace_Generated.cs:3589-3608`, `Skyrim/DialogTopic_Generated.cs:1985-1996`, `Fallout4/Quest_Generated.cs:3356-3375` |
| **`NAVM` / `NAVI`** | `NavigationMeshCommon.Equals` compares `Data` (`CrcHash`, `Parent`, `Vertices`, `Triangles`, `EdgeLinks`, `DoorTriangles`, `IsCover`, grid) + `ONAM`/`PNAM`/`NNAM`; `NavigationMeshInfoMapCommon.Equals` compares `NavMeshVersion`, order-sensitive `MapInfos`, `PreferredPathing`, `NVSI`. | Adequate for logical comparison, subject to float tolerance and `CellBinaryOverlay` bug below. | `Skyrim/NavigationMesh_Generated.cs:1140-1168`, `Skyrim/NavigationMeshInfoMap_Generated.cs:1201-1229` |

**Overlay Bug Affecting `NAVM` ITM Checks**:
- In both `Skyrim/Records/Major Records/Cell.cs:568-578` and `Fallout4/Records/Major Records/Cell.cs:612-622`, `CellBinaryOverlay.CustomEnd` switches on `RecordTypeInts.NAVM` inside `CellTemporaryChildren` and **overwrites** `this.NavigationMeshes = BinaryOverlayList.FactoryByArray(...)` instead of appending. If a cell's temporary child group interleaves `NAVM → REFR → NAVM`, earlier `NAVM` records are **silently lost** in overlay mode!

### 3.2 Raw Byte & Subrecord Inspection APIs

- **Typed overlay internals are `internal`**: `PluginBinaryOverlay` (`Core/Plugins/Binary/Overlay/PluginBinaryOverlay.cs:13,55-56`) and `MajorRecordBinaryOverlay` (`Core/Plugins/Records/MajorRecord_Generated.cs:1759`) are `internal`, so callers **cannot** pull `_recordData` directly from a typed `IMajorRecordGetter`.
- **Public raw framing APIs exist in `Mutagen.Bethesda.Core`**:
  - `RecordLocator.GetLocations(ModPath, ...)` (`Core/Plugins/Analysis/RecordLocator.cs:61-110`) → `RecordLocatorResults` (`Core/Plugins/Analysis/RecordLocatorResults.cs:6-141`): Scans a plugin file and maps every `FormKey` to its exact file `RangeInt64`, `RecordType`, and ancestor `GroupLocationMarker` stack without full Loqui deserialization.
  - `MajorRecordFrame` (`Core/Plugins/Binary/Headers/MajorRecordHeader.cs:409-541`): Exposes `HeaderData`, `Content`, `HeaderAndContentData`, `MajorRecordFlags`, `FormID`, `VersionControl`, `FormVersion`, `VersionControl2`, `IsCompressed`, `IsDeleted`, and `Decompress(out byte[] result)`.
    - **Caveat in `MajorRecordFrame.Decompress`** (`MajorRecordHeader.cs:458-471`): Copies the original header bytes verbatim into the output buffer **without clearing `CompressedFlag` (`0x40000`)**.
  - `SubrecordFrame` / `SubrecordPinFrame` (`Core/Plugins/Binary/Headers/SubrecordHeader.cs:164-450`) and `HeaderExt.EnumerateSubrecords` (`Core/Plugins/Binary/Headers/HeaderExt.cs:594-597`) / `RecordSpanExtensions.EnumerateSubrecords` (`Core/Plugins/Binary/Translations/RecordSpanExtensions.cs:29-48`): Enumerate subrecords cleanly while handling `XXXX` overflow lengths automatically (`HandleOverflow`).

**Evaluation for ITM Detection**:
Because typed `Equals` silently drops unknown subrecords and uses float epsilons, the safest QAC ITM comparator is **hybrid**:
1. Use `RecordLocator` + `MajorRecordFrame` (decompressed) to inspect raw subrecords for **unknown/unrecognized subrecord types** (or fast-path exact byte equality after FormID normalization) — if a record contains unknown subrecords, either fall back to raw subrecord comparison or treat it as non-ITM rather than risking false deletion.
2. For known-schema records, use typed `Equals` with an explicit per-game `TranslationMask` (masking `VersionControl`, `Version2`, `FormVersion`, `MajorRecordFlagsRaw`, game-specific `MajorRecordFlags`, and container child groups/GRUP timestamps), paired with `TranslatedString.DefaultLanguageComparisonOnly = false` and an explicit masked flags check `(a.MajorRecordFlagsRaw & ~0x40000) == (b.MajorRecordFlagsRaw & ~0x40000)`.

---

## 4. UDR, Deleted Navmesh, and Record Removal APIs

### 4.1 Record Flags and Base `Disable()`

In `Core/Plugins/Records/MajorRecord.cs:77-98`:
- `IsCompressed` toggles `Constants.CompressedFlag` (`0x0004_0000`).
- `IsDeleted` toggles `Constants.DeletedFlag` (`0x0000_0020`).
- `MajorRecord.Disable()` returns `false` if `IsDeleted == true`; otherwise sets `Constants.InitiallyDisabled` (`0x0000_0800`) and returns `true`.

### 4.2 Placed References & Major Skyrim vs. Fallout 4 Asymmetry

Both Skyrim (`Skyrim/Records/Major Records/Cell.cs:157-189,362-373`) and Fallout 4 (`Fallout4/Records/Major Records/Cell.cs:153-187,375-386`) store the same **10 placed reference record types** in `Cell.Persistent` and `Cell.Temporary`:
- `PlacedObject` (`REFR`)
- `PlacedNpc` (`ACHR`)
- 8 subclasses of abstract `APlacedTrap`: `PlacedArrow` (`PARW`), `PlacedBarrier` (`PBAR`), `PlacedBeam` (`PBEA`), `PlacedCone` (`PCON`), `PlacedFlame` (`PFLA`), `PlacedHazard` (`PHZD`), `PlacedMissile` (`PMIS`), `PlacedTrap` (`PGRE`).

However, their C# interfaces differ sharply between games:

| Capability | `Mutagen.Bethesda.Skyrim` | `Mutagen.Bethesda.Fallout4` |
|---|---|---|
| **`IPlaced` interface** | Rich interface exposing `Placement?` (`DATA`), `EnableParent?` (`XESP`), `Scale?` (`XSCL`), `MajorRecordFlagsRaw`, etc. (`Skyrim/Interfaces/Link/IPlaced.cs:5-81`) | **Empty marker interface** with zero properties (`Fallout4/Interfaces/Link/IPlaced_Generated.cs:15-26`)! |
| **Position & Rotation (`DATA`)** | Nullable `Placement?` sub-object (`Position`, `Rotation`) on `IPlaced` (plus `Skyrim.IPositionRotation` on `Placement`) | Inline `<Data>` block directly on `PlacedObject`, `PlacedNpc`, and `APlacedTrap`, exposed via `Fallout4.IPositionRotation` (`PlacedObject.xml:94-99`, `PlacedObject_Generated.cs:4000,4102`, `PlacedNpc_Generated.cs:2043,2107`, `APlacedTrap_Generated.cs:1812,1871`) |
| **`EnableParent` (`XESP`)** | `EnableParent?` on `IPlaced` (`Reference`, `Flags`: `SetEnableStateToOppositeOfParent = 0x01`, `PopIn = 0x02`) (`Skyrim/Records/Common Subrecords/EnableParent.xml`, `EnableParent.cs`) | Separate `EnableParent?` property on `IPlacedObject`, `IPlacedNpc`, `IAPlacedTrap` (not on `IPlaced`) (`Fallout4/Records/Common Subrecords/EnableParent.xml`, `EnableParent.cs`) |
| **`Scale` (`XSCL`)** | `float? Scale` on `IPlaced` | Separate `float? Scale` on `IPlacedObject`, `IPlacedNpc`, `IAPlacedTrap` |
| **Built-in UDR helper** | `IPlacedExt.Disable(DisableType.SafeDisable)` (`Skyrim/Extensions/IPlacedExt.cs:7-45`) | **None** — must be written by AutoQACNative |

#### Limitations of Skyrim's `IPlacedExt.Disable(DisableType.SafeDisable)`
Inspecting `Skyrim/Extensions/IPlacedExt.cs:7-45` reveals why it **cannot** be called directly on a deleted record to perform xEdit-equivalent UDR cleaning:
1. It immediately returns `false` if `placed.IsDeleted == true` (`MajorRecord.cs:95`).
2. Deleted records on disk have **stripped subrecord bodies** (`PluginUtilityTranslation.cs:598`), so `Base` (`NAME`), `Placement` (`DATA`), `EnableParent` (`XESP`), etc. are all `null`/default until restored from the winning master record!
3. Even after restoring from the master and clearing `IsDeleted = false`, `SafeDisable` only sets `Placement.Position.Z = -30000`, `EnableParent.Flags = SetEnableStateToOppositeOfParent`, `EnableParent.Reference = Constants.Player` (`0x14`), and `InitiallyDisabled`—it does not mirror any additional xEdit UDR steps (such as setting `EnableParent` when originally `null` vs present, clearing/handling `XTEL` teleport doors or `Scale`, or handling deleted `PlacedObject` records with no `Placement` in master).
4. Note also `APlacedTrapBinaryWriteTranslation.WriteBinaryTrapFormCustom` (`Skyrim/Records/Major Records/APlacedTrap.cs:100-133`, `Fallout4/Records/Major Records/APlacedTrap.cs:69-102`) unconditionally emits a `NAME` subrecord when non-deleted.

**Correct UDR Workflow in Mutagen**:
1. Identify `IsDeleted == true` on placed references (`IPlaced` in Skyrim; `IPlacedObject` / `IPlacedNpc` / `IAPlacedTrap` in Fallout 4).
2. Resolve the winning master version of that `FormKey` from `mastersLinkCache`.
3. `DeepCopyIn` the master record into the override (restoring `Base`, `Placement`/`Position`/`Rotation`, `EnableParent`, `Scale`, etc.), preserving/resetting header flags appropriately (`IsDeleted = false`).
4. Apply xEdit's UDR transformation: set `InitiallyDisabled`, set `Position.Z = -30000f`, set `EnableParent` flags (if `EnableParent` exists, set `SetEnableStateToOppositeOfParent` and `Reference = PlayerRef [0x14]`, matching xEdit UDR rules).

### 4.3 Deleted `NavigationMesh` (`NAVM`)

- Stored in `Cell.NavigationMeshes` across both interior cells (`mod.Cells[*].SubBlocks[*].Cells[*]`) and exterior cells (`mod.Worldspaces[*].TopCell` and `mod.Worldspaces[*].SubCells[*].Items[*].Items[*]`).
- Detected via `navMesh.IsDeleted == true` (inherited from `MajorRecord`).
- Skyrim `NavigationMesh.Data` (`NavigationMeshData`, `Skyrim/Records/Major Records/NavigationMesh.xml`, `NavigationMeshData.cs`) and Fallout 4 `NavigationMesh.Data` (`NavmeshGeometry` + `PreCutMapEntries` `MNAM`, `Fallout4/Records/Major Records/NavigationMesh.xml`, `NavmeshGeometry.xml`) have distinct schemas, but detection and warning/reporting in QAC (matching xEdit's "deleted navmeshes cannot be safely auto-cleaned; report them for manual repair") requires only `IMajorRecordGetter.IsDeleted` + parent `Cell`/`Worldspace` context.

### 4.4 Removing Override Records & Empty Group/Block/Sub-Block Pruning

- **Top-level groups** (`SkyrimGroup`, `Fallout4Group`): `Remove(FormKey)` / `Remove(HashSet<FormKey>)` remove directly from the underlying `Cache<TRecord, FormKey>`. Top-level groups skip writing when empty (`Skyrim/Records/SkyrimMod.cs:306,409`).
- **Child groups skipped automatically on write when empty**:
  - `CellChildren` / `Persistent` / `Temporary` (`Skyrim/Records/Major Records/Cell.cs:291-294`, `Fallout4/Records/Major Records/Cell.cs:307-310`).
  - `WorldChildren` (`Skyrim/Records/Major Records/Worldspace.cs:138-139` — skipped when `subCells?.Count == 0 && topCell == null`).
  - `TopicChildren` (`Skyrim/Records/Major Records/DialogTopic.cs:223-227` — skipped when `Responses.Count == 0`).
  - Fallout 4 `QuestChildren` (`Fallout4/Records/Major Records/Quest.cs:282-287` — skipped when `Scenes`, `DialogTopics`, and `DialogBranches` are all empty).
- **CRITICAL WRITE GAP — Empty `CellBlock` / `CellSubBlock` / `WorldspaceBlock` / `WorldspaceSubBlock` Are NOT Pruned**:
  Neither the sequential writers (`Skyrim/Records/Major Records/CellBlock_Generated.cs:1981-1998`, `CellSubBlock_Generated.cs:1991-2008`, `WorldspaceBlock_Generated.cs:2033-2050`) nor the parallel writers (`Skyrim/Records/SkyrimMod.cs:330-399,484-553`, `Fallout4/Records/Fallout4Mod.cs:296-365,450-519`) skip empty block/sub-block objects. Leaving an empty `CellBlock`/`CellSubBlock`/`WorldspaceBlock`/`WorldspaceSubBlock` in memory writes **empty 24-byte `GRUP` headers** to disk!
- **CRITICAL BUG in Typed `Worldspace.Remove(keys, typeof(ICell))`** (`Skyrim/Records/Major Records/Worldspace_Generated.cs:2823-2837`, `Fallout4/Records/Major Records/Worldspace_Generated.cs:2892-2906`):
  - Untyped `Worldspace.Remove(HashSet<FormKey>)` (`Skyrim:2746-2757`, `Fallout4:2815-2826`) properly checks `if (obj.TopCell != null && keys.Contains(obj.TopCell.FormKey)) obj.TopCell = null;` and calls `obj.SubCells.RemoveWhere(i => i.Items.Count == 0)`.
  - **Typed** `Worldspace.Remove(HashSet<FormKey>, typeof(ICell), ...)` delegates into `TopCell.Remove(...)` and `SubCells[*].Remove(...)` **without removing `TopCell` itself when its `FormKey` matches and without pruning empty `WorldspaceBlock`s**.
- **Required QAC Pruning Pass**: After bottom-up ITM removal (placed refs/navmeshes/landscape → cells → worldspaces; responses → dialog topics → FO4 quests), explicitly prune:
  1. Empty `CellSubBlock`s (`subBlock.Cells.Count == 0`), then empty `CellBlock`s (`block.SubBlocks.Count == 0`) from `mod.Cells`.
  2. Empty `WorldspaceSubBlock`s (`subBlock.Items.Count == 0`), then empty `WorldspaceBlock`s (`block.Items.Count == 0`) from each `worldspace.SubCells`.

---

## 5. Round-Trip Serialization Fidelity & Known Gaps

### 5.1 `BinaryWriteParameters` and `ModHeaderWriteLogic` Audit

Inspected in `Core/Plugins/Binary/Parameters/BinaryWriteParameters.cs:18-155` and `Core/Plugins/Binary/Translations/ModHeaderWriteLogic.cs:14-473`:

| Parameter | Default | Actual Behavior on Write | QAC Recommendation / Caveat |
|---|---|---|---|
| **`ModKey`** | `ThrowIfMisaligned` | Validates output filename matches `mod.ModKey` (`BinaryWriteParameters.cs:25,131-154`) | Use `NoCheck` when writing to a temporary/backup path before atomic swap. |
| **`MastersListContent`** | `Iterate` | Rebuilds `TES4.MAST` from remaining records/FormLinks only—**drops unused masters** (`ModHeaderWriteLogic.cs:205-227`) | Use **`NoCheck`** for standard QAC (preserves declared masters, e.g. masters referenced only by Papyrus `.pex` or needed for ESL lower-range FormIDs). |
| **`MastersListOrdering`** | `null` | **TRAP**: `null` sorts masters via `ModKey.AlphabeticalAndMastersFirst` (`ModHeaderWriteLogic.cs:324-326`), **reordering the plugin's master list!** | Must explicitly set **`MastersListOrderingOption.NoCheck`** (preserves `mod.MasterReferences` order with `MastersListContent.NoCheck`) or `MastersListOrderingByLoadOrder`. |
| **`MasterReference.FileSize`** (`DATA`) | Always `0` | Hardcoded to `0` (`ModHeaderWriteLogic.cs:145-149`); non-zero master `DATA` sizes are not preserved. | Minor diff vs original CK plugins (xEdit also zeroes `DATA`). |
| **`RecordCount`** | `Iterate` | Calls `mod.GetRecordCount()` (`ModHeaderWriteLogic.cs:193-200`) | Keep **`Iterate`** so `HEDR.NumRecords` reflects removed ITMs. |
| **`NextFormID`** | `Iterate` | Recomputes `max(local FormID) + 1` or `GetDefaultInitialNextFormID(...)` (`ModHeaderWriteLogic.cs:180-191,296-316`) | Use **`NoCheck`** to avoid shrinking `HEDR.NextFormID` on plugins whose highest FormID was previously deleted. |
| **`FormIDUniqueness`** | `Iterate` | Throws `ArgumentException` on duplicate `FormKey` (`ModHeaderWriteLogic.cs:249-267`) | Consider `NoCheck` (or pre-validation) so plugins with pre-existing duplicate FormIDs fail gracefully/reportably instead of crashing mid-save. |
| **`FormIDCompaction`** | `Iterate` | Throws if any local record violates ESL `0x000–0xFFF` / `0x800–0xFFF` bounds (`ModHeaderWriteLogic.cs:271-292`) | Useful safety check, or `NoCheck` for pass-through of legacy non-compliant plugins. |
| **`CleanNulls`** | `true` | Zeroes mod index on FormIDs with `ID == 0` (`BinaryWriteParameters.cs:87`) | Keep `true` (or `false` for maximum byte preservation). |
| **`LowerRangeDisallowedHandler`** | `AddPlaceholderMasterIfLowerRangeDisallowed` (`ModKey = null`) | Throws `LowerFormKeyRangeDisallowedException` if local records `< 0x800` exist with 0 masters (`ModHeaderWriteLogic.cs:403-423`). **Bug**: checks `if (_numRecords == 0) return;` (`L405`), which silently skips validation whenever `RecordCount == NoCheck` (`L237-240`). | Set explicitly (`NoCheck` or `Throw` with `RecordCount.Iterate`). |
| **`OverriddenFormsOption`** (`ONAM`) | `NoCheck` | Leaves `TES4.ONAM` untouched by default (`BinaryWriteParameters.cs:119`). With `Iterate`, rebuilds `ONAM` for `ListsOverriddenForms` (`.esm`/master-flagged) plugins (`ModHeaderWriteLogic.cs:429-470`), collecting all non-persistent overridden child records whose parent is not `Worldspace`. | **Important for ESM cleaning**: Leaving `NoCheck` retains stale `ONAM` entries for removed ITMs; verify `Iterate`'s child-record predicate against xEdit's `ONAM` rules (exterior `REFR`/`ACHR`/traps/`LAND`/`NAVM`). |
| **`StringsWriter`** | `null` | Auto-instantiated when `mod.UsingLocalization == true` (`PluginUtilityTranslation.cs:561-579`) | **Major hazard** — see §5.3 below. |
| **`Parallel`** | `MaxDegreeOfParallelism = -1`, `CutCount = 100` | Parallel chunk export via `ParallelWriteParameters` (`ParallelWriteParameters.cs:28-33`). | Note `WriteToBinary(FilePath)` buffers the entire file in `MemoryTributary` before copying to disk (`SkyrimMod_Generated.cs:22913-22930`, `Fallout4Mod_Generated.cs:24524-24541`). |

**`WriteToBinary(Stream)` Bug**: Unlike `WriteToBinary(FilePath)`, the `Stream` overloads (`SkyrimMod_Generated.cs:22934-22950`, `Fallout4Mod_Generated.cs:24545-24564`) construct a bare `new WritingBundle(...)` and **ignore** `param.StringsWriter`, `param.CleanNulls`, `param.TargetLanguageOverride`, `param.Encodings`, and `bundle.Header`.

### 5.2 Untouched Records, Compression, and Header Metadata Preservation

- **NO raw byte passthrough of untouched records**: Both mutable `SkyrimMod`/`Fallout4Mod` and read-only `BinaryOverlay` mods serialize every record through Loqui's `BinaryWriteTranslation` (`Skyrim/Records/Major Records/Weapon_Generated.cs:4464-4473`). Untouched records are fully deserialized and re-encoded from scratch.
- **Preserved metadata**: `ModHeader.Stats.Version` (`HEDR.Version`), `Author`, `Description`, `ModHeader.Flags`, and per-record `FormVersion`, `VersionControl`, `Version2`, and `MajorRecordFlagsRaw` are preserved across round-trip.
- **Compression (`IsCompressed`)**: `PluginUtilityTranslation.WriteMajorRecord` (`Core/Plugins/Binary/Translations/PluginUtilityTranslation.cs:581-617`) honors `item.IsCompressed` and re-compresses the record body using .NET `ZLibStream(CompressionMode.Compress)` (`Core/Plugins/Binary/Translations/CompressionExport.cs:46-54`). Original zlib byte streams are not preserved byte-for-byte, though logically equivalent.
- **Deleted record bodies**: `PluginUtilityTranslation.WriteMajorRecord` (`L598`) executes `if (item.IsDeleted) return;` immediately after `writeEmbedded`, stripping any stray subrecords on deleted records.

### 5.3 Localized `.STRINGS` Fidelity Hazard

Inspecting `Core/Plugins/Binary/Translations/PluginUtilityTranslation.cs:561-579`, `Core/Plugins/Binary/Translations/StringBinaryTranslation.cs:317-346`, and `Core/Strings/StringsWriter.cs:25,59-86,102-176`:
- When `mod.UsingLocalization` is `true`, `SetStringsWriter` creates a `StringsWriter` targeting `Path.Combine(Path.GetDirectoryName(path)!, "Strings")`.
- `StringBinaryTranslation.Write` (`L344`) unconditionally calls `writer.MetaData.StringsWriter.Register(item, source)`, which increments `StringsWriter._index` from `1` (`StringsWriter.cs:71`).
- **Original `TranslatedString.StringsKey` IDs can NEVER be preserved** through `WriteToBinary`.
- **Consequences for QAC**:
  1. Cleaning any localized official master (`Skyrim.esm`, `Update.esm`, `Dawnguard.esm`, `HearthFires.esm`, `Dragonborn.esm`, `Fallout4.esm`, DLCs) or localized mod via `WriteToBinary` **renumbers every string ID** in the plugin and dumps brand-new loose `Strings\<Mod>_<Lang>.{STRINGS,DLSTRINGS,ILSTRINGS}` files into `<Data>\Strings\`.
  2. Unreferenced/dead string entries present in the original `.STRINGS` table are dropped (`SkyrimProcessor.cs:21-27`, `Fallout4Processor.cs:1177-1187`).
  3. Any external translation patch, BSA/BA2-packed strings file, or secondary language file not present during cleaning becomes desynchronized from the renumbered plugin!
  4. Setting `StringsWriter = null` does **not** fix this—it causes `StringBinaryTranslation.Write` (`L323-341`) to emit inline null-terminated strings instead of 4-byte uint32 IDs while `TES4.Localized` (`0x80`) remains set, **corrupting the plugin**.

### 5.4 Unknown Subrecords and Malformed / Corrupt Records

- **Unknown subrecords**: `BinaryReadParameters.ThrowOnUnknownSubrecord` defaults to `false` (`BinaryReadParameters.cs:33`). When `false`, generated `FillRecordType` switches silently skip unknown subrecords (`MajorRecord_Generated.cs:1717-1729,1845-1856`)—meaning a Mutagen round-trip **permanently deletes unknown subrecords**. When `true`, Mutagen throws `UnexpectedRecordException` and aborts loading the entire plugin.
- **Malformed / corrupt records**: Eager `CreateFromBinary` wraps parse failures in `SubrecordException` / `RecordException` (`PluginUtilityTranslation.cs:122-132,158-162`) and aborts loading the whole plugin. Lazy `CreateFromBinaryOverlay` defers parsing until property access, so corrupt untouched records won't fail during read—but calling `WriteToBinary` on the overlay still visits every record and throws.

### 5.5 Fallout 4-Specific Structures & Serialization Hazards

| Feature / Record | Primary Source | Findings & Fidelity Hazards |
|---|---|---|
| **Precombines (`XCRI`, `XPRI`, `PCMB`)** | `Fallout4/Records/Major Records/Cell.xml`, `Cell.cs:47-68,281-299,417-440` | `XCRI` (`CombinedMeshes` + `CombinedMeshReferences`) supports `XXXX` overflow subrecords; empty `XCRI` is omitted on write (`Cell.cs:285`). `XPRI` (`PhysicsReferences`) and `PCMB` (`PreCombinedFilesTimestamp`) are modeled and round-tripped. |
| **Previs (`VISI`, `RVIS`, `NoPreVis`)** | `Fallout4/Records/Major Records/Cell.xml`, `Cell.cs` | `VISI` (`PreVisFilesTimestamp`), `RVIS` (`InPreVisFileOf`), and `Cell.MajorFlag.NoPreVis` are modeled and round-tripped. |
| **Partial Forms (`0x4000`)** | `Fallout4/Records/Major Records/Quest.cs:22`, `Quest_Generated.cs:2637`, `Location.cs:9`, `Location_Generated.cs:3039` | `Quest` (`QUST`) and `Location` (`LCTN`) declare `MajorFlag.PartialForm = 0x4000` and `IsPartialFormable => true`. ITM logic must recognize `PartialForm` records (missing fields inherit from master rather than clearing them!). |
| **Orphaned `QuestChildren` GRUPs** | `Core/Plugins/Binary/Translations/SubgroupsBinaryTranslation.cs:64-99`, `Fallout4/Records/Major Records/Quest_Generated.cs:4816-4831`, `Tests/Processing/Fallout4Processor.cs:84-125` | **CRITICAL CORRUPTION HAZARD**: When a Fallout 4 plugin has a `QuestChildren` GRUP (type 10) without a preceding `QUST` record, Mutagen synthesizes an empty `Quest` (`Flags = 0`, **NOT `PartialForm = 0x4000`**) and **writes that synthetic `QUST` header to disk**, which overrides and wipes out the master quest in Fallout 4! |
| **`RACE` (`FormVersion < 78`) `RBPC`** | `Fallout4/Records/Major Records/Race.cs:315-328`, `Fallout4Mod_Generated.cs:24512-24523` | **CRASH BUG**: Writing a `RACE` with `FormVersion < 78` dereferences `writer.MetaData.RecordInfoCache!`, which `Fallout4Mod.WriteToBinary(FilePath)` never populates (`NullReferenceException`). |
| **`PlacedObject` dual `XLIB`** | `Fallout4/Records/Major Records/PlacedObject_Generated.cs:7652-7655,7691-7694,8147-8175` | `PlacedObject` maps two distinct properties (`LeveledItemBaseObject` and `LocationRefType`) to `RecordTypes.XLIB`, disambiguated by preceding field index (`lastParsed.ParsedIndex`) or occurrence count—sensitive to out-of-order subrecords. |

### 5.6 Catalog of Known Round-Trip Diffs vs. Bethesda / xEdit

Mutagen's own binary passthrough test harness (`Mutagen.Bethesda.Tests/Passthrough Tests/PassthroughTest.cs:108-131`, `SkyrimPassthroughTest.cs`, `Fallout4PassthroughTest.cs`, and `Processing/{Processor,SkyrimProcessor,Fallout4Processor}.cs`) explicitly pre-mutates official Bethesda ESMs before byte-comparing them against `WriteToBinary` output. This gives an authoritative catalog of **guaranteed round-trip diffs** on untouched records:

1. **Subrecord reordering** into canonical Loqui schema order: `CELL`, `REFR`, `ACHR`, all 8 `APlacedTrap` types in Skyrim (`SkyrimPassthroughTest.cs:22-210`); plus `RACE`, `STAT`, `MSTT`, `LVLI`, `CELL`, `REFR`, `ACHR`, `PHZD`, `PGRE`, `ANIO`, `ARMA`, `ARTO`, `ACTI`, `SCOL`, `BPTD`, `FURN`, `CONT` in Fallout 4 (`Fallout4PassthroughTest.cs:21-450`).
2. **Child record reordering**: `CellTemporaryChildren` always writes `LAND` → `NAVM` → placed refs (`SkyrimPassthroughTest.cs:211-214`, `Fallout4PassthroughTest.cs:356-359`); FO4 `QuestChildren` always writes `DLBR` → `DIAL` → `SCEN` (`Quest.cs:296-316`, `Fallout4PassthroughTest.cs:360-364`).
3. **Duplicate GRUP consolidation**: Duplicate top-level groups or cell/worldspace blocks are merged (`Core/Plugins/Binary/Processing/ModGroupMerger.cs:14-141`, `PassthroughTest.cs:123,200-226`).
4. **Float normalization**: `-0.0f` (`0x80000000`) and `float.Epsilon` become `+0.0f` (`Core/Translations/Binary/FloatBinaryTranslation.cs:15-23,86-100`, `Processor.cs:600-619`).
5. **Lossy float-color quantization**: Float RGB/RGBA colors (`NPC_.QNAM`, `REFR.XPRM`, FO4 `IMGS.TNAM`, `IMAD`, `MATT`, `LENS`, `GDRY`, `BNDS`) round-trip through 8-bit `System.Drawing.Color` (`byte / 255f`), losing precision or clipping HDR values (`Processor.cs:746-762`, `SkyrimProcessor.cs:125-137`, `Fallout4Processor.cs:213-217`).
6. **Radian/degree rotation drift**: Rotation floats scaled by `57.2958f` drift by ULPs (e.g. FO4 `FURN.SNAM` in `Processor.cs:649-687`, `Fallout4Processor.cs:188`).
7. **Boolean byte & padding normalization**: Multi-byte bools with values `> 1` or non-zero padding bytes normalize to `0x01` + zero padding (`Processor.cs:805-826`, `SkyrimProcessor.cs:578-592`, `Fallout4Processor.cs:218-224,338-343,364-369,425-430,459-464,549-554`).
8. **Null-terminated & fixed-width string trailing garbage zeroed/trimmed**: e.g. `STAT.MNAM` `0x104`-byte blocks (`SkyrimProcessor.cs:797-814`, `Fallout4Processor.cs:158-175`, `Processor.cs:348-362`).
9. **Master-index overflow clamping**: FormIDs with master index `> numMasters` are clamped to `_numMasters` (`Processor.cs:246-346,862-873`, `SkyrimProcessor.cs:282-433`, `Fallout4Processor.cs:1026-1175`).
10. **Record-specific schema normalizations**:
    - `CELL.DATA` 1-byte flags expanded to 2 bytes (`SkyrimProcessor.cs:206-219`).
    - Empty `REFR.XRMR` (`0`) removed (`SkyrimProcessor.cs:460-470`, `Fallout4Processor.cs:352-363`).
    - `DIAL.TIFC` regenerated from actual `Responses.Count` (`Skyrim/Records/Major Records/DialogTopic.cs:200-217`, `SkyrimProcessor.cs:239-264`, `Fallout4Processor.cs:490-516`).
    - FO4 `QUST.ANAM` (next alias ID) recomputed as `max(ALST/ALLS/ALCS) + 1` (`Quest.cs:223-247`, `Fallout4Processor.cs:963-993`).
    - `COCT` item counts regenerated (`SkyrimProcessor.cs:271-275`, `Fallout4Processor.cs:237-245`).
    - `FURN` markers, `REGN` `RDAT`s, and `PACK` data/inputs sorted by index (`SkyrimProcessor.cs:78-119,151-186,495-694`, `Fallout4Processor.cs:271-306,757-954`).
    - FO4 multiple `REFR.XWPG` subrecords merged into one (`Fallout4Processor.cs:371-388`); `ARMA.DNAM` value `3` clamped to `2` (`Fallout4Processor.cs:727-742`); `LVLI.LVLO` chance `> 100` clamped to `0` (`Fallout4Processor.cs:744-755`).

### 5.7 Surgical Binary Patching Alternative Already Built Into Mutagen

Crucially, `Mutagen.Bethesda.Core` ships **`BinaryFileProcessor`** (`Core/Plugins/Binary/Processing/BinaryFileProcessor.cs:8-300+`), which `PassthroughTest.TrimRecords` (`PassthroughTest.cs:284-318`) and `Processor.Remove` (`Processor.cs:455-463`) use to surgically delete/substitute exact byte ranges in a plugin stream and patch parent `GRUP` lengths without deserializing or re-serializing untouched records.

For QAC, a **surgical binary-patch writer** built on `RecordLocator` + `BinaryFileProcessor` (with Mutagen's typed write translation used *only* to serialize individual UDR-modified placed records and patch `TES4.HEDR.NumRecords` / `TES4.ONAM`) would:
- Preserve **100% of untouched records byte-for-byte** (including compression, float bits, float colors, subrecord order, unknown subrecords, and FO4 orphaned `QuestChildren` GRUPs).
- Preserve **original `.STRINGS` indices** with zero loose `.STRINGS` file generation!
- Still allow Mutagen's typed overlay/model and `LinkCache` to drive ITM detection, UDR restoration, and deleted navmesh reporting.

---

## 6. Multi-Game Abstraction Surface (`Mutagen.Bethesda.Core` vs. Per-Game APIs)

### 6.1 Shared Game-Agnostic Surface (`Mutagen.Bethesda.Kernel` & `Mutagen.Bethesda.Core`)

| Abstraction | Key Members & Purpose | Source Citation |
|---|---|---|
| **Identifiers & Metadata** | `GameRelease`, `GameCategory`, `ModKey`, `ModPath`, `ModType`, `MasterStyle`, `FormKey`, `FormID`, `RecordType`, `GameConstants` | `Kernel/GameRelease.cs`, `Kernel/GameCategory.cs`, `Kernel/Plugins/ModKey.cs`, `Core/Plugins/FormID.cs`, `Core/Plugins/Meta/GameConstants.cs` |
| **Load Order & Listings** | `ILoadOrderGetter`, `LoadOrder<T>`, `ILoadOrderListingGetter`, `LoadOrderListing`, `IModListingGetter`, `IModListingGetter<TMod>`, `ModListing<TMod>`, `MasterReferenceCollection`, `ModHeaderFrame` | `Core/Plugins/Order/LoadOrder.cs`, `LoadOrderListing.cs`, `ModListing.cs`, `Core/Plugins/Masters/MasterReferenceCollection.cs` |
| **Mod Containers** | `IModGetter`, `IModDisposeGetter`, `IMod`, `IContextGetterMod<TMod, TModGetter>`, `IContextMod<TMod, TModGetter>`, `IModHeaderCommon` (`MasterReferences`, `RawFlags`, `NumRecords`, `NextFormID`, `HeaderVersion`, `SetOverriddenForms`), `IGroupGetter` / `IGroup` | `Core/Plugins/Records/IMod.cs`, `IContextGetterMod.cs`, `IModHeaderCommon.cs`, `IGroup.cs` |
| **Generic Mod Creation / Import** | `ModFactory.ImportGetter` / `ImportSetter` / `Activator`, `ModFactory<TMod>`, `ModToGenericCallHelper.InvokeFromCategory` | `Core/Plugins/Records/ModFactory.cs:20-182`, `Core/Plugins/Utility/CategoryToGenericCallHelper.cs:6-42` |
| **Major Records & Contexts** | `IMajorRecordGetter` (`FormKey`, `EditorID`, `MajorRecordFlagsRaw`, `VersionControl`, `FormVersion`, `IsCompressed`, `IsDeleted`, `EnumerateFormLinks`), `IMajorRecord` (`IsCompressed`, `IsDeleted`, `Disable()`), `IFormVersionSetter`, `IMajorRecordIdentifierGetter`, `IMajorRecordEnumerable` (`EnumerateMajorRecords`, `Remove`), `IMajorRecordSimpleContextEnumerable`, `IModContext` / `IModContext<T>` | `Core/Plugins/Records/MajorRecord.cs`, `IFormVersionGetter.cs`, `IMajorRecordIdentifier.cs`, `IMajorRecordEnumerable.cs`, `IMajorRecordContextEnumerable.cs`, `Core/Plugins/Cache/ModContext.cs` |
| **Override Resolution** | `ILinkCache` (`TryResolve`, `Resolve`, `ResolveAll`, `ResolveSimpleContext`, `ResolveAllSimpleContexts` — generic & `Type`-based) | `Core/Plugins/Cache/ILinkCache.cs` |
| **Binary Read / Write & Raw Framing** | `BinaryReadParameters`, `BinaryWriteParameters`, `RecordLocator`, `RecordLocatorResults`, `MajorRecordFrame`, `SubrecordFrame`, `SubrecordPinFrame`, `RecordSpanExtensions`, `BinaryFileProcessor`, `ModTrimmer`, `ModGroupMerger`, `ModDecompressor` | `Core/Plugins/Binary/Parameters/`, `Core/Plugins/Analysis/RecordLocator.cs`, `Core/Plugins/Binary/Headers/`, `Core/Plugins/Binary/Processing/` |

### 6.2 Operations Requiring Per-Game Code (`Mutagen.Bethesda.Skyrim` & `Mutagen.Bethesda.Fallout4`)

| QAC Operation | Why Core Alone Is Insufficient | Per-Game Types Required |
|---|---|---|
| **UDR Undelete & Disable** | `IPlaced` and `IPositionRotation` do **not** exist in `Core`; Skyrim `IPlaced` has `Placement?`/`EnableParent?`/`Scale?` while Fallout 4 `IPlaced` is an empty marker and `Position`/`Rotation` live inline on `IPlacedObject`/`IPlacedNpc`/`IAPlacedTrap` (`Fallout4.IPositionRotation`). `PlayerRef` FormKey (`0x14`) and `EnableParent.Flag` are game-scoped. | Skyrim: `ISkyrimMod`, `IPlaced`, `IPlacedGetter`, `Placement`, `EnableParent`, `Constants.Player`  <br>Fallout 4: `IFallout4Mod`, `IPlacedObject`, `IPlacedNpc`, `IAPlacedTrap`, `IPositionRotation`, `EnableParent`, `Constants.Player` |
| **ITM `TranslationMask` Construction** | Game-specific `MajorRecordFlags` (field index 6), `Version2`, and container child-group masks (`Cell.TranslationMask`, `Worldspace.TranslationMask`, `DialogTopic.TranslationMask`, FO4 `Quest.TranslationMask`) are generated per-game. | `SkyrimMajorRecord.TranslationMask`, `Fallout4MajorRecord.TranslationMask`, per-game `Cell`/`Worldspace`/`DialogTopic`/`Quest` `TranslationMask`s |
| **Container Inspection & Empty Block Pruning** | `IMod` does not expose `Cells` (`CellBlock`/`CellSubBlock`), `Worldspaces` (`TopCell`/`WorldspaceBlock`/`WorldspaceSubBlock`), `DialogTopics.Responses`, or FO4 `Quests.{Scenes,DialogTopics,DialogBranches}`. | Skyrim: `ISkyrimMod`, `ICellBlock`, `ICellSubBlock`, `IWorldspace`, `IDialogTopic`  <br>Fallout 4: `IFallout4Mod`, `ICellBlock`, `ICellSubBlock`, `IWorldspace`, `IDialogTopic`, `IQuest` |
| **Deleted `NAVM` Detection & Context** | `INavigationMeshGetter` is game-specific (though `RecordType == "NAVM"` + `IMajorRecordGetter.IsDeleted` can be checked generically via raw `RecordLocator` or `rec.Registration.Name == "NavigationMesh"`). | `Skyrim.INavigationMeshGetter` / `Fallout4.INavigationMeshGetter` (or Core `RecordType("NAVM")`) |
| **Fallout 4 Partial Forms & Orphaned `QuestChildren`** | `Quest.MajorFlag.PartialForm` (`0x4000`), `Location.MajorFlag.PartialForm` (`0x4000`), and FO4-only `QuestChildren` GRUP type `10` are Fallout 4-specific. | `Fallout4.Quest.MajorFlag.PartialForm`, `Fallout4.Location.MajorFlag.PartialForm` |
| **Plugin Loading Entry Points** | `ModFactory.ImportGetter`/`ImportSetter` work generically via `GameRelease`, while strongly-typed `SkyrimMod.CreateFromBinary*` / `Fallout4Mod.CreateFromBinary*` take `SkyrimRelease` / `Fallout4Release`. | `SkyrimRelease` / `Fallout4Release` (convertible from `GameRelease` via `.ToSkyrimRelease()` / `.ToFallout4Release()`) |

---

## 7. Key Gaps & Downstream Architectural Decisions

Downstream ADRs and implementation specs for AutoQACNative must explicitly decide on the following:

1. **Licensing (`GPL-3.0-only`)**: Linking Mutagen requires AutoQACNative to comply with GPL-3.0-only (confirm project license alignment before adopting Mutagen as a direct dependency).
2. **Serialization Strategy (Full Mutagen Rewrite vs. Surgical `BinaryFileProcessor` Patching)**:
   - *Option A (Full Mutagen `WriteToBinary`)*: Fastest to build, **but** suffers from localized `.STRINGS` reindexing/loose-file emission, FO4 orphaned `QuestChildren` corruption, FO4 `RACE` `< 78` crash, silent unknown-subrecord stripping, and widespread byte diffs on untouched records (reordering, lossy float colors, `-0.0f`). Unsuitable for official localized ESMs (`Skyrim.esm`, `Update.esm`, `Dawnguard.esm`, `Fallout4.esm`, DLCs) without major workarounds!
   - *Option B (Hybrid: Mutagen Read/Analyze + Surgical `BinaryFileProcessor` Patching)*: Use Mutagen overlays + `LinkCache` for ITM/UDR/NAVM analysis, and `RecordLocator` + `BinaryFileProcessor` to excise ITM record byte ranges, splice newly serialized bytes **only** for UDR-repaired records, remove empty parent `GRUP`s, and update `TES4.HEDR.NumRecords` (and `TES4.ONAM` for ESMs). Preserves untouched records, unknown subrecords, FO4 orphaned `QuestChildren`, and `.STRINGS` tables **100% verbatim**.
3. **ITM Comparison Policy**: Decide between hybrid raw-subrecord + masked typed `Equals` (setting `TranslatedString.DefaultLanguageComparisonOnly = false` and checking for unknown subrecords via `MajorRecordFrame`) vs pure canonicalized raw subrecord comparison.
4. **Custom Transitive Master Loader**: Must bypass Mutagen's broken `TransitiveMasterLocator`, fix `Fallout4VR` implicit master (`Fallout4_VR.esm`), and load only the target plugin + transitive masters with incremental `LinkCache` injection so `COED` owners parse accurately.
5. **Explicit Pruning & Workarounds**: If using mutable `IMod` writes at any stage, add mandatory post-removal pruning of empty `CellSubBlock`/`CellBlock`/`WorldspaceSubBlock`/`WorldspaceBlock`, avoid typed `Worldspace.Remove(keys, typeof(ICell))`, avoid `Stream` overloads of `CreateFromBinary`/`WriteToBinary`, and guard against `CellBinaryOverlay` interleaved `NAVM` drops.
