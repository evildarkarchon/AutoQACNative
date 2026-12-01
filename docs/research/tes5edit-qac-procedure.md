# TES5Edit Quick Auto Clean (QAC) Reference Procedure — Primary-Source Investigation (Skyrim SE/AE & Fallout 4)

**Target Reference Codebase**: `TES5Edit` read-only submodule (**xEdit v4.1.5s**, `TES5Edit/Core/wbInterface.pas:61-67`)
**Target Games Analyzed**: Skyrim Special Edition / Anniversary Edition (`gmSSE`) and Fallout 4 (`gmFO4`)
**Primary Sources Only**: Every claim below is traced directly to the Delphi source code in `TES5Edit/xEdit/` and `TES5Edit/Core/`.

---

## Executive Summary of Non-Obvious Rules

Before diving into the line-by-line reference, the following primary-source findings are critical for designing an accurate AutoQACNative cleaning engine:

1. **Multi-Pass Loop with UDR Before ITM**: Quick Auto Clean does **not** run ITM removal first and does **not** run a single pass. In `-quickautoclean` mode, xEdit runs up to **three passes** (`TES5Edit/xEdit/xeMainForm.pas:19629-19708`, mirrored headlessly in `TwbQuickClean.Run` at `TES5Edit/Core/wbConflict.pas:2197-2224`):
   - **Pass 1**: `Apply Filter for Cleaning` → **`Undelete and Disable References` (UDR)** → **`Remove Identical to Master Records` (ITM)** → auto-save.
   - **Pass 2** (if Pass 1 modified the Plugin): `ResetAllConflict` → Filter → UDR → ITM → auto-save.
   - **Pass 3** (if Pass 2 still modified the Plugin): Filter → UDR → ITM (no inline save; any changes trigger save on close).
   - Running UDR *before* ITM allows a deleted reference restored by UDR (or its parent `CELL`, or records normalized by load/save fixups) to be recognized as ITM on Pass 2.
2. **ITM Compares Against the Originating Master, NOT the Winning Override (No ITPO Removal)**: xEdit classifies a record as `ctIdenticalToMaster` **only** when it matches the originating Master (`MasterOrSelf`, index `0`) with `caNoConflict` across all loaded Masters (`TES5Edit/Core/wbConflict.pas:574-670`). An **ITPO** (Identical to Previous Override — where Master A has `X`, intermediate Master B changes it to `Y`, and the target Plugin also has `Y`) receives `ctOverride` and is **never removed** by QAC. A record that reverts B back to A (`A=X, B=Y, Target=X`) receives `ctIdenticalToMasterWinsConflict` and is **also never removed**.
3. **Semantic (Not Byte-Exact) Comparison Semantics**: ITM detection compares `DisplaySortKey[True]` field-by-field (`TES5Edit/Core/wbConflict.pas:544, 571-576`), which means:
   - `Data Size`, `Form Version`, `Version Control Info 1`, and `Version Control Info 2` are **`cpIgnore`** (e.g., Form Version 43 vs. 44 never prevents ITM removal).
   - FormIDs are compared after remapping to **Load Order FormIDs**, not raw file-local master indices.
   - Localized strings (`LString`) are resolved through BSA/BA2 or loose `.STRINGS` files into text before comparison (requiring BSA/BA2 loading for localized Plugins).
   - Normal strings (`TwbStringDef`) are **case-insensitive** (`UpperCase`), whereas `TwbStringKCDef`/`TwbLStringKCDef` (`EDID`, etc.) are **case-sensitive**.
   - Floats normalize `±0.0`, denormals, near-zero (`SingleResolution = 5e-7`), and `NaN`s; angle floats (`wbFloatAngle`) wrap to `[0, 2π)` and round to **4 decimal places in degrees**.
   - `XLRL` (Location Reference) on placed references uses `cpBenignIfAdded` — adding an `XLRL` absent in the Master still produces `ctIdenticalToMaster` and **is removed as ITM**.
   - `NAVM` records with `ctConflictBenign` are removed as ITM, and `NVNM\Edge Links` are `cpIgnore` because QAC forces `SimpleRecords := False`.
   - `NAVI` records are **never** classified as ITM (`NodeDatasForMainRecord` restricts `NAVI` to the same `LoadOrder`).
4. **UDR Preserves Persistent Z-Coordinates and Removes Only `XESP` and `XTEL`**: On undelete, `SetIsDeleted(False)` restores the record from the **latest non-deleted, non-partial override among the Plugin's declared Masters** (or originating Master). `UndeleteAndDisable` only sets `Position.Z := -30000` when **`not GetIsPersistent`**, removes `Enable Parent` (`XESP`) and `XTEL`, sets `Initially Disabled`, and adds `XESP` pointing to `PlayerRef` (`0x00000014`) with Flags = `1` (`Opposite of Parent`). Deleted `NAVM` records, injected deleted references, and deleted references without a resolvable `BaseRecord` are **skipped with warnings**.
5. **No Hardcoded Skip List for DLCs / `Update.esm` / CC**: In `gmSSE` and `gmFO4`, TES5Edit only blocks editing `fsIsGameMaster` (`Skyrim.esm` / `Fallout4.esm`) and `fsIsHardcoded` (`SkyrimSE.exe` / `Fallout4.exe`). Official DLCs, `Update.esm`, and Creation Club Plugins are **editable and cleanable** in xEdit QAC; excluding them is a downstream Skip List policy, not an xEdit restriction.
6. **Major Skyrim SE vs. Fallout 4 Divergences**:
   - **Fallout 4** forces `AlwaysSaveOnam := True` (`AlwaysSaveOnamForce := True`) on **all** Plugins (including `.esp`), which also activates `MasterUpdateFixPersistence` on every FO4 save; **Skyrim SE** only rebuilds `ONAM` on ESM/ESL Plugins.
   - **Fallout 4** repurposes `GRUP` GroupType `10` as Quest Children (`QUST` → `DLBR`/`DIAL`/`SCEN`, `gcVWDAsQuestChildren`), making `QUST` a parent container in the cleaning tree; **Skyrim SE** keeps `DLBR`/`DIAL`/`SCEN` top-level.
   - **Skyrim SE** sorts `DIAL`→`INFO` chains and auto-fills missing `PNAM` (`gcCanSortINFO` + `FillPNAM := True`); **Fallout 4** has no `PNAM` linked list (`gcCanSortINFO` absent).
   - **Fallout 4** precombine/previs `CELL` subrecords (`VISI`, `RVIS`, `PCMB`, `CNAM`, `ZNAM`, `XPRI`, `XCRI`) are all compared at **`cpNormal`** (exact 2-byte arrays for timestamps); QAC has **no** special precombine/previs warning or skip for `REFR`s in `XCRI`.
   - **Skyrim SE** cleans `WRLD\RNAM` Large References on load (`CleanLargeReferences := True`, `cpIgnore`); **Fallout 4** does not use `RNAM`.

---

## 1. CLI Startup, Load Order Scoping, Master Resolution & Official Protections

### 1.1 CLI Switches & Forced QAC Settings

Mode parsing and initialization run in `_DoInit` (`TES5Edit/xEdit/xeInit.pas:595-1215`):

- **Activation (`TES5Edit/xEdit/xeInit.pas:891, 918-932`)**: Valid only when `xeToolMode = tmEdit` and `not xeSavesMode`:
  - **Quick Clean (manual save)**: `-quickclean`, `-qc`, or executable name containing `quickclean`/`qc` → sets `xeQuickClean := True`.
  - **Quick Auto Clean (auto-save)**: `-quickautoclean`, `-qac`, or executable name containing `quickautoclean`/`qac` → sets `xeQuickClean := True` and `xeQuickCleanAutoSave := True`.
  - Mutually exclusive with `xeQuickShowConflicts`, `xeAutoGameLink`, `xeQuickEdit`, and `xeQuickSEQ` (`TES5Edit/xEdit/xeInit.pas:1059-1083`).
- **Companion automation switches**:
  - `-autoload` (`xeAutoLoad := True`, `xeInit.pas:683-684`): bypasses the module picker if a valid single Plugin argument is passed (unless Ctrl is held, `xeMainForm.pas:4654`).
  - `-autoexit` (`xeAutoExit := True`, `xeInit.pas:686-687`): triggers `tmrShutdown` on QAC completion (`xeMainForm.pas:19706-19707`) and marks the session unattended (`xeUnattended`, `xeInit.pas:1224-1227`).
  - Path overrides (`DoInitPath`, `xeInit.pas:321-479`): `-D:<DataPath>`, `-P:<Plugins.txt>`, `-B:<BackupPath>`, `-I:<GameIni>`, `-CustomIni:<CustomIni>`, `-R:<LogFile>`, `-O:<OutputPath>` (note: `OutputPath` is used by LODGen/test modes, **not** by plugin saving — see §5.1).
  - ESL/slot overrides (`xeInit.pas:1014-1039`): `-IgnoreESL`/`-IgnoreLight`/`-IgnoreSmall`, `-PseudoESL`/`-PseudoLight`/`-PseudoSmall`, `-IgnoreMedium`/`-PseudoMedium`, `-IgnoreUpdate`/`-PseudoUpdate`.
- **Settings forcibly overridden when `xeQuickClean = True`**:

| Setting | Forced Value | Source Location | Effect on QAC |
| --- | --- | --- | --- |
| `Settings.FillPNAM` | `True` (if `gcCanSortINFO` in capabilities) | `xeInit.pas:920-921, 927-928` | SSE: populates missing `PNAM` on non-deleted `INFO`s. FO4: unchanged (`False`). |
| `Settings.WriteOffsetData` | `True` | `xeInit.pas:942-943` | Rebuilds `WRLD\OFST` on save (`PrepareOffsetData`). |
| `wbIKnowWhatImDoing` | `True` | `xeInit.pas:946` | Suppresses interactive `EditWarn` countdown dialog (`xeMainForm.pas:5217-5220`). Does **not** unlock `AllowEditGameMaster` unless `-IKnowIllBreakMyGameWithThis` is also passed (`xeInit.pas:1007-1008`). |
| `Settings.FillINOM`, `Settings.FillINOA` | `False` | `xeInit.pas:947-948` | Disables synthetic virtual `DIAL` `INOM`/`INOA` INFO-order subrecords so they don't add conflict noise. |
| `Settings.FixupPGRD` | `True` | `xeInit.pas:972` | Enables pathgrid fixups (legacy games). |
| `Settings.AllowInternalEdit` | `True` | `xeInit.pas:973` | **Overrides** `-nofixup` / `-skipInternalEditing` (parsed earlier at lines 951-964), forcing all `AfterLoad` internal-edit normalizations active. |
| `DefineOptions.SimpleRecords` | `False` | `xeInit.pas:974` | Forces full structured record decoding (critical for `NAVM` `NVNM\Edge Links` → `cpIgnore`). |
| `Settings.BuildRefs` | `False` | `xeMainForm.pas:4814-4815` | Skips building cross-reference caches for speed. |
| `ModGroups` | Disabled / skipped | `xeMainForm.pas:19595-19617` | Never loads or activates ModGroups during QAC. |
| `Settings.SortSubRecords`, `FlagsAsArray`, `wbDisplayLoadOrderFormID`, `wbHideUnused` | `True` | `xeMainForm.pas:4372-4376` | Enables definition-order subrecord matching, per-bit `TwbFlag` comparison, load-order FormID comparison, and hiding unused fields. |

### 1.2 Load Order Scoping: Target + Transitive Masters Only

QAC **never** loads the full Load Order. Startup plugin selection executes in `TfrmMain.DoInit` (`TES5Edit/xEdit/xeMainForm.pas:4600-4759`):

1. **Discover all modules in `DataPath`** (`TwbLoadingModuleList.LoadModules`, `TES5Edit/Core/wbLoadOrder.pas:117-492`), scanning `.esm`, `.esp`, `.esu`, `.esl` (plus `.ghost` if unghosted file absent) and reading each file's `MAST` header list and header flags via `MastersForFile` (`wbLoadOrder.pas:193`).
2. **Deactivate everything** (`Modules.DeactivateAll`, `xeMainForm.pas:4620`), then activate and tag (`mfTaggedForPluginMode`) only the plugin(s) passed on the command line (`xeMainForm.pas:4622-4650`).
3. **Enforce single-plugin constraint**:
   - In `-autoload` CLI mode (`xeMainForm.pas:4655-4659`): if `Length(Modules.FilteredByFlag(mfTaggedForPluginMode)) <> 1`, refuses start with `'Exactly one module must be selected for Quick Clean mode.'`
   - In interactive GUI mode (`xeMainForm.pas:4670-4693`): opens `TfrmModuleSelect` with `MinSelect := 1`, `MaxSelect := 1`, `HideFlag := mfIsGameMaster`.
   - Final guard (`xeMainForm.pas:4715-4720`): aborts if `mfTaggedForPluginMode` count `<> 1`.
4. **Transitive Master activation and load simulation (`xeMainForm.pas:4755-4758`)**:
   - `Modules.ActivateMasters` (`Core/wbInterface.pas:29794-29802, 29604-29613`) recursively marks `mfActive` on all `miMasters` of the target Plugin.
   - `Modules := lModules.SimulateLoad(Modules)` (`Core/wbInterface.pas:29889-29962`) performs a depth-first topological load of only `mfActive` / `mfForceLoad` modules, raising an exception on circular dependencies or missing Masters.
   - Note: In `TfrmModuleSelect.SimulateLoad` (`xeModuleSelectForm.pas:768-771`), `mfForceLoad` is also set on `mfIsGameMaster` because `Settings.AlwaysLoadGameMaster := True` (`wbInterface.pas:7766`). In `TLoaderThread.Execute` (`xeMainForm.pas:20422-20439`), whenever index 0 is `GameMasterEsm` (`Skyrim.esm` or `Fallout4.esm`), xEdit also loads the embedded hardcoded `.exe` dat (`SkyrimSE.exe` / `Fallout4.exe`) with `fsIsHardcoded` at `LoadOrder = 0`.
5. **Navigation Tree Isolation (`TfrmMain.ReInitTree`, `xeMainForm.pas:14075-14082`)**: While `xeQuickClean = True`, only the single `mfTaggedForPluginMode` Plugin is added to the navigation tree (`vstNav`), even though all required Masters remain loaded in `Files` / `xeContext.Files` for conflict evaluation.

### 1.3 Master Resolution & ESL / Light / Medium / Small Flag Handling

Load order sorting in `TwbLoadingModuleList.LoadModules` (`TES5Edit/Core/wbLoadOrder.pas:38-74, 185-235, 321-360`) orders modules by:

1. `mfHasBlueprintFlag` (non-blueprint before blueprint; Starfield only).
2. `miOfficialIndex`:
   - `GameMasterEsm` (`Skyrim.esm` / `Fallout4.esm`): `Low(Integer)` (`wbLoadOrder.pas:321-327`).
   - `GameExeName` (`SkyrimSE.exe` / `Fallout4.exe`): `Succ(Low(Integer))` (`wbLoadOrder.pas:328-332`).
   - `Update.esm` (Skyrim family only, `lGameDef.IsSkyrim`): `mlUpdateIndex` (default `0`, before DLCs; `wbLoadOrder.pas:334-340`).
   - `OfficialDLC` array indices (`0..N`, `wbLoadOrder.pas:342-348`):
     - **SSE** (`wbDefinitionsTES5.pas:10916`): `['Dawnguard.esm', 'HearthFires.esm', 'Dragonborn.esm']`.
     - **FO4** (`wbDefinitionsFO4.pas:13288-13289`): `['DLCRobot.esm', 'DLCworkshop01.esm', 'DLCCoast.esm', 'DLCworkshop02.esm', 'DLCworkshop03.esm', 'DLCNukaWorld.esm', 'DLCUltraHighResolution.esm']`.
3. `miCCIndex`: sequential order read from `Skyrim.ccc` / `Fallout4.ccc` in the parent game directory (`xeMainForm.pas:4463-4478`, `wbLoadOrder.pas:350-356`).
4. `mfIsESM` (when `gcMastersLoadFirst` is set — true for both SSE and FO4): true if header has `0x00000001` (`IsESM`) **or** file extension is `.esm` or `.esl` (`gcMasterFlagFromExtension`, `wbLoadOrder.pas:185-189, 196-202`).
5. `miPluginsTxtIndex`: line order in `Plugins.txt` (`gcOrderFromPluginsTxt`, active lines prefixed with `*`; `loadorder.txt` is **not** read for SSE or FO4 because `gcOrderFromLoadOrderTxt` is unset, `wbInterface.pas:6791-6792`).
6. File modification timestamp (`miDateTime`), then case-insensitive filename (`CompareText`).

**Slot Allocation (`TwbModuleList.SimulateLoad`, `Core/wbInterface.pas:29914-29934`)**:
- Both `gmSSE` and `gmFO4` enable `gcLightPlugins` (`wbInterface.pas:6773-6774`) with `gdLightFlag := $00000200` (`wbInterface.pas:7054`) and `.esl` extension support (`wbLoadOrder.pas:180-181, 216-217`).
- Neither `gmSSE` nor `gmFO4` enables `gcMediumPlugins` (`0x400`), `gcBlueprintPlugins` (`0x800`), `gcUpdatePlugins` (`0x100000`), or `gcComplexFileFileID` (all Starfield-only, except VR ESL DLLs on `gmTES5VR`/`gmFO4VR`, `wbInterface.pas:6775-6780, 7027-7042`).
- During `SimulateLoad`:
  - Light modules (`mfHasLightFlag`, unless `-IgnoreLight`/`-IgnoreESL`) receive sequential `FE xxx` slots (`0..4095`), raising `'Too many light modules'` on overflow.
  - Full modules receive sequential 1-byte slots (`00..FD`, max `254` when light slots exist), raising `'Too many full modules'` on overflow.
- **ESL Save Enforcement (`TwbFile.PrepareSave`, `Core/wbImplementation.pas:11183-11190, 11434-11444`)**:
  - `.esm` files have `IsESM := True` forced on save; `.esl` files have both `IsESM := True` and `IsLight := True` forced on save.
  - Any Light-flagged file fails to save with an exception if any new record owned by the file has `(FormID.ToCardinal and $00FFF000) <> 0` (ObjectID `> 0xFFF`).
  - Extended low ObjectID range (`0x000..0x7FF`, `GetAllowHardcodedRangeUseByGeneration`, `Core/wbImplementation.pas:9660-9680`) is permitted only when `GetMasterCount(True) > 0` **and** `HEDR\Version >= gdHardcodedRangeMinVersion` (`1.709` for SSE, `1.0` for FO4).

### 1.4 Hardcoded Protections & Warnings for Official Base Masters

| Plugin Category | Flags Set in xEdit | Protected in SSE / FO4 QAC? | Source Evidence |
| --- | --- | --- | --- |
| `Skyrim.esm` / `Fallout4.esm` | `mfIsGameMaster`, `fsIsGameMaster`, `fsIsOfficial` | **Yes — hard-blocked by default**: hidden from QAC module picker (`HideFlag := mfIsGameMaster`); `TwbFile.GetIsEditable` returns `False` unless `-IKnowWhatImDoing -IKnowIllBreakMyGameWithThis` (`AllowEditGameMaster := True`). Also forced `fsMemoryMapped`. | `xeMainForm.pas:4675`, `xeInit.pas:1007-1008`, `wbImplementation.pas:8337-8350, 10166-10175` |
| `SkyrimSE.exe` / `Fallout4.exe` | `mfIsHardcoded`, `fsIsHardcoded` | **Yes — always read-only**: `GetIsEditable` always `False`. | `wbImplementation.pas:10173` |
| `Update.esm` (SSE), Official DLCs (`Dawnguard.esm`, `HearthFires.esm`, `Dragonborn.esm`; FO4's 7 DLC ESMs) | `miOfficialIndex < High(Integer)`, `fsIsOfficial` | **No cleaning block or warning in SSE/FO4.** `GetIsEditable` is `True`! Only `fsMemoryMapped` is forced (blocking direct in-place save, `wbImplementation.pas:8355-8357`). Note: `fsIsOfficial` is edit-locked **only** for Starfield (`gmSF1`, `wbImplementation.pas:10177-10179`). | `wbImplementation.pas:8355-8357, 8393-8395, 10166-10180` |
| Creation Club Plugins (`Skyrim.ccc`, `Fallout4.ccc`) | `miCCIndex < High(Integer)` (not even `fsIsOfficial`) | **No cleaning block or warning.** Only `fsMemoryMapped` is forced (`wbImplementation.pas:8356-8357`). | `wbLoadOrder.pas:350-356`, `wbImplementation.pas:8356-8357` |

**Implication for AutoQACNative**: Any Skip List excluding `Update.esm`, official DLCs, or Creation Club content is an AutoQACNative / community safety policy rather than something enforced inside TES5Edit.

---

## 2. Cleaning Filter & ITM Detection Semantics

### 2.1 End-to-End Multi-Pass QAC Execution Loop

In `TfrmMain.WMUserLoaderDone` (`TES5Edit/xEdit/xeMainForm.pas:19629-19708`) and headlessly in `TwbQuickClean.Run` (`TES5Edit/Core/wbConflict.pas:2197-2224`):

```text
Pass 1:
  1. Apply Filter for Cleaning   (mniNavFilterForCleaning / TwbQuickClean.Filter)
  2. Undelete & Disable Refs     (mniNavUndeleteAndDisableReferences / TwbQuickClean.Undelete)
  3. Remove Identical to Master  (mniNavRemoveIdenticalToMaster / TwbQuickClean.RemoveIdentical)
  4. WasUnsaved := (esUnsaved in TargetFile.ElementStates)
  5. If xeQuickCleanAutoSave: SaveChanged(Silent=True)  [abort QAC on srAbort/srError]

Pass 2 (only if xeQuickCleanAutoSave AND Pass 1 WasUnsaved):
  6. ResetAllConflict            (increments ConflictRulesGeneration / ConflictView epoch)
  7. Apply Filter for Cleaning
  8. Undelete & Disable Refs
  9. Remove Identical to Master
 10. WasUnsaved := (esUnsaved in TargetFile.ElementStates)
 11. SaveChanged(Silent=True)    [abort QAC on srAbort/srError]

Pass 3 (only if xeQuickCleanAutoSave AND Pass 2 WasUnsaved):
 12. Apply Filter for Cleaning   (note: NO ResetAllConflict before Pass 3)
 13. Undelete & Disable Refs
 14. Remove Identical to Master  (note: NO inline SaveChanged(True) after Pass 3)

Report:
 15. Emit LOOT Masterlist Dirty Info (mniNavLOManagersDirtyInfoClick / ReportDirtyInfo)
 16. wbProgress('Quick Clean mode finished.')
 17. If xeAutoExit: enable tmrShutdown -> FormClose -> SaveChanged(Silent=False) -> RenamePendingSaves
```

**Why multiple passes are necessary**:
- Within a single pass, `Undelete` runs **after** `Filter` without re-filtering. If UDR restores a deleted reference to a state that is now ITM (e.g., Master already had it disabled with identical `XESP`/`DATA`), or if `PrepareSave` / `AfterLoad` fixups (e.g., `MasterUpdateFixPersistence`, `FillPNAM`, `ClampFormID`) change records on Save 1, those ITMs and newly emptied parent `CELL`/`WRLD`/`DIAL`/`QUST` records are only detected after `ResetAllConflict` and Pass 2's fresh `Filter`.
- Pass 2 also generates a clean `DirtyInfo` record under the post-Pass-1 CRC32 for the LOOT report (see §5.4).

### 2.2 `Apply Filter for Cleaning`

Implemented in `TfrmMain.mniNavFilterForCleaningClick` (`TES5Edit/xEdit/xeMainForm.pas:12756-12827`) and `TwbQuickClean.Filter` / `TwbCleanNode.Judge` (`TES5Edit/Core/wbConflict.pas:1587-1680, 1976-2013`):

1. **All filter predicates are cleared** (`FilterConflictAll := False`, `FilterConflictThis := False`, `FilterDeleted := False`, `FilterByHasPrecombinedMesh := False`, etc.), `FlattenBlocks := False`, `FlattenCellChilds := False`, `AssignPersWrldChild := False`, and `DisableConflictViewModes` forces `ModGroupsEnabled := False`, `OnlyMasterAndLeafs := False`, and `QuickShowConflicts := False` (`xeMainForm.pas:12758-12819, 14409-14424`).
2. **Only one option is active**: `InheritConflictByParent := True` (`xeMainForm.pas:12817`). Both `mniNavUndeleteAndDisableReferencesClick` (`xeMainForm.pas:10435-10461`) and `mniNavRemoveIdenticalToMasterClick` (`xeMainForm.pas:10674-10700`) refuse to run unless this exact precondition holds.
3. **Tree hierarchy (`wbParentedGroupTypes`, `Core/wbConflict.pas:1587-1592`, `xeMainForm.pas:4379-4381`)**:
   - Top-level `GRUP` (GroupType `0`) → records & subgroups.
   - Parent records own their immediately following child `GRUP` whose `GroupLabel = Record.FormID`:
     - **Skyrim SE**: GroupTypes `[1, 6, 7]` (`WRLD` → `1` World Children; `CELL` → `6` Cell Children containing `8` Persistent and `9` Temporary; `DIAL` → `7` Topic Children).
     - **Fallout 4**: GroupTypes `[1, 6, 7, 10]` (adds `QUST` → `10` Quest Children containing `DLBR`, `DIAL`, `SCEN` because `gcVWDAsQuestChildren` is set).
4. **Bottom-up evaluation (`xeMainForm.pas:12374-12625`, `wbConflict.pas:1641-1680`)**:
   - Traverses the tree in post-order (children before parents).
   - For each `IwbMainRecord`, calls `ConflictView.LevelForMainRecord(MainRecord, Files, ..., ConflictAll, ConflictThis)` and stores **both**:
     - `OrgConflictThis` (`cnOwn`): the record's own conflict status.
     - `ConflictThis` (`cnThis`): initialized to `OrgConflictThis`, then updated via `InheritStateFromChildren` (`xeMainForm.pas:6521-6545`, `wbConflict.pas:1674-1678`):
       ```pascal
       if Child.ConflictThis > Parent.ConflictThis then
         Parent.ConflictThis := Child.ConflictThis;
       ```
   - `TConflictThis` enum ordering (`Core/wbInterface.pas:340-351, 368-381`):
     `ctUnknown < ctIgnored < ctNotDefined < ctIdenticalToMaster < ctOnlyOne < ctHiddenByModGroup < ctMaster < ctConflictBenign < ctOverride < ctIdenticalToMasterWinsConflict < ctConflictWins < ctConflictLoses`.
   - Because every non-ITM status (`ctOnlyOne`, `ctConflictBenign`, `ctOverride`, `ctConflictWins`, etc.) is **strictly greater** than `ctIdenticalToMaster`, any single non-ITM child raises its parent `GRUP` and parent `CELL`/`WRLD`/`DIAL`/`QUST` above `ctIdenticalToMaster`.

### 2.3 Conflict Status Calculation & Exact Equality Semantics

#### Record Chain Construction (`TwbConflictView.NodeDatasForMainRecord`, `Core/wbConflict.pas:1231-1382`)
- **Standard records** (`wbConflict.pas:1316-1327`): `Master := aMainRecord.MasterOrSelf`, followed by `Master.Overrides[0..OverrideCount-1]` in load order. If `Master.OverrideCount = 0` (and not `GMST`/`DFOB`), fast-paths to `caOnlyOne` / `ctOnlyOne` (`wbConflict.pas:1505-1509`).
- **`GMST` and `DFOB`** (`wbConflict.pas:1251-1268`): matched across all loaded files by **`EditorID`** rather than FormID.
- **`NAVI`** (`wbConflict.pas:1270-1290`): matched **only** across files with `aFiles[i].LoadOrder = aMainRecord.GetFile.LoadOrder`. Because each plugin has a distinct load order in QAC, `Length(NodeDatas) = 1` → **`ctOnlyOne` always**.
- **`TES4` file header** (`wbConflict.pas:1292-1314`): also restricted to the same `LoadOrder` → **`ctOnlyOne` always** (and `TwbFile.IsElementRemovable` returns `False` for `HeaderSignature` anyway, `wbImplementation.pas:10871`).

#### Recursive Element & Field Comparison (`wbConflictLevelForChildNodeDatas` & `wbConflictLevelForNodeDatas`, `Core/wbConflict.pas:412-1229`)
1. **Container traversal (`wbConflictInitChildren`, `wbConflict.pas:793-1040`; `wbConflictCellElement`, `wbConflict.pas:708-728`)**:
   - **Record & SubRecordStruct members (`etMainRecord`, `etSubRecordStruct`)**: matched by canonical definition member index (`ElementBySortOrder[i]`), NOT physical subrecord order on disk. With `SortSubRecords := True` (`xeMainForm.pas:4373`), records marked `.SetUnordered` (such as `CELL` and `REFR`) sort subrecords into definition order on init (`wbImplementation.pas:17889-17890`).
   - **Sorted containers (`IwbSortableContainer.Sorted = True`, e.g., `wbArrayS`/`wbRArrayS` such as `XPRI`, `XCRI`, `XCLR`, `XLKR`, `KWDA`, and `TwbFlag` arrays)**: matched by `DisplaySortKey[False] + '<DupCounter>'` (`wbConflict.pas:850-908`), so **element order is ignored**.
   - **Alignable unsorted arrays (`SortableContainer.Alignable = True`)**: when `AlignArrayElements = True` (default) and `ElementCount <= AlignArrayLimit` (`5000`, `wbConflict.pas:270-271, 911-1035`), aligned via `TDiff` LCS diff on `DisplaySortKey[False]`; if over 5000 elements or `dfNotAlignable`, compared index-by-index.
   - **Elements with `DontShow = True`** (e.g., `wbNeverShow` on `wbUnused`, `WRLD\RNAM`, `WRLD\OFST`, `WRLD\CLSZ`, `CELL\XCLL` on exterior cells, `CELL\XCLR` on interior cells): cleared to `nil` with `vnfDontShow` (`wbConflict.pas:751-754`) and **skipped in comparison** (`wbConflict.pas:451-454`).
   - **Partial Forms**: missing subrecords on a record where `IsPartialForm = True` get `vnfIgnore` + `vnfIsPartialForm` (`wbConflict.pas:757-764`) and are treated as `cpIgnore` (`wbConflict.pas:545-546`).

2. **Leaf comparison (`wbConflictLevelForNodeDatas`, `Core/wbConflict.pas:412-706`)**:
   - Compares `Element.DisplaySortKey[True]` via case-sensitive string equality `SameStr` (`wbConflict.pas:544, 571, 576`).
   - `FirstElement` is index `0` (`MasterOrSelf`); `LastElement` is the last non-partial-missing element (`wbConflict.pas:475-482`).
   - **Key `TwbConflictPriority` rules**:
     - `cpIgnore`: always yields `ctIgnored` (`wbConflict.pas:557-558`); excluded from `UniqueValues`.
     - `cpNormalIgnoreEmpty`: missing elements yield `ctIgnored` (`wbConflict.pas:494-502, 555-556`).
     - `cpBenignIfAdded` (used on `XLRL` — Location Reference on `REFR`/placed refs in both SSE and FO4, `wbDefinitionsTES5.pas:2166, 3270, 9837`; `wbDefinitionsFO4.pas:3193, 4516, 11620`): when the Master did **not** have the element (`not Assigned(FirstElementNotIgnored)`) and the override added it without a later override changing it (`SameAsLast`), lines `579-586` set `ThisPriority := cpBenign; Priority := cpBenign; SameAsFirst := True;`, resulting in **`ConflictThis := ctIdenticalToMaster`** and `Result := caConflictBenign`! Thus an override differing **only** by an added `XLRL` **is removed as ITM**.
     - `cpBenign`: caps `ConflictThis` at `ctConflictBenign` (`wbConflict.pas:596-597`) and `ConflictAll` at `caConflictBenign` (`wbConflict.pas:637`).
     - `cpOverride`: caps `ConflictThis` at `ctOverride` (`wbConflict.pas:598-599`).
     - `cpFormID`: resolves to `cpCritical` normally, or **`cpBenign`** on `GMST` and `DFOB` (`wbImplementation.pas:29157-29161, 34589-34594`).
   - **Optional-and-missing all-zero rule (`wbConflict.pas:679-700`)**: If a differing element has `esOptionalAndMissing`, is an `etArray`/`etStruct`/`etValue` of numeric/string/struct/array def types, is missing (`dtEmpty`) in at least one plugin, and every present instance has all-zero bytes (`ContentIsAllZero`, `wbImplementation.pas:34848-34863`), the conflict is downgraded to `caNoConflict` / `ctIdenticalToMaster`.

3. **Record Header fields (`TwbGameDefCommon.wbRecordHeader`, `Core/wbDefinitionsCommon.pas:8614-8633`)**:
   - `Signature` (4 bytes): `cpCritical` — compared.
   - `Data Size` (uint32): **`cpIgnore`** — ignored.
   - `Record Flags` (uint32): compared per bit via `TwbFlag` children (`FlagsAsArray := True`, `xeMainForm.pas:4376`; `wbImplementation.pas:33042-33075`):
     - Bits in `flgIgnoreMask` (`TwbFlag.GetConflictPriority`, `wbImplementation.pas:34582-34583`) yield **`cpIgnore`**:
       - Bit 18 (`Compressed`, `0x00040000`) is ignored on **`CELL`, `NAVM`, `LAND`, `NPC_`** in both SSE and FO4 (`wbDefinitionsTES5.pas:4293, 5573, 7886, 8291`; `wbDefinitionsFO4.pas:5897, 7154, 9786, 10229`).
       - Bit 14 (`Partial Form`, `0x00004000`) is ignored on **`CELL`, `DIAL`, `WRLD`** (SSE) and **`CELL`, `DIAL`, `LCTN`, `QUST`, `WRLD`** (FO4).
     - When `Deleted` (bit 5) or `Partial Form` (bit 14) is set on a record, `TwbFlagsDef.FlagGetCP` (`wbInterface.pas:19224-19245`) sets **all other record flags** to `cpIgnore`.
     - **Subtle edge case on unnamed bit 18**: On record types that do *not* name bit 18 `'Compressed'` (everything other than `CELL`, `NAVM`, `LAND`, `NPC_`), unnamed bits do not create `TwbFlag` children (`wbImplementation.pas:33052`). If *no* named flag is set in either Master or Override, `cnsHasChildren` is false and `TwbFlagsDef.ToSortKey` (`wbInterface.pas:19389-19399`) compares all 64 bits raw (so a `Compressed` difference alone causes `ctOverride`). If *any* named flag is set, `cnsHasChildren` is true and unnamed bit 18 is skipped!
   - `FormID` (uint32): `cpFormID` — compared as remapped `LoadOrderFormID`.
   - `Version Control Info 1` (4 bytes): **`cpIgnore`** — ignored.
   - `Form Version` (uint16): **`cpIgnore`** — ignored (Form Version 43 vs. 44 never blocks ITM removal).
   - `Version Control Info 2` (2 bytes): **`cpIgnore`** — ignored.

4. **Type-specific `ToSortKey` normalization rules**:
   - **FormIDs (`TwbFormIDDefFormater.ToSortKey`, `Core/wbInterface.pas:22271-22318`)**: Unless `IsHardcoded`, `IsNone`, or `dfUseLoadOrder`, resolves `GetMainRecord` → `MainRecord.LoadOrderFormID` (falling back to `_File.FileFormIDtoLoadOrderFormID`). Different local master indices pointing to the same target record compare **equal**.
   - **Floats (`TwbFloatDef.ToValue` & `ToSortKey`, `Core/wbInterface.pas:20897-20975, 21032-21086`)**:
     - `±0.0`, denormals, and values within `SingleResolution = 0.0000005` (`DoSingleSameValue`, `wbInterface.pas:6634-6639`) or `Single.Epsilon` normalize to `0`.
     - All `NaN` bit patterns normalize to `StringOfChar(' ', 40)`; `+Inf` / `-Inf` / `±maxSingle` normalize identically.
     - Finite values format fixed-point to `19` decimal places by default (or `fdDigits` when set).
     - Angle floats (`wbFloatAngle`, `wbInterface.pas:12115-12163`, used for `REFR` rotation) run `wbNormalizeRadians` (`wbInterface.pas:6650-6668`, wrapping `[0, 2π)` and snapping near `0` or `2π` to `0.0`), scale by `180/π`, and round to `wbAngleDigits = 4` decimal places (`wbInterface.pas:222-225`).
   - **Strings**:
     - `TwbStringDef.ToSortKey` (`wbInterface.pas:20375-20380`): applies `UpperCase(...)` → **case-insensitive**.
     - `TwbStringKCDef` & `TwbLStringKCDef` (`wbInterface.pas:26583-26597`, used for `EDID` etc.): no `UpperCase` → **case-sensitive**.
     - `TwbLStringDef.ToStringNative` (`wbInterface.pas:25663-25683`): resolves localized uint32 string IDs via `LocalizationHandler.GetValue` into actual text strings (from loaded `.bsa`/`.ba2` or loose `Strings\`), comparing text rather than raw string IDs.
   - **Unused / padding (`wbUnused`, `wbInterface.pas:11953-11987`)**: `cpIgnore` + `wbNeverShow` — completely ignored. `TwbByteArrayDef` with `dfZeroSortKey` (`wbInterface.pas:22970-22972`) normalizes bytes to `'0'`s of the same length.
   - **Special ignored fields**:
     - `CELL\XCLW` (Water Height): `cpIgnore` on interior cells (`DATA` bit 0 = 1) in both SSE and FO4 (`wbDefinitionsTES5.pas:1651-1684`, `wbDefinitionsFO4.pas:2076-2108`).
     - `NAVM\NVNM\Edge Links`: `wbNAVMEdgeLinksGetCP` (`wbDefinitionsCommon.pas:2447-2453`) returns `cpIgnore` whenever `SimpleRecords = False` (which QAC forces!).
     - `WRLD\RNAM` (Large References, SSE), `WRLD\OFST`, `WRLD\CLSZ`: `cpIgnore` + `wbNeverShow` (`wbDefinitionsCommon.pas:10013-10037, 10074-10102, 10288-10312`).

### 2.4 `Remove Identical to Master Records` Decision Table (`wbCleanDecide`)

Both `TfrmMain.mniNavRemoveIdenticalToMasterClick` (`xeMainForm.pas:10643-10788`) and `TwbQuickClean.RemoveIdentical` (`wbConflict.pas:2103-2180`) walk the filtered tree **bottom-up** (`GetLast` → `GetPrevious` / post-order) and delegate every node decision to `wbCleanDecide` (`Core/wbConflict.pas:1703-1752`) and execution to `wbCleanApply` (`Core/wbConflict.pas:1754-1768`):

| Node / Case | `wbCleanDecide` Result | Action / Rationale |
| --- | --- | --- |
| MainRecord, `LiveChildren = 0`, `ConflictThis = ctIdenticalToMaster`, not injected, `IsRemovable` | `qcRemove` | Removes record (and its empty child `GRUP` container if any); increments `RemovedCount`. |
| `NAVM`, `LiveChildren = 0`, `ConflictThis = ctConflictBenign`, not injected, `IsRemovable` | `qcRemove` | **Special `NAVM` exception** (`wbConflict.pas:1724-1726`): benign-conflict navmeshes are removed as ITM. |
| Any `IwbGroupRecord` (`GRUP`), `LiveChildren = 0`, `IsRemovable` | `qcRemove` | **Empty `GRUP` cleanup** (`wbConflict.pas:1733`): removes any top-level, block/subblock, world/cell/topic/quest, persistent/temporary `GRUP` left empty after bottom-up child deletion (does **not** increment `RemovedCount`, which only counts `IwbMainRecord`, `xeMainForm.pas:10729, 10750-10751`). |
| MainRecord, `LiveChildren > 0`, `OrgConflictThis = ctIdenticalToMaster`, `AllowMakePartial = True`, `not IsPartialForm`, `CanBePartial`, not injected, `IsRemovable` | `qcMakePartial` | Converts parent (`CELL`/`WRLD`/`DIAL`, plus FO4 `LCTN`/`QUST`) into a Partial Form (`MakePartialForm`, `wbImplementation.pas:21114-21149`); increments `RemovedCount`. **Disabled by default** — requires `-IKnowWhatImDoing -AllowMakePartial` (`xeInit.pas:852-857`). |
| MainRecord, `LiveChildren = 0`, `AllowMakePartial = True`, `IsPartialForm`, empty/nil `ChildGroup`, not injected, `IsRemovable` | `qcRemove` | Removes orphaned empty Partial Form (`wbConflict.pas:1735-1740`). |
| Qualifying node where `IsRemovable = False` (e.g., `TES4` header, `fsIsGameMaster`, `dfInternalEditOnly` non-empty top-level `GRUP`) | `qcCantRemove` | Logs `'Can''t remove: ' + Name`; does not modify. |
| **ITPO** (Master A=`X`, Master B=`Y`, Target=`Y`) | **`qcKeep`** | `SameAsFirst` (vs A) is `False` → `ctOverride` (`wbConflict.pas:574-666`). **Never removed as ITM.** |
| **Reverting override** (Master A=`X`, Master B=`Y`, Target=`X`) | **`qcKeep`** | `caConflict` + `ctIdenticalToMasterWinsConflict` (`wbConflict.pas:616-663`). **Never removed.** |
| **Injected record** (`MasterOrSelf.IsInjected = True`) | **`qcKeep`** | Explicitly blocked at `wbConflict.pas:1742`. **Never removed.** |
| **Parent with live non-ITM children** (`CELL`, `WRLD`, `DIAL`, FO4 `QUST`) when `AllowMakePartial = False` | **`qcKeep`** | `LiveChildren > 0` blocks deletion (`wbConflict.pas:1713`) and inherited `ConflictThis` > `ctIdenticalToMaster`. |
| **`NAVI`** and **`TES4`** | **`qcKeep`** | Always `ctOnlyOne` (`wbConflict.pas:1270-1314`). |
| **New records (`ctOnlyOne`)** or **non-`NAVM` `ctConflictBenign`** | **`qcKeep`** | Does not satisfy `wbCleanDecide` predicate. |

*(Note: `TwbFile.RemoveIdenticalDeltaFast` at `Core/wbImplementation.pas:11481` is used exclusively by Delta Patch creation `wbConflictMakeDeltaPatch` at `Core/wbConflict.pas:1857`, **never** by QAC.)*

---

## 3. UDR, Deleted Navmesh Handling & Implicit QAC Fixups

### 3.1 Candidate Classification (`TwbMainRecord.UndeleteDecision`)

Implemented at `TES5Edit/Core/wbImplementation.pas:21151-21187`, called in bottom-up order by `TfrmMain.mniNavUndeleteAndDisableReferencesClick` (`xeMainForm.pas:10480-10524`) and `TwbQuickClean.Undelete` (`wbConflict.pas:2026-2059`):

1. **Editability & Deleted gate (`wbImplementation.pas:21155-21156`)**: Must satisfy `GetIsEditable and GetIsDeleted` (bit 5, `0x00000020`); otherwise `uoNotCandidate`.
2. **Exact 12-signature whitelist (`wbImplementation.pas:21158-21173`)**:
   - `REFR`, `PGRE`, `PMIS`, `ACHR`, `ACRE`, `NAVM`, `PARW`, `PBAR`, `PBEA`, `PCON`, `PFLA`, `PHZD`.
   - Any other deleted record signature (e.g., `STAT`, `NPC_`, `CELL`, `LAND`, `INFO`, `QUST`) returns `uoNotCandidate` — neither modified nor warned.
3. **Decision branches (`wbImplementation.pas:21175-21186`)**:
   - `lSignature = 'NAVM'` → **`uoSkipNavMesh`**: **never modified**; increments `DeletedNAVM` (`DirtyInfo.NAV`), logs `'Skipping: ' + Name` and `'<Warning: Plugin contains N deleted NavMeshes which can not be undeleted>'`.
   - `GetIsInjected or IsEmbeddedReference or (not Assigned(GetMasterOrSelf.BaseRecord))` → **`uoSkipOther`**: **never modified** (avoids crashes from injected or dangling-base deleted refs); increments `NotDeletedCount`, logs `'Skipping: ' + Name` and `'<Warning: Plugin contains N deleted references which can not be undeleted>'`.
   - `GameDefObj.IsFalloutNV and (lBaseRecord.Signature = 'TREE') and lBaseRecord.Flags.HasLODtree` → `uoSkipOther` (FNV only).
   - Otherwise → **`uoUndelete`**: logs `'Undeleting: ' + Name`, calls `MainRecord.UndeleteAndDisable`, increments `UndeletedCount` (`DirtyInfo.UDR`).

### 3.2 Exact Field & Flag Mutations (`TwbMainRecord.UndeleteAndDisable`)

Implemented line-by-line at `TES5Edit/Core/wbImplementation.pas:21189-21243`:

1. **Restore from Winning Master (`SetIsDeleted(True); SetIsDeleted(False);`, `wbImplementation.pas:21202-21203` → `22697-22781`)**:
   - `SetIsDeleted(True)` is a no-op when already deleted (`aValue <> GetIsDeleted` is `False`).
   - `SetIsDeleted(False)`:
     - Releases all subrecords currently on the deleted record, marks `Modified`, clears the `Deleted` flag (`0x00000020`), and rebuilds the header struct + default new-record members.
     - Walks `Master.Overrides` **backwards** from `Pred(SelfIndex)` down to `0`, picking the **first override** that is `not (IsDeleted or IsPartialForm)` **and** belongs to one of `_File.Masters[j, True]` (the target Plugin's declared Masters), calling `Self.Assign(wbAssignThis, MainRecord, False)` (`wbImplementation.pas:22760-22769`).
     - If no qualifying Master override exists, falls back to `Master` itself (`not (Master.IsDeleted or Master.IsPartialForm)`, `wbImplementation.pas:22771-22772`).
     - `AssignInternal(wbAssignThis, ...)` (`wbImplementation.pas:16000-16069`) copies header `Flags` and `Form Version` (resetting `VCS1`/`VCS2` to defaults), copies all subrecords except those marked `dfNoCopyAsOverride`, remaps FormIDs into the target Plugin's master table, and calls `UpdateCellChildGroup(True)`.
2. **Persistence Flag NOT Altered (`wbImplementation.pas:21206-21212`)**: Historical code that forced `ACHR`/`ACRE` to `IsPersistent := True` is **commented out** — persistence stays as restored from the winning Master.
3. **Z-Coordinate Repositioning (`wbImplementation.pas:21215-21219`)**:
   - **Only when `not GetIsPersistent`** (bit 10, `0x00000400` is clear — **persistent references keep their Master Z-coordinate**!):
   - If `Settings.UDRSetZ` (default `True` for SSE & FO4, `wbInterface.pas:7780`; `False` only for FO3/FNV) and `GetPosition(Position)` succeeds: sets `Position.z := Settings.UDRSetZValue` (default **`-30000.0`**, `wbInterface.pas:7781`) via `SetPosition(Position)` (`DATA\Position\Z`).
4. **Subrecord Removals (`wbImplementation.pas:21220-21221`)**:
   - `RemoveElement('Enable Parent')` — removes any `XESP` restored from the Master.
   - `RemoveElement('XTEL')` — removes teleport door link (`XTEL`) so disabled doors cannot serve as teleport destinations.
   - **All other subrecords** restored from the Master (`NAME`, `DATA`, `XLKR` linked refs, `XAPR` activate parents, `XLOC`, `XOWN`, `XPRM`, `XSCL`, `XESP` aside, etc.) are **preserved**.
5. **Initially Disabled Flag (`wbImplementation.pas:21222`, `22841-22849`)**:
   - `SetIsInitiallyDisabled(True)` — sets bit 11 (`0x00000800`).
6. **Enable Parent (`XESP`) Injection (`wbImplementation.pas:21223-21226`)**:
   - If `Settings.UDRSetXESP` (default **`True`**, `wbInterface.pas:7779`): adds `XESP` (`wbDefinitionsTES5.pas:3064-3071`, `wbDefinitionsFO4.pas:4266-4273`) with:
     - `Reference` = `$00000014` (`PlayerRef`).
     - `Flags` (`Elements[1]`, `itU8`) = `1` (bit 0 = `Set Enable State to Opposite of Parent`; bit 1 `Pop In` = `0`).
     - `Unused` = 3 zero bytes.
7. **Optional Scale (`XSCL`) (`wbImplementation.pas:21228-21234`)**:
   - If `Settings.UDRSetScale` (default **`False`**; INI-configurable via `Options\UDRSetScale` / `UDRSetScaleValue`, `xeMainForm.pas:4886-4887`): sets or adds `XSCL` to `UDRSetScaleValue`.
8. **Optional MSTT Swap (`wbImplementation.pas:21236-21242`)**: Guarded by `GameDefObj.IsFallout3` — **never executes for SSE or FO4**.

### 3.3 Additional Steps, Checks & Implicit Fixups During QAC

- **Explicitly NOT run by QAC**:
  - **Clean Masters** (`mniNavCleanMasters` / `SortAndCleanMasters`): **never** invoked during QAC; unused `MAST` entries remain in `TES4`.
  - **Sort Masters**: **never** invoked during QAC.
  - **Check for Errors** (`mniNavCheckForErrors`): **never** invoked during QAC.
  - **Make Partial Forms**: **disabled** by default (`AllowMakePartial = False`), unless `-IKnowWhatImDoing -AllowMakePartial` is explicitly supplied (`xeInit.pas:856-857`).
- **Implicit load-time & save-time fixups triggered by QAC** (because QAC forces `AllowInternalEdit := True`, `WriteOffsetData := True`, `FillPNAM := True` [SSE], and default `CleanLargeReferences := True`, `ClampFormID := True`, `MasterUpdateFixPersistence := True`):
  - **File scan (`TwbFile.Scan`, `wbImplementation.pas:12264-12325`)**: automatically removes empty top-level `GRUP`s and merges duplicate top-level `GRUP`s.
  - **`AfterLoad` internal-edit hooks** (executed when records are decoded during `Filter`):
    - `wbLargeRefsAfterLoad` & `wbLargeRefsRNAMAfterLoad` (`wbDefinitionsCommon.pas:950-1051`, SSE): strips out-of-cell and duplicate `REFR` entries from `WRLD\RNAM` and removes empty `RNAM` blocks.
    - `wbNAVINavmeshInfosAfterLoad` (`wbDefinitionsCommon.pas:1071-1107`, SSE & FO4): deletes `NVMI` entries in `NAVI` whose `Navmesh` FormID does not resolve to a `NAVM`.
    - `wbCELLAfterLoad` (`wbDefinitionsTES5.pas:1702-1742`, **SSE only**): expands 1-byte `DATA` flags to 2 bytes, adds `'Default'` `XCLW` to exterior cells with `Has Water`, normalizes `'Min'` `XCLW` to `0.0`.
    - `wbREFRAfterLoad` (`wbDefinitionsTES5.pas:1589-1608`, `wbDefinitionsFO4.pas:2022-2039`): normalizes `XLOC\Level = 0` → `1` (SSE also removes `XPTL`).
    - `wbWEAPAfterLoad` (`wbDefinitionsTES5.pas:1615-1649`, `wbDefinitionsFO4.pas:2041-2074`): clears CK's random IronSights flag bits (`DNAM\Flags` `$0040`, `DNAM\Flags2` `$0100`).
    - `wbWorldAfterLoad` (`wbDefinitionsCommon.pas:1312-1343`): logs warning if `NAM0`/`NAM9` Worldspace Bounds exceed `±256`.
    - Additional minor fixups: `wbEFITAfterLoad`, `wbPACKDateAfterLoad`, `wbPACKDataBoolAfterLoad`, `wbPERKNumRanksAfterLoad`, `wbMESGAfterLoad`, `wbRPLDAfterLoad`, `wbARMOAfterLoad`/`wbARMAAfterLoad`, `wbLLEAfterLoad` (FO4 FormVersion `< 69`), `wbNPCAfterLoad` (FO4).
  - **Save-time `PrepareSave` updates** (see §5.3).

---

## 4. Skyrim SE/AE (`gmSSE`) vs. Fallout 4 (`gmFO4`) Divergences

Every QAC-relevant game-specific branch between `gmSSE` and `gmFO4` in `TES5Edit`:

| Aspect | Skyrim SE / AE (`gmSSE`) | Fallout 4 (`gmFO4`) | Primary Source Citation |
| --- | --- | --- | --- |
| **Game Master & Hardcoded Exe** | `Skyrim.esm`, `SkyrimSE.exe` | `Fallout4.esm`, `Fallout4.exe` | `wbInterface.pas:643-644` |
| **Official DLCs & CC List** | `Update.esm` (special-cased before DLCs) + 3 DLCs (`Dawnguard`, `HearthFires`, `Dragonborn`) + `Skyrim.ccc` | 7 DLCs (`DLCRobot`, `DLCworkshop01..03`, `DLCCoast`, `DLCNukaWorld`, `DLCUltraHighResolution`) + `Fallout4.ccc` | `wbLoadOrder.pas:334-356`, `wbDefinitionsTES5.pas:10915-10923`, `wbDefinitionsFO4.pas:13288-13294` |
| **Default `HEDR\Version` & ESL Extended FormID Threshold** | `gdHEDRVersion = 1.71` (vs `1.70` LE/VR); `gdHEDRNextObjectID = $800`; `gdHardcodedRangeMinVersion = 1.709` (`0x000..0xFFF` light range when `Version >= 1.709` & masters > 0); `gdDefaultFormVersion = 44` | `gdHEDRVersion = 1.0` (vs `0.95` pre-NG/FO4VR); `gdHEDRNextObjectID = 1`; `gdHardcodedRangeMinVersion = 1.0` (`0x001..0xFFF` light range when `Version >= 1.0` & masters > 0); `gdDefaultFormVersion = 131` | `wbDefinitionsTES5.pas:10924-10937`, `wbDefinitionsFO4.pas:13295-13307`, `wbImplementation.pas:9660-9680` |
| **Parented `GRUP` Types (`gcVWDAsQuestChildren`)** | `[1, 6, 7]` (`WRLD`, `CELL`, `DIAL`). `DLBR`/`DIAL`/`SCEN` are top-level groups. | `[1, 6, 7, 10]` — GroupType `10` is **Quest Children** (`QUST` → `DLBR`, `DIAL`, `SCEN`). An ITM `QUST` with live children cannot be deleted unless converted to Partial Form. | `wbInterface.pas:6869-6870`, `wbConflict.pas:1587-1592`, `xeMainForm.pas:4379-4381` |
| **`INFO` Sorting & `FillPNAM` (`gcCanSortINFO`)** | **Enabled**: `SortINFO := True` (default) and QAC forces `FillPNAM := True`; missing `PNAM`s are populated on load/sort. | **Disabled**: FO4 `INFO` records are not linked-listed via `PNAM`; `SortINFO` & `FillPNAM` do not run. | `wbInterface.pas:6873-6874`, `xeInit.pas:817, 927-928`, `wbImplementation.pas:28248-28367` |
| **`ONAM` Rebuild & `MasterUpdateFixPersistence` on Save** | `AlwaysSaveOnam = False` by default → `ONAM` rebuilt (and `MasterUpdateFixPersistence` runs) **only** for `.esm`/`.esl`/ESM-flagged Plugins; `.esp` has `ONAM` stripped. | `AlwaysSaveOnam := True; AlwaysSaveOnamForce := True` → `ONAM` rebuilt (and `MasterUpdateFixPersistence` runs) on **every** saved Plugin, including `.esp`! | `wbInterface.pas:7832-7845`, `wbImplementation.pas:11293-11377` |
| **Partial Forms (`AllowMakePartial` opt-in)** | 3 eligible record types: `CELL`, `DIAL`, `WRLD`. Interior `CELL`s from any master may become partial; temporary exterior `CELL`s refused. | 5 eligible record types: `CELL`, `DIAL`, `LCTN`, `QUST`, `WRLD`. Additionally enforces `gcPartialCellsFromGameMasterOnly` — **interior `CELL`s may only become partial if defined in `Fallout4.esm`**! | `wbInterface.pas:6837-6838`, `wbImplementation.pas:18347-18372`, `wbDefinitionsTES5.pas:4289, 4666, 10655`, `wbDefinitionsFO4.pas:5893, 6247, 7979, 10623, 13049` |
| **Precombines & Previs (`CELL` & `REFR`)** | Not applicable. | `CELL` defines `VISI` (2-byte timestamp), `RVIS`, `PCMB` (2-byte timestamp), `CNAM`, `ZNAM`, `XPRI` (`wbArrayS`), `XCRI` (sorted `Meshes` & `References`). **All have `cpNormal`**. `wbTimeStampToString` only formats `ctToStr` (display), NOT `ctToSortKey`, so timestamps compare as exact 2-byte arrays. **QAC has zero special precombine/previs skips or warnings** (`HasPrecombinedMesh` is only used in display info and manual filter, disabled in QAC). | `wbDefinitionsFO4.pas:5924-5926, 5974-5975, 6023-6034`, `wbInterface.pas:28981-29006`, `wbImplementation.pas:19508-19643`, `xeMainForm.pas:12802` |
| **Large References (`gcLargeReferenceLOD`)** | `WRLD\RNAM` is `cpIgnore` + `wbNeverShow`; cleaned on load via `wbLargeRefsAfterLoad` / `wbLargeRefsRNAMAfterLoad` (`CleanLargeReferences = True`). | Not present (`gcLargeReferenceLOD` unset). | `wbInterface.pas:6785-6786, 7787`, `wbDefinitionsCommon.pas:950-1051, 10074-10102` |
| **Worldspace `MHDT` Override Copying** | `dfNoCopyAsOverride` set (`not IsFallout4`). | `dfNoCopyAsOverride` **not** set (copied on override). | `wbDefinitionsCommon.pas:10244` |
| **`NAVM` `NVNM` & `MNAM`** | `Edge Links` array has default `cpNormal` with child fields using `wbNAVMEdgeLinksGetCP` (`cpIgnore` in QAC). No `MNAM`. | `Edge Links` array AND struct explicitly `cpIgnore` + field callback `wbNAVMEdgeLinksGetCP`. Adds sorted `MNAM` (`PreCut Map Entries`, `cpNormal`). | `wbDefinitionsTES5.pas:5511-5582`, `wbDefinitionsFO4.pas:4340-4347, 7148-7174` |
| **Record `AfterLoad` Differences** | `wbCELLAfterLoad` attached to `CELL`; `wbREFRAfterLoad` removes `XPTL`; `wbRACEAfterLoad` (`BODT`→`BOD2`). | `wbCELLAfterLoad` **not attached** to `CELL`; `wbREFRAfterLoad` does not remove `XPTL`; adds `wbLLEAfterLoad` (FormVersion `< 69`) & `wbNPCAfterLoad`. | `wbDefinitionsTES5.pas:1604, 4393`, `wbDefinitionsFO4.pas:2022-2039, 6035-6036, 9944, 10426` |
| **Localization & Archives** | `.bsa`, `Language = 'English'`, INI keys `sResourceArchiveList` + `sResourceArchiveList2`, supports plugin private `.ini` (`gcArchivePrivateIni`). | `.ba2`, `Language = 'En'`, INI keys `sResourceIndexFileList` + `sResourceStartUpArchiveList` + `sResourceArchiveList` + `sResourceArchiveList2`, no private `.ini`. | `wbInterface.pas:690-691, 6799-6800, 7793-7796`, `wbImplementation.pas:33396-33409, 33466-33480` |

---

## 5. Backup, Saving, Save-Time Updates & Reporting

### 5.1 Backup Directory, Staging Files & Naming Conventions

- **Default Backup Path (`xeInit.pas:461-464`, `wbInterface.pas:8045-8060`)**:
  - `DataPath + AppName + 'Edit Backups\'` → `Data\SSEEdit Backups\` (SSE) or `Data\FO4Edit Backups\` (FO4).
  - Overridable via `-B:<path>`. If creating the directory fails (`ForceDirectories`), silently falls back to `DataPath`.
  - Controlled by `DontBackup` (INI `[frmMain] DontBackup`, default `False` — backups **enabled** by default; `xeMainForm.pas:14563, 14571`).
- **Staging `.save` File (`xeMainForm.pas:14587`, `TwbLoadingGameContext.WriteSave`, `Core/wbImplementation.pas:33529-33597`)**:
  - Written into **`Settings.DataPath`** (not `Settings.OutputPath`!) as:
    `<TargetName>.save.<yyyy_mm_dd_hh_nn_ss>` (with `_1`, `_2`, ... appended if already exists).
- **Backup File (`TwbLoadingGameContext.RenameSaved`, `Core/wbImplementation.pas:33795-33869`)**:
  - Before moving the staged `.save` file into place, the existing `<DataPath>\<TargetName>` is moved (`RenameFile`) to:
    `<BackupPath>\<TargetName>.backup.<yyyy_mm_dd_hh_nn_ss>` (with `_1`..`_999` suffix on same-second collision).
  - If installing the staged `.save` fails, `RenameSaved` attempts to restore the backup back to `<TargetName>` (`wbImplementation.pas:33854-33860`).
  - `RestoreSavedTime` (`wbImplementation.pas:33779-33793`) preserves mtime only for timestamp-ordered games — it exits immediately for SSE and FO4 (`gcOrderFromPluginsTxt in Capabilities`).
- **Memory-Mapped Deferred Rename vs. Direct Save (`wbImplementation.pas:8346-8363, 33564-33565, 33659-33770`)**:
  - By default (`AllowDirectSave = False`, or always for official/CC modules), loaded Plugins are memory-mapped (`fsMemoryMapped`), so `CommitSave` queues the rename in `gcRenameQueue` and executes `RenamePendingSaves` on shutdown (`xeMainForm.pas:1710-1748`) after closing all file handles.
  - **Multi-pass backup consequence**: If both Pass 1 and Pass 2 write changes, `RenamePendingSaves` installs Pass 1's `.save` first (moving the **original pre-clean Plugin** to `.backup.<ts>`), then installs Pass 2's `.save` (moving Pass 1's intermediate file to `.backup.<ts>_1`).

### 5.2 When QAC Saves vs. Skips Saving

Two independent zero-change guards exist:

1. **`esUnsaved` Gate (`TfrmMain.SaveChanged`, `xeMainForm.pas:14536-14542, 14635-14638`)**: Only Plugins with `esUnsaved in ElementStates` are listed for saving. If Pass 1 made zero changes, `SaveChanged(True)` returns `srNothingToDo`, writes nothing, creates no backup, and skips Pass 2 and Pass 3.
2. **Byte-Identical CRC32 Gate (`TwbLoadingGameContext.WriteSave`, `Core/wbImplementation.pas:33556-33583`)**: Even if `esUnsaved` was set (e.g., an internal edit or reverted modification), `WriteSave` computes `flWrittenCRC32` of the serialized stream and compares it to the Plugin's original `lCRC` and the current target's CRC32 (`TargetHoldsWritten`). If identical, xEdit **deletes the `.save.*` file**, skips backup and commit, and logs `'File has not changed, removing: ' + SaveName`.
3. **Failed Save Handling (`xeMainForm.pas:15886-15893, 19652-19655, 19676-19679`)**: If `SaveChanged(True)` returns `srAbort` or `srError`, `EndQuickCleanAfterFailedSave` sets `UnattendedSaveFailed := True`, `CheckResult := 1`, and triggers `tmrShutdown` when `xeAutoExit` is set.

### 5.3 Save-Time Header & Record Updates (`TwbFile.PrepareSave`)

Executed on every save (`Core/wbImplementation.pas:11133-11474`):
1. Enforces `.esm` → `IsESM := True`; `.esl` → `IsESM := True`, `IsLight := True` (`11183-11190`).
2. Rebuilds `WRLD\OFST` (`PrepareOffsetData`, since QAC sets `WriteOffsetData := True`) on modified worldspaces/children (`11244-11252`).
3. Sorts top-level `GRUP`s into canonical `GroupOrder` (`11255-11256`).
4. Updates `TES4\HEDR\Number of Records` to `Pred(GetCountedRecordCount)` (`11262`) and `TES4\INCC` to the count of top-level interior `CELL` records (`11266-11281`).
5. Strips all `TES4\ONAM` entries and rebuilds them (for all FO4 plugins; for ESM/ESL only in SSE) over overridden non-persistent records of signatures `NAVM, LAND, REFR, PGRE, PMIS, ACHR, ACRE, PARW, PBEA, PFLA, PCON, PBAR, PHZD, SCEN, DLBR, DIAL, INFO` (excluding `CELL` itself), while running `MasterUpdateFixPersistence` (`True` by default) to set the `Persistent` flag on any override whose master/earlier override is persistent (`11286-11393`).
6. Runs `ClampFormID` (`True` by default, `11396-11408`) to clamp out-of-range master indices down to `MasterFiles.ElementCount`.
7. Validates Light (`0x000..0xFFF`) FormID bounds (`11434-11444`).
8. **Does NOT** strip unused `MAST` master entries or alter `HEDR\Version`.

### 5.4 Exact Log Output & LOOT Summary Counts

Key messages emitted to the log (`<AppName>Edit_log.txt` and optional `-R:<LogFile>`, `xeInit.pas:1237-1270`):

- **Filter (`TwbQuickClean.Filter` / `xeMainForm.pas:12658-12663`, `wbConflict.pas:1985-2012`)**:
  - `Done: Applying Filter, [Pass 1] Processed Records: <N>, [Pass 2] Processed Records: <M>, Remaining unfiltered nodes: <K>, Elapsed Time: <HH:MM:SS>`
- **UDR (`xeMainForm.pas:10499-10537`, `wbConflict.pas:2044-2089`)**:
  - Per record: `Undeleting: <Name>` or `Skipping: <Name>`
  - Summary: `[Undeleting and Disabling References done]  Processed Records: <N>, Undeleted Records: <U>, Elapsed Time: <HH:MM:SS>`
  - Deleted navmeshes (`DeletedNAVM > 0`): `<Warning: Plugin contains <D> deleted NavMeshes which can not be undeleted>`
  - Un-undeletable refs (`NotDeletedCount > 0`): `<Warning: Plugin contains <X> deleted references which can not be undeleted>`
- **ITM (`xeMainForm.pas:10738-10776`, `wbConflict.pas:2129-2171`)**:
  - Per element: `Removing: <Name>`, `Can't remove: <Name>`, or `Making Partial Form: <Name>`
  - Summary: `[Removing "Identical to Master" records done]  Processed Records: <N>, Removed Records: <R>, Elapsed Time: <HH:MM:SS>` *(note: `Processed Records` counts all visited tree nodes including groups; `Removed Records` counts only `IwbMainRecord` removals/partial conversions)*.
- **Saving (`wbImplementation.pas:33561, 33577, 33688, 33834, 33851`, `xeMainForm.pas:14636`)**:
  - `Saving: <SaveName>` → `Done saving.` (or `File has not changed, removing: <SaveName>`)
  - On rename: `Renaming "<DataPath><TargetName>" to "<BackupPath><TargetName>.backup.<ts>".` and `Renaming "<DataPath><SaveName>" to "<DataPath><TargetName>".`
- **LOOT Masterlist Dirty Info (`TwbDirtyInfo.LOOTEntry` & `wbReportDirtyInfos`, `Core/wbConflict.pas:1874-1946`)**:
  - Keyed by `(Plugin, CRC32)` (`wbDirtyInfoFor`, `wbConflict.pas:1915-1924`). Because Pass 1 updates `aFile.SetCRC32(lWritten)` upon saving (`wbImplementation.pas:33582`), Pass 2 records a second entry under the cleaned CRC32, producing both a `dirty:` block (pre-clean CRC32) and a `clean:` block (post-clean CRC32):
  ```yaml
  LOOT Masterlist Entries

    - name: 'Example.esp'
      dirty:
        - <<: *quickClean          # or *reqManualFix if NAV <> 0
          crc: 0xDEADBEEF
          util: '[SSEEdit v4.1.5s](https://www.nexusmods.com/skyrimspecialedition/mods/164)'
          itm: 12                  # omitted if 0
          udr: 3                   # omitted if 0
          nav: 1                   # omitted if 0
      clean:
        - crc: 0x12345678
          util: 'SSEEdit v4.1.5s'
  ```
- **Completion (`xeMainForm.pas:19704`)**: `Quick Clean mode finished.`
