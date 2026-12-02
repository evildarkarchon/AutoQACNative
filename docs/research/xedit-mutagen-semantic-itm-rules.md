# xEdit-to-Mutagen Semantic ITM Rule Catalog — Skyrim SE/AE & Fallout 4

**Wayfinder Ticket**: [Extract xEdit-to-Mutagen semantic ITM rule catalog for Skyrim SE/AE and Fallout 4](https://github.com/evildarkarchon/AutoQACNative/issues/18)  
**Target Registries**: `SkyrimSemanticRules` (`AutoQACNative.Games.Skyrim`) and `Fallout4SemanticRules` (`AutoQACNative.Games.Fallout4`) per [Design surgical binary-patch writer and hybrid semantic ITM comparator](https://github.com/evildarkarchon/AutoQACNative/issues/13) and [ADR-0005](https://github.com/evildarkarchon/AutoQACNative/blob/main/docs/adr/0005-compiled-semantic-itm-comparator.md)  
**Primary Sources (Read-Only Submodules)**:
- `TES5Edit/` commit `0df45f4654260c90dd324e23cc3ceac07fd6d3a1` (`Core/wbInterface.pas`, `Core/wbConflict.pas`, `Core/wbImplementation.pas`, `Core/wbDefinitionsCommon.pas`, `Core/wbDefinitionsTES5.pas`, `Core/wbDefinitionsFO4.pas`)
- `Mutagen/` version `0.54.4`, commit `0188012c607ce8bb283d2704400d37737f089134` (`Mutagen.Bethesda.Skyrim` — 149 XML Loqui schemas / 913 `I*Getter` interfaces; `Mutagen.Bethesda.Fallout4` — 160 XML Loqui schemas / `I*Getter` interfaces)

---

## Executive Summary & Cross-Game Matrix

This catalog provides the complete, mechanically verified, primary-source mapping from TES5Edit **Quick Auto Clean (QAC)** semantic comparison rules (`wbSimpleRecords = False`, `wbHideUnused = True`, `wbResolveAlias = True`, `DecodeTextureHashes = True`, `HideLargeSubrecords = True`) to `Mutagen.Bethesda.Skyrim` and `Mutagen.Bethesda.Fallout4` read-only getter interfaces (`I*Getter`).

### Cross-Game Audit Counts

| Audit Dimension | Skyrim SE/AE (`gmSSE`) | Fallout 4 (`gmFO4`) | Key Cross-Game Divergence |
|---|---|---|---|
| **xEdit Record Signatures / Mutagen Models** | `134` / `128` (`6` missing: `CLDC`, `PLYR`, `PWAT`, `RGDL`, `SCOL`, `SCPT`) | `147` / `144` (`3` missing: `EYES`, `LVSP`, `PLYR`; `DUAL` empty stub) | Missing records fail-safe to non-ITM with warning (`RecordLocator` sees them). |
| **Active Sorted Containers (`wbArrayS`/`wbRArrayS`)** | **`105`** (`50 wbArrayS` + `55 wbRArrayS`, `0 wbRStructsSK`) | **`118`** (`wbArrayS` + `wbRArrayS`, `0 wbRStructsSK`) | `FLST.LNAM` is **UNSORTED** in both (`wbFLSTLNAMIsSorted` returns `False`); `REFR.XLKR` is **UNSORTED** in both while `ACHR`/`APlacedTrap.XLKR` are sorted; FO4 `KSSM.KNAM` & `OBTS.Keywords` are **UNSORTED** despite implementing `IKeywordedGetter<IKeywordGetter>`. |
| **Angle Floats (`wbFloatAngle`)** | `6` common defs (covering `REFR`/`ACHR`/`APlacedTrap` `DATA`, `REFR.XTEL`, `REFR`/`ACHR.XRGD`, `SCOL`) | `46` defs/helpers (`17` pre-degreed by Mutagen `isRotation="true"` without `[0,360)` wrap, `7` `P3Float` raw radians) | FO4 adds 29 game-specific `wbFloatAngle`s (`MOVT`, `BPTD`, `FURN`, `RACE`, `REFR`, `TRNS`, `LSCR`, `ARMO`, etc.); SSE `MOVT` uses `wbFloat(..., 180/pi, 2|4)` without wrap. |
| **Scaled / Clamped / Color / Rounded Floats** | `wbXSCL` `[0,10]`, `LIGH` `FOV`/`FadeValue`/`FlickerPeriod`, `MOVT` (2/4 digits), `XRDS` (2 digits), `wbFloatColors`/`RGBA` (`[0,255]` 0-digit), `XPRM.Bounds` (`*2` pre-scaled), `WRLD.NAM0`/`NAM9` (`/4096` pre-scaled), `SMQN.RNAM` (`/24` pre-scaled), `WRLD.ONAM` (`*0.01` raw), `XOCP`/`XPTL` (`*2` raw) | `50` defs (same pre-scaled `XPRM.Bounds`, `WRLD.NAM0`/`NAM9`, `SMQN.RNAM`; raw `MOVT`, `XOCP`/`XPTL`, `WRLD.ONAM`, `XRDS` 2 digits) | Mutagen `IBinaryStreamExt.GetColorByte` checks `f >= 255` instead of `f >= 1.0f`, wrapping `(1.0f, 255.0f)` mod 256; SSE `IPlacedPrimitiveGetter.Unknown` is actually live `wbFloatRGBA` Alpha! |
| **`wbByteColors` Alpha-Byte Padding Trap** | **`37`** `<Color binaryType="Alpha">` + **`2`** `<ByteArray>` (`39` total; ONLY **`6`** live `wbByteRGBA`) | **`43`** `<Color binaryType="Alpha">` + **`3`** `<ByteArray>` (`46` total; ONLY **`5`** live `wbByteRGBA`; `LGTM.Unused` fully ignored via `ndUnused`) | Comparing `Color.A` on `wbByteColors` properties causes false non-ITM whenever unused byte 3 differs (`0x00` vs `0xFF`). |
| **Mutagen Suspect Property Reverse Audit** | **`1,570`** (+2 `Fluff`) exhaustively classified (incl. `IWeaponGetter.Unused` = LIVE `WEAP.NNAM` string; `IPerkQuestEffectGetter.Unknown[0]` = LIVE `Quest Stage` high byte!) | **`209`** exhaustively classified (**`76`** ignore incl. `22` exact `'Unused'` `ndUnused`, **`6`** conditional, **`52`** metadata, **`75`** LIVE; plus 3 non-suspect-named literal `'Unused'`: `INpcGetter.NAM7`, `IWaterGetter.DATA`/`GNAM`) | **NEVER auto-ignore `Unknown*` or `Unused*` by name!** Both games contain live gameplay fields named `Unused` (e.g. SSE `IWeaponGetter.Unused`) and ignored padding fields with non-obvious names (e.g. FO4 `IFurnitureGetter.UsesSkill`, `INpcGetter.NAM7`). |
| **`dfZeroSortKey` Fields** | **`9`** (`CTDA` VATS unused params & `None`) | **`2`** (`CTDA` `None` & `RACE` unused) | Ignored/zero-normalized in comparator. |
| **`cpNormalIgnoreEmpty`** | **`2`** (`DOBJ.DNAM` `Use`/`Object ID`) | **`2`** (`DOBJ.DNAM`, `NPC_.TPLT`) | Omission in override is `ctIgnored`; addition in override prevents ITM. |
| **`PartialForm` (`0x4000`)** | `3` types (`CELL` interior/persistent only, `DIAL`, `WRLD`); **0** XMLs set `partialForm="true"` | `5` types (`CELL` `gcPartialCellsFromGameMasterOnly`, `DIAL`, `LCTN`, `QUST`, `WRLD`); only `LCTN`/`QUST` set `partialForm="true"` | Comparator MUST inspect `(MajorRecordFlagsRaw & 0x4000) != 0` directly on eligible signatures. |
| **`cpBenignIfAdded`** | **`10`** placed ref types (`REFR`, `ACHR`, 8 `APlacedTrap` — ALL `XLRL`) | **`10`** placed ref types (`REFR`, `ACHR`, 8 `APlacedTrap` — ALL `XLRL`) | Forces `SameAsFirst := True` -> `ctIdenticalToMaster` -> **REMOVED AS ITM** when added in override. |
| **`cpBenign` on `NAVM`** | **`0`** active fields in QAC (`NVNM.EdgeLinks` is `cpIgnore` when `SimpleRecords = False`) | **`0`** active fields in QAC (`NVNM.EdgeLinks` is `cpIgnore`; `MNAM` is `cpNormal` sorted) | Neither SSE nor FO4 `NAVM` has active `cpBenign` fields in QAC; **do NOT ignore `cpBenign` fields** on other record types (`OBND`, `LCTN`, `LAND.VNML`, `WRLD.MHDT`, etc.). |
| **String Exceptions (vs ADR-0005 Defaults)** | `0` case-sensitive plain `string`s beyond `EDID`; `2` case-insensitive `EDID`s (`GMST`, `FLST`); **`15`** `ITranslatedStringGetter` exceptions (`13` `wbLString` + buggy `QUST.NNAM` + buggy `SNDR.FNAM`); **`3`** `dfStringTrim` (`DIAL.FULL`, `INFO.NAM1`, `INFO.RNAM`); **`48`** `IAssetLinkGetter`s (compare `.GivenPath` case-insensitively) | `1` case-sensitive plain `string` beyond `EDID` (`IActionRecordGetter.Name`); `2` case-insensitive `EDID`s (`GMST`, `FLST`); **`12`** case-insensitive `ITranslatedStringGetter`s (`11` `wbLString` + buggy `QUST.NNAM`); **`3`** `dfStringTrim` (`DIAL.FULL`, `INFO.NAM1`, `INFO.RNAM`); `0` `IAssetLinkGetter`s | Notice SSE vs FO4 casing split: `ACTI`/`FLOR` `RNAM`/`ATTX`, `BOOK.CNAM`, `MESG.ITXT`, and `NPC_.SHRT` are **case-insensitive (`wbLString`) in SSE** but **case-sensitive (`wbLStringKC`) in FO4**! |
| **Lossy `wbDiv`/`wbDivF` Fields** | **`2`** (`INFO.ENAM.ResetHours`, `NPC_.ACBS.LevelMult` — round to 2 decimals!) | **`2`** (`INFO.ENAM.ResetHours`, `NPC_.ACBS.LevelMult` — round to 2 decimals!) | `TwbDivDef`/`TwbDivFDef.ToSortKey` round-trips through `ToEditValue`/`FromEditValue`, quantizing distinct raw `uint16`s. |
| **`<ByteArray>`s Holding Unremapped `FormID`s** | **`4`** (`NAVI.NVSI` sorted, `REFR.XORD`, `PACK.TPIC`, `WATR.GNAM`) | **`5`** (`NAVI.NVSI` sorted, `REFR.XORD`, `RFGP.PNAM`, `SCEN.STSC`, `PACK.TPIC`) | Raw byte comparison FAILS whenever plugin master indices differ; MUST decode & remap via `MasterReferences`! |
| **Confirmed Mutagen `0.54.4` Bugs Affecting Equality** | **`12`** (incl. `PerkQuestEffect.Stage`/`Unknown`, `EnableParentReference.Grid`, `WEAP.NNAM`, `SNDR.FNAM`, `QUST.NNAM`, `WTHR.CloudTextures` 29 vs 32, `CLMT.GetTime`, `NAVM` `P3Int16`) | **`15`** (incl. `ObjectTemplate.cs:91` `Slice(12,4).ToString()`, `BendableSpline.xml:11` 16-byte `AlphaFloat` offset shift, `Scene.xml:41-42` swapped widths, `Location.xml:66` `Grid`, `AACT.FULL`/`QUST.NNAM`, `NAVM` `P3Int16`) | Each requires an explicit override or custom slice decoder in `*SemanticRules`. |

### Top 12 Parity Landmines Surfaced by This Audit

1. **Exact `'Unused'` Name Rule (`ndUnused = True`) vs Non-Propagating Constructor `cpIgnore`** (`wbInterface.pas:13680-13696, 18329-18346`; `wbConflict.pas:751-754, 1184-1186`): Any definition whose `aName` is exact `'Unused'` — including `IMAD` `wbTimeInterpolatorsMultAdd(..., 'Unused')` (`Common:9613-9632`), FO4 `LGTM` `wbAmbientColors('Unused')` (`FO4:8579`), `NPC_.NAM7` (`FO4:10361`), `WEAP.DNAM` `wbFloat('Unused')` (`FO4:12856`), and `WATR.DATA`/`GNAM` (`FO4:12739, 12806`) — automatically sets `ndUnused := True`, `cpIgnore`, and `DontShow = True`, hiding the element and all children! Conversely, a container named `'Data (unused)'` or `'Related Waters (Unused)'` passed `cpIgnore` in its constructor does **NOT** propagate `cpIgnore` to `cpNormal` children!
2. **Sortedness Inversions Across Shared Interfaces**:
   - `IFormListGetter.Items` (`FLST.LNAM`) is **UNSORTED** in both games (`wbFLSTLNAMIsSorted` returns `False`).
   - `IPlacedObjectGetter.LinkedReferences` (`REFR.XLKR`) is **UNSORTED** in both games, whereas `IPlacedNpcGetter.LinkedReferences` (`ACHR`) and `IAPlacedTrapGetter.LinkedReferences` ARE **SORTED**!
   - In Fallout 4, `ISoundKeywordMappingGetter.Keywords` (`KSSM.KNAM`) and `IObjectTemplateGetter<T>.Keywords` (`OBTS.Keywords`) are **UNSORTED** despite implementing `IKeywordedGetter<IKeywordGetter>`!
3. **`wbByteColors` Unused Alpha Byte (`37` SSE / `43` FO4 `Color` properties + `5` `<ByteArray>`s)**: Mutagen reads 4 bytes with `ColorBinaryType.Alpha`, exposing xEdit's `wbUnused(1)` 4th byte as `Color.A`. Only **6** SSE (`KYWD`, `LCRT`, `AACT`, `LCTN`, `CLFM`, `NPC_.TINC`) and **5** FO4 (`KYWD`, `LCRT`, `AACT`, `LCTN`, `CLFM`) `<Color binaryType="Alpha">` properties have live Alpha (`wbByteRGBA`).
4. **Unremapped `FormID`s Inside Mutagen `<ByteArray>` Properties**: `NAVI.NVSI` (also sorted!), `REFR.XORD`, `PACK.TPIC` (both games), `WATR.GNAM` (SSE), and `RFGP.PNAM` / `SCEN.STSC` (FO4) are opaque `ReadOnlyMemorySlice<byte>?` in Mutagen — raw byte equality breaks across differing `MAST` tables!
5. **`GMST`/`DFOB` `cpFormID` -> `cpBenign` Semantics (`wbImplementation.pas:29157-29162`)**: `GMST` (SSE & FO4) and `DFOB` (FO4) chain overrides by case-insensitive `EDID`, and their `Record Header\FormID` resolves to `cpBenign` (`ctConflictBenign`). Because `wbCleanDecide` removes `ctConflictBenign` **only** for `NAVM`, a `GMST`/`DFOB` override with a **different `FormID`** is **preserved (non-ITM)**, while an identical-`FormID` override with matching `EDID`/`DATA` and no conflicting intermediate `EDID` override **is removed as ITM**.
6. **`NAVM` Triangle `wbEdgeToStr` & `wbVertexToStr` Dereferencing (`Common:3759-3799, 4528-4557`)**: External triangle edges resolve through `NVNM.EdgeLinks[idx]` to `(Navmesh FormKey, Triangle)` (ignoring `EdgeLinks` array index permutations!), and triangle vertices resolve to `Vertices[(ushort)idx]` normalized coordinates (casting Mutagen's buggy signed `P3Int16` to `ushort`!).
7. **Three `dfStringTrim` Fields (Not Just Two!)**: **`DIAL.FULL`** (`IDialogTopicGetter.Name`) carries `.IncludeFlagOnValue(dfStringTrim)` in BOTH SSE and FO4, alongside `INFO.NAM1` (`IDialogResponseGetter.Text`) and `INFO.RNAM` (`IDialogResponsesGetter.Prompt`).
8. **Severe Mutagen `0.54.4` Schema/Parser Swaps**:
   - FO4 `ObjectTemplate.cs:91` (`IObjectModStringPropertyGetter<T>.Value` calls `data.Slice(12, 4).ToString()` — must decode raw `DATA` slice!).
   - FO4 `BendableSpline.xml:11` (`DefaultColor` `AlphaFloat` 16 bytes vs xEdit 12-byte `wbFloatColors` shifts `WindSensibility`/`WindFlexibility` by +4 bytes!).
   - SSE `Perk.xml:40-41` (`IPerkQuestEffectGetter.Unknown[0]` is LIVE `Quest Stage` high byte; only `Unknown[1..2]` are `wbUnused(2)`!).
   - SSE & FO4 `Location.xml:106`/`66` (`IEnableParentReferenceGetter.Grid` reads `Flags (u8) + wbUnused(3)` as `P2Int16` — compare only byte 0!).
   - SSE `SoundDescriptor.xml:12` (`SNDR.FNAM` modeled as `ITranslatedStringGetter` instead of `wbBelowVersion(35)` `uint32` flags!).
   - SSE & FO4 `Quest.xml:28` (`QUST.NNAM` modeled as `ITranslatedStringGetter` instead of plain case-insensitive `wbString`) & FO4 `ActionRecord.xml:9` (`AACT.FULL` modeled as plain `string` instead of case-sensitive `wbLStringKC`).
9. **Active `SetAfterLoad` In-Memory Normalizations**: xEdit mutates both Master and Override on load BEFORE conflict checks — critically SSE `WEAP` (`wbWEAPAfterLoad` masks random CK bits `DNAM.Flags & ~0x0040` and `DNAM.Flags2 & ~0x0100`), SSE `CELL` (`wbCELLAfterLoad` `XCLW` `Default`/`Min`), SSE `SCRL` (`Type=0`, `CastType=3`), FO4 `LVLI`/`LVLN` (`FormVersion < 69` zeroes `LVLO.ChanceNone`), FO4 `NPC_` (`wbCheckMorphKeyOrder` aligns `MSDK`/`MSDV` to Master), FO4 `PACK.PSDT.Month` (`-1` at `FormVersion >= 122`), and shared `MESG` (`MessageBox` strips `TNAM`), `NPC_.LevelMult` clamp `[0.10, 10.00]`, `PERK.NumRanks` `0 -> 1`, `REGN.RPLD` polygon winding canonicalization, and `WRLD` `wbWorldAfterSet` parent-flag pruning.
10. **Lossy `wbDiv`/`wbDivF` Quantization**: Both `INFO.ENAM.ResetHours` (`wbDivF(2730.625, 2)`) and `NPC_.ACBS.LevelMult` (`wbDiv(1000, 2)`) round-trip through 2-decimal text in `ToSortKey`, collapsing nearby `uint16` values into identical sort keys.
11. **`IConditionDataGetter.Reference` Conditional `cpIgnore` (`wbConditionReferenceDecider`)**: In BOTH games, `CTDA.Reference` is `cpIgnore` whenever `RunOnType != Condition.RunOnType.Reference` (`2`)! And in FO4, `wbConditionQuestOverlay` substitutes owning `QUST` for `FormKey.Null` on Quest conditions!
12. **Embedded GRUP Children on Container MajorRecords**: Exclude `CELL` (`Landscape`/`NavigationMeshes`/`Persistent`/`Temporary` + timestamps/group data), `WRLD` (`TopCell`/`SubCells` + timestamps/group data), `DIAL` (`Responses` + timestamp), and FO4 `QUST` (`DialogTopics`/embedded children) when comparing the container MajorRecord itself.

---

## Part A: Skyrim SE/AE (`gmSSE`) -> `Mutagen.Bethesda.Skyrim` (`SkyrimSemanticRules`)

### A.0 QAC Engine Defaults & Core xEdit Conflict Semantics (`gmSSE`)

#### 0.1 Active xEdit Configuration During Quick Auto Clean (QAC)
- `wbGameMode = gmSSE`; `wbIsSkyrim = True`; `wbIsSkyrimSE = True` (`TES5Edit/Core/wbDefinitionsTES5.pas:10665-10680`).
- `wbSimpleRecords = False` (`DefineOptions.SimpleRecords = False`): full structured subrecord decoding is active. Rules gated on `SimpleRecords` take the `False` branch.
- `wbHideUnused = True` (`TES5Edit/Core/wbInterface.pas:136`).
- `wbResolveAlias = True` (`TES5Edit/Core/wbInterface.pas:145`).
- `DefineOptions.DecodeTextureHashes = True`; `DefineOptions.HideLargeSubrecords = True`.
- `gcModelTextureFileHashList = False` for `gmSSE` (`TES5Edit/Core/wbInterface.pas:6861-6862`); `gcCommunityShaders = False` by default (`TES5Edit/Core/wbInterface.pas:6863`; optional `-cs` CLI toggle adds `CSH*` subrecords on `WTHR`).
- `wbFloatDigits = 6` (`TES5Edit/Core/wbInterface.pas:75`); `SingleResolution = 5e-7` (`TES5Edit/Core/wbInterface.pas:6636`).

#### 0.2 Fundamental Conflict Engine Mechanics Affecting ITM Parity
1. **Literal `'Unused'` Name Rule (`TwbNamedDef.Create` & `GetDontShow`)**:
   - In `TES5Edit/Core/wbInterface.pas:13680-13684`, ANY definition whose `aName` equals exact `'Unused'` (`if aName = 'Unused'`) automatically sets `ndUnused := True` and forces `cpNormal` -> `cpIgnore`.
   - `TwbNamedDef.GetDontShow` (`TES5Edit/Core/wbInterface.pas:13696`) returns `wbHideUnused and ndUnused` (`True` in QAC).
   - Because `wbConflictInitNodes` (`TES5Edit/Core/wbConflict.pas:751-754`) checks `Element.DontShow` and nulls `NodeData.Element` **before** inspecting `cnsHasChildren`, **any container (struct, array, union, or subrecord) literally named `'Unused'` is completely ignored along with all of its children**.
2. **Constructor `cpIgnore` / `cpBenign` Does NOT Propagate to Container Children**:
   - Passing `cpIgnore` (or `cpBenign`) as a constructor argument to `wbStruct(..., cpIgnore)` or `wbRArray(..., cpIgnore)` sets priority ONLY on the container def (`TES5Edit/Core/wbInterface.pas:12595-12623, 18329-18346`), NOT on child leaves. Only `.SetPriority(...)` propagates (`TES5Edit/Core/wbInterface.pas:18566-18581`).
   - Because `wbConflictLevelForChildNodeDatas` (`TES5Edit/Core/wbConflict.pas:1184-1186`) recurses into `cnsHasChildren` without short-circuiting on the parent container's `ConflictPriority`, a container named `'Data (unused)'` or `'Room Portal (unused)'` (NOT literal `'Unused'`) constructed with `cpIgnore` **still compares its `cpNormal` children as `cpNormal`!**
   - Concrete `gmSSE` instances: `IDLE.DATA` (`'Data (unused)'`, `wbDefinitionsTES5.pas:7702-7715`), `REFR.XPTL` (`'Room Portal (unused)'`, `wbDefinitionsTES5.pas:9664` — though stripped by `wbREFRAfterLoad` if `XLOC` exists), and `PACK.PFOR` (`wbRArray('Unknown', wbUnknown(PFOR), cpIgnore)`, `wbDefinitionsTES5.pas:8619` — hidden by `wbPACKTemplateDontShow` when `PackageTemplate != Null`).
3. **`TwbFlagsDef` Two-Path Comparison Trap**:
   - `TwbFlagsDef` creates `TwbFlag` child elements ONLY for **set** bits whose flag name is non-empty and not `'Unused'` (`TES5Edit/Core/wbImplementation.pas:33049-33075`).
   - **Path A (at least one side has >= 1 named bit set -> `cnsHasChildren`)**: `wbConflictLevelForChildNodeDatas` compares ONLY `TwbFlag` children (`wbConflict.pas:785-789, 1184-1187`). Unnamed bits have no child and are NOT compared; bits in `aFlagsToIgnore` return `cpIgnore` (`wbInterface.pas:19224-19246`); bits returning `True` from `SetFlagHasDontShow` are hidden (`wbInterface.pas:19022-19032`).
   - **Path B (neither side has any named bit set -> leaf comparison)**: `TwbFlagsDef.ToSortKey` runs (`wbInterface.pas:19389-19399`), masking out `flgUnusedMask` and `GetFlagDontShow` bits. If `aUnknownIsUnused = False`, unnamed bits (such as Record Flag bit 18 `Compressed` on records outside `CELL`/`NAVM`/`LAND`/`NPC_`) DO cause a conflict when both sides have zero named bits set!
   - **Record Header Flags Special Rule (`dfIsRecordFlags`)**: When `Deleted` (bit 5, `0x20`) or `Partial Form` (bit 14, `0x4000`, valid on `CELL`/`DIAL`/`WRLD`) is set, ALL other record flag bits receive `cpIgnore` (`wbInterface.pas:19224-19246`).
4. **`cpBenignIfAdded` -> `ctIdenticalToMaster` (ITM)**:
   - In `TES5Edit/Core/wbConflict.pas:579-586`, when `cp = cpBenignIfAdded`, the master lacks the element, and `SameAsLast` holds, xEdit sets `SameAsFirst := True`, producing `ctIdenticalToMaster` (not `ctConflictBenign`). Thus adding `XLRL` on placed references produces an ITM eligible for QAC removal.
5. **`cpBenign` -> `ctConflictBenign` (Preserved on Non-`NAVM`, Removed on `NAVM`)**:
   - `wbCleanDecide` (`TES5Edit/Core/wbConflict.pas:1724-1726`) removes a record as ITM on `ctIdenticalToMaster`, and **additionally removes `NAVM` records on `ctConflictBenign`**. On all other 133 record types in `gmSSE`, `ctConflictBenign` is NOT removed by QAC.
6. **Sorted Container Multiset Matching (`<DupCounter>` & `ExSK`)**:
   - When `wbArrayS`/`wbRArrayS` loads, elements are sorted by `SortKey[True]` (`TES5Edit/Core/wbImplementation.pas:2517-2520`), which appends `aExSortKey` fields (`wbStructExSK`/`wbRStructExSK`, `wbInterface.pas:12572-12593`) after primary `aSortKey` fields.
   - During conflict evaluation (`TES5Edit/Core/wbConflict.pas:850-908`), xEdit iterates `SortableContainer.Elements[0..Count-1]` in that sorted order, computes primary `DisplaySortKey[False]`, and appends `<0000>`, `<0001>`, ... (`IntToHex64(DupCounter, 4)`) to consecutive elements sharing the same primary key. Two elements with identical primary key AND identical `ExSortKey` retain relative file order and are paired positionally by `<DupCounter>`.

---

### A.1 Sorted Arrays & Containers (`gmSSE`)

Mechanically extracted from `TES5Edit/Core/wbDefinitionsTES5.pas` and `TES5Edit/Core/wbDefinitionsCommon.pas`:
- **Total active sorted container definitions**: **105** (`55 wbRArrayS` + `50 wbArrayS`, `0 wbRStructsSK`).
- **1 dynamic override trap**: `FLST.LNAM` (`wbDefinitionsTES5.pas:5892-5894`) is declared with `wbRArrayS` but `.SetIsSorted(wbFLSTLNAMIsSorted)` **unconditionally returns `False`**, making `IFormListGetter.Items` **UNSORTED**!
- **1 critical asymmetry trap**: `XLKR` (`Linked References`) is **`wbRArrayS` (SORTED)** on `ACHR` (`wbDefinitionsTES5.pas:3247`) and all 8 `ReferenceRecord` trap/projectile types (`wbDefinitionsTES5.pas:2148`), but **`wbRArray` (UNSORTED)** on `REFR` (`wbDefinitionsTES5.pas:9840`)! Never register `LinkedReferences` as sorted on the shared `IPlacedGetter` base interface.
- Note on `wbEmpty(..., cpNormal, True)`: the 4th parameter is `aRequired`, not sortedness (12 occurrences excluded).

#### 1.1 Dynamic Sortedness Callback Audit (`FLST.LNAM` Trap)
- **`FLST` -> `FormIDs` (`LNAM`)** — `TES5Edit/Core/wbDefinitionsTES5.pas:5892-5894`, callback `wbFLSTLNAMIsSorted` at `TES5Edit/Core/wbDefinitionsTES5.pas:1168-1186`:
  ```pascal
  function wbFLSTLNAMIsSorted(const aContainer: IwbContainer): Boolean;
  begin
    Result := False; {>>> Should not be sorted according to Arthmoor and JustinOther <<<}
    ...
    if SameText(s, OrderedList) then
      Result := False;
  end;
  ```
  - **Mutagen**: `IFormListGetter.Items` (`Mutagen/Mutagen.Bethesda.Skyrim/Records/Major Records/FormList_Generated.cs:597`, `IReadOnlyList<IFormLinkGetter<ISkyrimMajorRecordGetter>>`).
  - **Comparator rule**: **MUST compare in-order (UNSORTED)** regardless of `EDID`.

#### 1.2 Shared Sorted Containers (Multiple Record Types)

| # | xEdit Var / Helper & `file:line` | Owning Record Sigs (`gmSSE`) | Subrecord / Field Path | Sort Key (`[Primary]` / `Ex:[Secondary]`) | Mutagen `I*Getter` Interface, Property & `file:line` | CLR Type & Notes |
|---|---|---|---|---|---|---|
| 1 | `wbKeywords` (`wbDefinitionsCommon.pas:8994`) | 20 types: `ACTI`, `ALCH`, `AMMO`, `ARMO`, `BOOK`, `FLOR`, `FURN`, `INGR`, `KEYM`, `LCTN`, `MGEF`, `MISC`, `NPC_`, `QUST` (`Aliases[*]`), `RACE`, `SCRL`, `SLGM`, `SPEL`, `TACT`, `WEAP` | `KWDA` (`Keywords`) | Primitive FormID | `IKeywordedGetter<IKeywordGetter>.Keywords` (shared interface on 19 major record getters, e.g. `Armor_Generated.cs:1673`, `Weapon_Generated.cs:2050`, `Npc_Generated.cs:3116`, `Location_Generated.cs:2745`, `MagicEffect_Generated.cs:2509`, `Race_Generated.cs:4225`) + `IQuestAliasGetter.Keywords` (`QuestAlias_Generated.cs:196`) | `IReadOnlyList<IFormLinkGetter<IKeywordGetter>>?` |
| 2 | `wbVMADScripts` (`wbDefinitionsTES5.pas:2733`) | 36 scripted types: `ACHR`, `ACTI`, `ALCH`, `AMMO`, `APPA`, `ARMO`, `BOOK`, `CONT`, `DOOR`, `EXPL`, `FLOR`, `FURN`, `INFO`, `INGR`, `KEYM`, `LIGH`, `MGEF`, `MISC`, `NPC_`, `PACK`, `PARW`, `PBAR`, `PBEA`, `PCON`, `PERK`, `PFLA`, `PGRE`, `PHZD`, `PMIS`, `QUST`, `REFR`, `SCEN`, `SCRL`, `TACT`, `TREE`, `WEAP` | `VMAD\Scripts` | `wbScriptEntry` `wbStructSK([0])` (`ScriptName` case-insensitive `wbLenString`, `wbDefinitionsTES5.pas:2659-2660`) | `IAVirtualMachineAdapterGetter.Scripts` (via `IHaveVirtualMachineAdapterGetter.VirtualMachineAdapter`; `VirtualMachineAdapter_Generated.cs:367`, `ScriptEntry_Generated.cs:587`) | `IReadOnlyList<IScriptEntryGetter>`; sort key = `ScriptEntry.Name` (case-insensitive) |
| 3 | `wbScriptEntry` (`wbDefinitionsTES5.pas:2668`) | Same 36 scripted types (plus `QUST` `Aliases[*]\Alias Scripts[*]`) | `VMAD\...\Scripts[*]\Properties` | `wbStructSK([0])` (`propertyName` case-insensitive `wbLenString`, `wbDefinitionsTES5.pas:2669-2670`) | `IScriptEntryGetter.Properties` (`ScriptEntry_Generated.cs:609`) | `IReadOnlyList<IScriptPropertyGetter>`; sort key = `ScriptProperty.Name` (case-insensitive) |
| 4 | `wbMODS` (`wbDefinitionsTES5.pas:3008`), `wbMO2S` (`3004`), `wbMO3S` (`3005`), `wbMO4S` (`3006`), `wbMO5S` (`3007`), `wbDMDSs` (`3018`) | `MODS`: 39 types (`ACTI`..`WTHR`, incl. `SCOL`); `MO2S`: `ARMA`, `ARMO`; `MO3S`: `ARMA`, `WEAP`; `MO4S`: `ARMA`, `ARMO`; `MO5S`: `ARMA`; `DMDS`: 21 destructible types (`ACTI`..`WEAP`) | `MODS`/`MO2S`/`MO3S`/`MO4S`/`MO5S`/`DMDS` (`Alternate Textures`) | `wbAlternateTexture` `wbStructSK([0, 2])` (`3D Name` case-insensitive `wbLenString`, `3D Index` `itS32`, `wbDefinitionsCommon.pas:8506-8512`) | `IModelGetter.AlternateTextures` (`Model_Generated.cs:503`, `AlternateTexture_Generated.cs:510-531`) — covers all `Model`, `WorldModel`, `FirstPersonModel`, `ScopeModel`, `CloudModel`, `Aurora`, `DestructionStage.Model` | `IReadOnlyList<IAlternateTextureGetter>?`; sort key = `(Name.ToUpperInvariant(), Index)` |
| 5 | `wbSPLOs` (`wbDefinitionsTES5.pas:2192`) | `NPC_`, `RACE` | `SPLO` (`Actor Effects`) | Primitive FormID (`wbSPLO`, `wbDefinitionsTES5.pas:2191`) | `INpcGetter.ActorEffect` (`Npc_Generated.cs:3093`), `IRaceGetter.ActorEffect` (`Race_Generated.cs:4218`) | `IReadOnlyList<IFormLinkGetter<ISpellRecordGetter>>?` |
| 6 | `wbCNTOs` (`wbDefinitionsTES5.pas:2220`) & `wbCNTOsNoReach` (`2237`) | `CONT`, `NPC_`, `QUST` (`Aliases[*]\Items`), `COBJ` | `CNTO` + `COED` (`Items`) | `wbCNTO` `wbRStructExSK([0], [1])` with inner `wbStructExSK(CNTO, [0], [1])`: Primary `[Item FormID]`, Ex `[Count, COED]` (`wbDefinitionsTES5.pas:2204-2237`) | `IContainerGetter.Items` (`Container_Generated.cs:1098`), `INpcGetter.Items` (`Npc_Generated.cs:3109`), `IQuestAliasGetter.Items`, `IConstructibleObjectGetter.Items` (`ConstructibleObject_Generated.cs:805`); element `IContainerEntryGetter` (`ContainerEntry_Generated.cs:482-496`) | `IReadOnlyList<IContainerEntryGetter>?`; Primary key = `Item.Item`, Ex key = `(Item.Count, Data)` |
| 7 | `wbAttackData` (`wbDefinitionsTES5.pas:8347, 9376`) | `NPC_`, `RACE` | `Attacks` (`ATKD` + `ATKE`) | `wbAttackData` `wbRStructSK([1])` (`ATKE` `Attack Event` case-insensitive `wbString`, `wbDefinitionsTES5.pas:2914`) | `INpcGetter.Attacks` (`Npc_Generated.cs:3103`), `IRaceGetter.Attacks` (`Race_Generated.cs:4266`); element `IAttackGetter` (`Attack_Generated.cs:477-491`) | `IReadOnlyList<IAttackGetter>`; sort key = `AttackEvent` (case-insensitive) |
| 8 | `ReferenceRecord` `XPWR` (`wbDefinitionsTES5.pas:2139`) & `REFR` `XPWR` (`9693`) | `REFR`, `PARW`, `PBAR`, `PBEA`, `PCON`, `PFLA`, `PGRE`, `PHZD`, `PMIS` (9 types; NOT `ACHR`) | `XPWR` (`Reflected/Refracted By`) | `wbStructSK(XPWR, [0])` (`Reference` FormID) | `IPlacedObjectGetter.Reflections` (`PlacedObject_Generated.cs:3375`), `IAPlacedTrapGetter.Reflections` (`APlacedTrap_Generated.cs:1519`); element `IWaterReflectionGetter` (`WaterReflection_Generated.cs:507-522`) | `IReadOnlyList<IWaterReflectionGetter>`; sort key = `Water` FormID |
| 9 | `ReferenceRecord` `XLKR` (`wbDefinitionsTES5.pas:2148`) & `ACHR` `XLKR` (`3247`) | `ACHR`, `PARW`, `PBAR`, `PBEA`, `PCON`, `PFLA`, `PGRE`, `PHZD`, `PMIS` (**NOT `REFR`!**) | `XLKR` (`Linked References`) | `wbStructSK(XLKR, [0])` (`Keyword/Ref` FormID) | `IPlacedNpcGetter.LinkedReferences` (`PlacedNpc_Generated.cs:1836`), `IAPlacedTrapGetter.LinkedReferences` (`APlacedTrap_Generated.cs:1520`); element `ILinkedReferencesGetter` (`LinkedReferences_Generated.cs:514-529`) | `IReadOnlyList<ILinkedReferencesGetter>`; sort key = `KeywordOrReference`. **WARNING: `IPlacedObjectGetter.LinkedReferences` (`REFR`, `wbDefinitionsTES5.pas:9840`) is UNSORTED!** |
| 10 | `ReferenceRecord` `XAPR` (`wbDefinitionsTES5.pas:2154`), `ACHR` `XAPR` (`3255`), `REFR` `XAPR` (`9770`) | All 10 placed types (`REFR`, `ACHR`, `PARW`, `PBAR`, `PBEA`, `PCON`, `PFLA`, `PGRE`, `PHZD`, `PMIS`) | `XAPR` (`Activate Parent Refs`) | `wbStructSK(XAPR, [0])` (`Reference` FormID) | `IActivateParentsGetter.Parents` (on `IPlacedObjectGetter.ActivateParents`, `IPlacedNpcGetter.ActivateParents`, `IAPlacedTrapGetter.ActivateParents`); element `IActivateParentGetter` (`ActivateParent_Generated.cs:468-482`) | `IReadOnlyList<IActivateParentGetter>`; sort key = `Reference` |

*(Count so far: 25 xEdit definitions covered by the 10 shared rows above: 1 `wbKeywords` + 1 `wbVMADScripts` + 1 `wbScriptEntry.Properties` + 6 `MODS..DMDS` + 1 `wbSPLOs` + 2 `wbCNTOs/NoReach` + 2 `NPC_/RACE Attacks` + 2 `XPWR` + 2 `XLKR` + 3 `XAPR` = 21; wait — let's ensure every single one of the 105 definitions is explicitly enumerated below!)*

#### 1.3 Record-Specific Sorted Containers (Complete Exhaustive Listing of Remaining 84 Definitions)

| Rec | xEdit Subrecord / Path & `file:line` | Kind | Sort Key (`[Primary]` / `Ex:[Secondary]`) | Mutagen `I*Getter` Property & `file:line` | CLR Type & Comparator Notes |
|---|---|---|---|---|---|
| `ARMA` | `MODL` `Additional Races` (`wbDefinitionsTES5.pas:4221`) | `wbRArrayS` | Primitive FormID | `IArmorAddonGetter.AdditionalRaces` (`ArmorAddon_Generated.cs:1151`) | `IReadOnlyList<IFormLinkGetter<IRaceGetter>>` |
| `BPTD` | `Body Parts` (`wbDefinitionsTES5.pas:6007`) | `wbRArrayS` | `wbRStructSK([2])` (`BPNN` `Part Node`, case-insensitive `wbString`) | `IBodyPartDataGetter.Parts` (`BodyPartData_Generated.cs:651`) | `IReadOnlyList<IBodyPartGetter>`; sort key = `PartNode` (case-insensitive) |
| `CELL` | `XCLR` `Regions` (`wbDefinitionsTES5.pas:4361`) | `wbArrayS` | Primitive FormID | `ICellGetter.Regions` (`Cell_Generated.cs:2262`) | `IReadOnlyList<IFormLinkGetter<IRegionGetter>>?` (also hidden by `wbCELLXCLRDontShow` for interiors — see §4) |
| `CLMT` | `WLST` `Weather Types` (`wbDefinitionsTES5.pas:4457`) | `wbArrayS` | `wbStructSK([0])` (`Weather` FormID) | `IClimateGetter.WeatherTypes` (`Climate_Generated.cs:957`) | `IReadOnlyList<IWeatherTypeGetter>?`; sort key = `Weather` |
| `COLL` | `CNAM` `Collides With` (`wbDefinitionsTES5.pas:7618`) | `wbArrayS` | Primitive FormID | `ICollisionLayerGetter.CollidesWith` (`CollisionLayer_Generated.cs:771`) | `IReadOnlyList<IFormLinkGetter<ICollisionLayerGetter>>?` |
| `DOBJ` | `DNAM` `Objects` (`wbDefinitionsTES5.pas:6958`) | `wbArrayS` | `wbStructSK([0])` (`Use` `itU32` RecordType) | `IDefaultObjectManagerGetter.Objects` (`DefaultObjectManager_Generated.cs:577`) | `IReadOnlyList<IDefaultObjectGetter>?`; sort key = `Use` (note `wbDOBJObjectsAfterLoad` drops `Use == 0`, see §7) |
| `DOOR` | `TNAM` `Random teleport destinations` (`wbDefinitionsTES5.pas:4840`) | `wbRArrayS` | Primitive FormID | **MISSING IN MUTAGEN** (`Door.xml` omits `TNAM`!) | **GAP (§8)**: Mutagen drops `DOOR.TNAM` during binary load |
| `FACT` | `XNAM` `Relations` (`wbDefinitionsCommon.pas:8866`) | `wbRArrayS` | `wbStructSK(XNAM, [0])` (`Faction` FormID) | `IFactionGetter.Relations` (`Faction_Generated.cs:1392`) | `IReadOnlyList<IRelationGetter>`; sort key = `Target` |
| `FACT` | `Ranks` (`wbDefinitionsTES5.pas:5099`) | `wbRArrayS` | `wbFactionRank` `wbRStructSK([0])` (`RNAM` `Rank#` `itU32`, `wbDefinitionsTES5.pas:5045-5047`) | `IFactionGetter.Ranks` (`Faction_Generated.cs:1401`) | `IReadOnlyList<IRankGetter>`; sort key = `Number` |
| `FLST` | `LNAM` `FormIDs` (`wbDefinitionsTES5.pas:5892-5894`) | `wbRArrayS` + `SetIsSorted` | **UNSORTED** (`wbFLSTLNAMIsSorted` always `False`) | `IFormListGetter.Items` (`FormList_Generated.cs:597`) | **DO NOT SORT** — compare in-order |
| `HDPT` | `HNAM` `Extra Parts` (`wbDefinitionsTES5.pas:5294`) | `wbRArrayS` | Primitive FormID | `IHeadPartGetter.ExtraParts` (`HeadPart_Generated.cs:1052`) | `IReadOnlyList<IFormLinkGetter<IHeadPartGetter>>` |
| `IPDS` | `PNAM` `Data` (`wbDefinitionsTES5.pas:6269`) | `wbRArrayS` | `wbStructSK(PNAM, [0])` (`Material` FormID) | `IImpactDataSetGetter.Impacts` (`ImpactDataSet_Generated.cs:577`) | `IReadOnlyList<IImpactDataGetter>`; sort key = `Material` |
| `LAND` | `Layers` (`BTXT`/`ATXT`+`VTXT`, `wbDefinitionsCommon.pas:9046`) | `wbRArrayS` | `wbRUnion` of `wbRStructSK([0])` -> `wbStructSK(BTXT/ATXT, [1, 3])` (`Quadrant` `itU8`, `Layer` `itS16`) | `ILandscapeGetter.Layers` (`Landscape_Generated.cs:1002`) | `IReadOnlyList<IBaseLayerGetter>`; sort key = `(Header.Quadrant, Header.Layer)` |
| `LAND` | `Layers[*]\VTXT` `Alpha Layer Data` (`wbDefinitionsCommon.pas:9077`) | `wbArrayS` | `wbStructSK([0])` (`Position` `itU16` via `wbVTXTPosition`) | `IAlphaLayerGetter.AlphaLayerData` (`AlphaLayer_Generated.cs:492`) | `IReadOnlyList<IAlphaLayerDataGetter>?`; sort key = `Position` |
| `LCTN` | `ACPR` (`wbDefinitionsTES5.pas:6299`), `LCPR` (`6307`) | `wbArrayS` (×2) | `wbStructSK([0])` (`Ref` FormID) | `ILocationGetter.PersistentActorReferencesAdded` / `PersistentActorReferencesStatic` (`Location_Generated.cs:2719-2720`) | `IReadOnlyList<IPersistentActorReferenceGetter>?` (all `cpBenign`, §5); sort key = `Actor` |
| `LCTN` | `RCPR` (`6315`) | `wbArrayS` | Primitive FormID | `ILocationGetter.PersistentActorReferencesRemoved` (`Location_Generated.cs:2721`) | `IReadOnlyList<IFormLinkGetter<IPlacedSimpleGetter>>?` (`cpBenign`) |
| `LCTN` | `ACUN` (`6318`), `LCUN` (`6325`) | `wbArrayS` (×2) | `wbStructSK([1])` (`Actor Ref` FormID!) | `ILocationGetter.UniqueActorReferencesAdded` / `UniqueActorReferencesStatic` (`Location_Generated.cs:2722-2723`) | `IReadOnlyList<IUniqueActorReferenceGetter>?` (`cpBenign`); sort key = **`Ref`** (field `[1]`, NOT `Actor` `[0]`!) |
| `LCTN` | `RCUN` (`6332`) | `wbArrayS` | Primitive FormID | `ILocationGetter.UniqueActorReferencesRemoved` (`Location_Generated.cs:2724`) | `IReadOnlyList<IFormLinkGetter<INpcGetter>>?` (`cpBenign`) |
| `LCTN` | `ACSR` (`6335`), `LCSR` (`6344`) | `wbArrayS` (×2) | `wbStructSK([1])` (`Ref` FormID!) | `ILocationGetter.LocationRefTypeReferencesAdded` / `LocationRefTypeReferencesStatic` (`Location_Generated.cs:2725-2726`) | `IReadOnlyList<ILocationRefTypeReferenceGetter>?` (`cpBenign`); sort key = **`Ref`** (field `[1]`, NOT `LocationRefType` `[0]`!) |
| `LCTN` | `RCSR` (`6353`) | `wbArrayS` | Primitive FormID | `ILocationGetter.LocationRefTypeReferencesRemoved` (`Location_Generated.cs:2727`) | `IReadOnlyList<IFormLinkGetter<IPlacedSimpleGetter>>?` (`cpBenign`) |
| `LCTN` | `ACEC` (`6356`), `LCEC` (`6367`), `RCEC` (`6378`) + inner `Cells` (`6359`, `6370`, `6381`) | `wbRArrayS` (×3) + `wbArrayS` (×3) | Outer: `wbStructSK([0])` (`World` FormID); Inner `Cells`: `wbStructSK([0, 1])` (`Grid Y` `itS16`, `Grid X` `itS16`) | `ILocationGetter.WorldspaceCellsAdded` / `Static` / `Removed` (`Location_Generated.cs:2728-2730`), inner `ILocationCoordinateGetter.Coordinates` (`LocationCoordinate_Generated.cs:560`) | Outer key = `Location`; Inner `IReadOnlyList<P2Int16>` key = `(Y, X)` (all `cpBenign`) |
| `LCTN` | `ACID` (`6389`), `LCID` (`6392`) | `wbArrayS` (×2) | Primitive FormID | `ILocationGetter.InitiallyDisabledReferencesAdded` / `Static` (`Location_Generated.cs:2731-2732`) | `IReadOnlyList<IFormLinkGetter<IPlacedGetter>>?` (`cpBenign`) |
| `LCTN` | `ACEP` (`6395`), `LCEP` (`6408`) | `wbArrayS` (×2) | `wbStructSK([0])` (`Ref` FormID) | `ILocationGetter.EnableParentReferencesAdded` / `Static` (`Location_Generated.cs:2733-2734`) | `IReadOnlyList<IEnableParentReferenceGetter>?` (`cpBenign`); sort key = `Actor` (`Ref`) |
| `LTEX` | `GNAM` `Grasses` (`wbDefinitionsTES5.pas:8004`) | `wbRArrayS` | Primitive FormID | `ILandscapeTextureGetter.Grasses` (`LandscapeTexture_Generated.cs:806`) | `IReadOnlyList<IFormLinkGetter<IGrassGetter>>` |
| `LVLI` | `Leveled List Entries` (`wbDefinitionsTES5.pas:8044`) | `wbRArrayS` | `wbRStructExSK([0], [1])` + `wbLeveledListEntry` `wbStructExSK(LVLO, [0, 2], [3])`: Primary `[Level, Item]`, Ex `[Count, COED]` (`wbDefinitionsCommon.pas:9120`) | `ILeveledItemGetter.Entries` (`LeveledItem_Generated.cs:767`) | `IReadOnlyList<ILeveledItemEntryGetter>?`; Primary key = `(Data.Level, Data.Reference)`, Ex key = `(Data.Count, ExtraData)` |
| `LVLN` | `Leveled List Entries` (`wbDefinitionsTES5.pas:8022`) | `wbRArrayS` | Same (`Primary [Level, NPC]`, `Ex [Count, COED]`) | `ILeveledNpcGetter.Entries` (`LeveledNpc_Generated.cs:828`) | `IReadOnlyList<ILeveledNpcEntryGetter>?`; Primary key = `(Data.Level, Data.Reference)`, Ex key = `(Data.Count, ExtraData)` |
| `LVSP` | `Leveled List Entries` (`wbDefinitionsTES5.pas:8063`) | `wbRArrayS` | `wbRStructSK([0])` + `wbLeveledListEntry` `wbStructExSK(LVLO, [0, 2], [3])`: Primary `[Level, Spell]`, Ex `[Count]` (no `COED` in xEdit; note Mutagen exposes `ExtraData` on `ILeveledSpellEntryGetter`!) | `ILeveledSpellGetter.Entries` (`LeveledSpell_Generated.cs:719`) | `IReadOnlyList<ILeveledSpellEntryGetter>?`; Primary key = `(Data.Level, Data.Reference)`, Ex key = `Data.Count` |
| `MGEF` | `ESCE` `Counter Effects` (`wbDefinitionsTES5.pas:8218`) | `wbRArrayS` | Primitive FormID | `IMagicEffectGetter.CounterEffects` (`MagicEffect_Generated.cs:2547`) | `IReadOnlyList<IFormLinkGetter<IMagicEffectGetter>>` |
| `MGEF` | `SNDD` `Sounds` (`wbDefinitionsCommon.pas:9230`) | `wbArrayS` | `wbStructSK([0])` (`Type` `itU32`) | `IMagicEffectGetter.Sounds` (`MagicEffect_Generated.cs:2548`) | `IReadOnlyList<IMagicEffectSoundGetter>?`; sort key = `Type` |
| `NAVI` | `NVMI` `Navmesh Infos` (`wbDefinitionsTES5.pas:5587`) | `wbRArrayS` | `wbStructSK(NVMI, [0])` (`Navmesh` FormID) | `INavigationMeshInfoMapGetter.MapInfos` (`NavigationMeshInfoMap_Generated.cs:703`) | `IReadOnlyList<INavigationMapInfoGetter>`; sort key = `NavigationMesh` (note `wbNAVINavmeshInfosAfterLoad` drops invalid links, §7) |
| `NAVI` | `NVMI[*]\Edge Links` (`5598`) | `wbArrayS` | Primitive FormID | `INavigationMapInfoGetter.MergedTo` (`NavigationMapInfo_Generated.cs:1010`) | `IReadOnlyList<IFormLinkGetter<INavigationMeshGetter>>` |
| `NAVI` | `NVMI[*]\Preferred Edge Links` (`5599`) | `wbArrayS` | Primitive FormID | `INavigationMapInfoGetter.PreferredMerges` (`NavigationMapInfo_Generated.cs:1011`) | `IReadOnlyList<IFormLinkGetter<INavigationMeshGetter>>` |
| `NAVI` | `NVMI[*]\Door Links` (`5600`) | `wbArrayS` | `wbStructSK([1])` (`Door Ref` FormID!) | `INavigationMapInfoGetter.LinkedDoors` (`NavigationMapInfo_Generated.cs:1012`) | `IReadOnlyList<ILinkedDoorGetter>`; sort key = **`Door`** (field `[1]`, NOT `Unknown` CRC hash `[0]`) |
| `NAVI` | `NVPP\Road Marker Index` (`5666`) | `wbArrayS` | `wbStructSK([1])` (`Index` `itU32`!) | `IPreferredPathingGetter.NavmeshTree` (`PreferredPathing_Generated.cs`) | `IReadOnlyList<INavmeshNodeGetter>`; sort key = **`NodeIndex`** (field `[1]`, NOT `NavMesh` `[0]`) |
| `NAVI` | `NVSI` `Deleted Navmeshes` (`5673`) | `wbArrayS` | Primitive FormID | `INavigationMeshInfoMapGetter.NVSI` (`NavigationMeshInfoMap_Generated.cs:705`) | **OPAQUE `ReadOnlyMemorySlice<Byte>?`** (§8): decode as array of `UInt32` FormIDs and compare as sorted multiset! |
| `NAVM` | `NVNM\Door Links` (`wbDefinitionsTES5.pas:5521`) | `wbArrayS` | `wbStructSK([0, 2])` (`Triangle` `itS16`, `Door Ref` FormID) | `INavigationMeshDataGetter.DoorTriangles` (`NavigationMeshData_Generated.cs:1178`) | `IReadOnlyList<IDoorTriangleGetter>`; sort key = `(TriangleBeforeDoor, Door)` |
| `NPC_` | `SNAM` `Factions` (`wbDefinitionsTES5.pas:8336`, `wbDefinitionsCommon.pas:8853`) | `wbRArrayS` | `wbStructSK(SNAM, [0])` (`Faction` FormID) | `INpcGetter.Factions` (`Npc_Generated.cs:3088`) | `IReadOnlyList<IRankPlacementGetter>`; sort key = `Faction` |
| `NPC_` | `PRKR` `Perks` (`wbDefinitionsTES5.pas:8353`) | `wbRArrayS` | `wbStructSK(PRKR, [0])` (`Perk` FormID) | `INpcGetter.Perks` (`Npc_Generated.cs:3108`) | `IReadOnlyList<IPerkPlacementGetter>?`; sort key = `Perk` |
| `NPC_` | `PNAM` `Head Parts` (`8424`) | `wbRArrayS` | Primitive FormID | `INpcGetter.HeadParts` (`Npc_Generated.cs:3127`) | `IReadOnlyList<IFormLinkGetter<IHeadPartGetter>>` |
| `NPC_` | `CSDT` `Sound Types` (`4564`) | `wbRArrayS` | `wbCSDT` `wbRStructSK([0])` (`Type` `itU32`) | `INpcSoundTypesGetter.Types` (on `INpcGetter.Sound`, `NpcSoundTypes_Generated.cs:492`) | `IReadOnlyList<INpcSoundTypeGetter>`; sort key = `Type` |
| `NPC_` | `CSDT[*]\Sounds` (`wbDefinitionsCommon.pas:9539`) | `wbRArrayS` | `wbRStructSK([0])` (`CSDI` `Sound` FormID) | `INpcSoundTypeGetter.Sounds` (`NpcSoundType_Generated.cs:554`) | `IReadOnlyList<INpcSoundGetter>`; sort key = `Sound` |
| `NPC_` | `Tint Layers` (`wbDefinitionsTES5.pas:8468`) | `wbRArrayS` | `wbRStructSK([0])` (`TINI` `Tint Index` `itU16`) | `INpcGetter.TintLayers` (`Npc_Generated.cs:3144`) | `IReadOnlyList<ITintLayerGetter>`; sort key = `Index` |
| `OTFT` | `INAM` `Items` (`wbDefinitionsTES5.pas:7432`) | `wbArrayS` | Primitive FormID | `IOutfitGetter.Items` (`Outfit_Generated.cs:579`) | `IReadOnlyList<IFormLinkGetter<IOutfitTargetGetter>>?` |
| `PERK` | `VMAD\Fragments` (`wbDefinitionsTES5.pas:2807`) | `wbArrayS` | `wbStructSK([0])` (`Fragment Index` `itU32`) | `IPerkScriptFragmentsGetter.Fragments` (on `IPerkAdapterGetter.ScriptFragments`) | `IReadOnlyList<IIndexedScriptFragmentGetter>`; sort key = `FragmentIndex` |
| `PERK` | `Effects` (`wbDefinitionsTES5.pas:5918`) | `wbRArrayS` | `wbRStructExSK([0, 1, 3], [2])`: Primary `[0]` `PRKE` `[Rank, Priority, Type]`, `[1]` `DATA` (`Quest+Stage` `[0,1]` / `Ability` FormID / `EntryPoint` `ExSK([0],[1])`), `[3]` `Function Parameters` `ExSK([0,2],[3])` (`EPFT`, `EPF3.FragmentIndex`, Ex:`EPFD`); Ex `[2]` `Perk Conditions` | `IPerkGetter.Effects` (`Perk_Generated.cs:1174`) | `IReadOnlyList<IAPerkEffectGetter>`; Primary key = `(Rank, Priority, Type, EffectDataSortKey, FunctionParameters.Type/FragmentIndex)`, Ex key = `(Conditions, EntryPoint.Function, FunctionParameters.Data)` |
| `PERK` | `Effects[*]\Perk Conditions` (`wbDefinitionsTES5.pas:5956`) | `wbRArrayS` | `wbRStructExSK([0], [1])`: Primary `[PRKC Run On Tab Index itS8]`, Ex `[Conditions]` | `IAPerkEffectGetter.Conditions` (`APerkEffect_Generated.cs:648`) | `IReadOnlyList<IPerkConditionGetter>`; Primary key = `RunOnTabIndex` (signed `sbyte`!), Ex key = `Conditions` |
| `QUST` | `VMAD\Fragments` (`wbDefinitionsTES5.pas:2834`) | `wbArrayS` | `wbStructSK([0, 1])` (`Quest Stage` `itU32`, `Log Entry` `itU32`) | `IQuestAdapterGetter.Fragments` (`QuestAdapter_Generated.cs:734`) | `IReadOnlyList<IQuestScriptFragmentGetter>`; sort key = `(Stage, StageIndex)` |
| `QUST` | `VMAD\Aliases` (`2851`) | `wbArrayS` | `wbStructSK([0])` (`wbScriptPropertyObject`: Object+Alias) | `IQuestAdapterGetter.Aliases` (`QuestAdapter_Generated.cs:735`) | `IReadOnlyList<IQuestFragmentAliasGetter>`; sort key = `Property` (`Object`, `Alias`) |
| `QUST` | `VMAD\Aliases[*]\Alias Scripts` (`2856`) | `wbArrayS` | `wbScriptEntry` `wbStructSK([0])` (`ScriptName` case-insensitive) | `IQuestFragmentAliasGetter.Scripts` (`QuestFragmentAlias_Generated.cs:639`) | `IReadOnlyList<IScriptEntryGetter>`; sort key = `Name` (case-insensitive) |
| `QUST` | `Stages` (`8710`) | `wbRArrayS` | `wbRStructSK([0])` -> `wbStructSK(INDX, [0])` (`Stage Index` `itU16`) | `IQuestGetter.Stages` (`Quest_Generated.cs:1613`) | `IReadOnlyList<IQuestStageGetter>`; sort key = `Index` |
| `QUST` | `Objectives` (`8755`) | `wbRArrayS` | `wbRStructSK([0])` (`QOBJ` `Objective Index` `itU16`) | `IQuestGetter.Objectives` (`Quest_Generated.cs:1614`) | `IReadOnlyList<IQuestObjectiveGetter>`; sort key = `Index` |
| `RACE` | `DATA\Skill Boosts` (`9298`) | `wbArrayS` (fixed 7) | `wbStructSK([0])` (`Skill` `itS8`) | `IRaceGetter.SkillBoost0` .. `SkillBoost6` (`Race_Generated.cs:4227-4233`) | **FLATTENED (§8)**: Compare the 7 `ISkillBoostGetter` properties as a sorted 7-element multiset keyed by `Skill` (`sbyte`)! |
| `RACE` | `MTNM` `Movement Type Names` (`9368`) | `wbRArrayS` | Primitive 4-char `wbString` (case-insensitive) | `IRaceGetter.MovementTypeNames` (`Race_Generated.cs:4258`) | `IReadOnlyList<String>`; sort key = case-insensitive string |
| `RACE` | `Body Data\Male/Female\Parts` (`wbBodyParts`, `9272`) | `wbRArrayS` | `wbRStructSK([0])` (`wbUnused(INDX, 0)` -> empty sort key!) | `IRaceGetter.BodyData` (`IGenderedItemGetter<IBodyDataGetter?>`, `Race_Generated.cs:4267`) | **RESHAPED (§8)**: Mutagen models only 1 `IBodyDataGetter?` per gender (not a list), and exposes `INDX` (`wbUnused`) as `BodyData.Index` (ignore `Index`!) |
| `RACE` | `HNAM` `Hairs` (`9388`) | `wbArrayS` | Primitive FormID | `IRaceGetter.Hairs` (`Race_Generated.cs:4268`) | `IReadOnlyList<IFormLinkGetter<IHairGetter>>?` |
| `RACE` | `ENAM` `Eyes` (`9389`) | `wbArrayS` | Primitive FormID | `IRaceGetter.Eyes` (`Race_Generated.cs:4269`) | `IReadOnlyList<IFormLinkGetter<IEyesGetter>>?` |
| `RACE` | `Movement Types` (`9412`) | `wbRArrayS` | `wbRStructSK([0])` (`MTYP` FormID) | `IRaceGetter.MovementTypes` (`Race_Generated.cs:4278`) | `IReadOnlyList<IRaceMovementTypeGetter>`; sort key = `MovementType` |
| `RACE` | `QNAM` `Equip Slots` (`9446`) | `wbRArrayS` | Primitive FormID | `IRaceGetter.EquipmentSlots` (`Race_Generated.cs:4280`) | `IReadOnlyList<IFormLinkGetter<IEquipTypeGetter>>` |
| `RACE` | `Head Data\Male/Female\Head Parts` (`wbHeadParts`, `9269`, `wbDefinitionsCommon.pas:8903`) | `wbRArrayS` (used twice: Male & Female) | `wbRStructSK([0])` (`INDX` `itU32`) | `IHeadDataGetter.HeadParts` (on `IRaceGetter.HeadData`, `HeadData_Generated.cs:1119`) | `IReadOnlyList<IHeadPartReferenceGetter>`; sort key = `Number` |
| `RACE` | `RPRM` / `RPRF` `Race Presets Male/Female` (`9463`, `9475`) | `wbRArrayS` (×2) | Primitive FormID | `IHeadDataGetter.RacePresets` (`HeadData_Generated.cs:1121`) | `IReadOnlyList<IFormLinkGetter<INpcGetter>>` |
| `RACE` | `AHCM` / `AHCF` `Available Hair Colors Male/Female` (`9464`, `9476`) | `wbRArrayS` (×2) | Primitive FormID | `IHeadDataGetter.AvailableHairColors` (`HeadData_Generated.cs:1122`) | `IReadOnlyList<IFormLinkGetter<IColorRecordGetter>>` |
| `RACE` | `FTSM` / `FTSF` `Face Details Texture Set List Male/Female` (`9465`, `9477`) | `wbRArrayS` (×2) | Primitive FormID | `IHeadDataGetter.FaceDetails` (`HeadData_Generated.cs:1123`) | `IReadOnlyList<IFormLinkGetter<ITextureSetGetter>>` |
| `REFR` | `XLRM` `Linked Rooms` (`wbDefinitionsTES5.pas:9683`) | `wbRArrayS` | Primitive FormID | `IPlacedObjectGetter.LinkedRooms` (`PlacedObject_Generated.cs:3370`) | `IReadOnlyList<IFormLinkGetter<IPlacedObjectGetter>>` |
| `REFR` | `XLTW` `Lit Water` (`9703`) | `wbRArrayS` | Primitive FormID | `IPlacedObjectGetter.LitWater` (`PlacedObject_Generated.cs:3376`) | `IReadOnlyList<IFormLinkGetter<IPlacedObjectGetter>>` |
| `REGN` | `Region Data Entries` (`9893`) | `wbRArrayS` | `wbRStructSK([0])` -> `wbStructSK(RDAT, [0])` (`Type` `itU32`: 2..7) | **SPLIT IN MUTAGEN (§8)**: `IRegionGetter.Objects`, `.Weather`, `.Map`, `.Land`, `.Grasses`, `.Sounds` (`Region_Generated.cs:959-964`) | Mutagen already splits by `RDAT.Type` into 6 typed properties (automatically order-independent across distinct types; duplicates of same type overwrite in Mutagen) |
| `REGN` | `RDGS` `Grasses` (`9959`) | `wbArrayS` | `wbStructSK([0])` (`Grass` FormID) | `IRegionGrassesGetter.Grasses` (`RegionGrasses_Generated.cs:508`) | `IReadOnlyList<IRegionGrassGetter>?`; sort key = `Grass` |
| `REGN` | `RDWT` `Weather Types` (`9965`) | `wbArrayS` | `wbStructSK([0])` (`Weather` FormID) | `IRegionWeatherGetter.Weathers` (`RegionWeather_Generated.cs:508`) | `IReadOnlyList<IWeatherTypeGetter>?`; sort key = `Weather` |
| `REGN` | `RDSA` `Sounds` (`wbDefinitionsCommon.pas:9502`) | `wbArrayS` | `wbStructSK([0])` (`Sound` FormID) | `IRegionSoundsGetter.Sounds` (`RegionSounds_Generated.cs:550`) | `IReadOnlyList<IRegionSoundGetter>?`; sort key = `Sound` |
| `SCEN` | `VMAD\Phase Fragments` (`wbDefinitionsTES5.pas:2889`) | `wbArrayS` | `wbStructSK([1, 0])` (`Phase Index` `itU32`, `Phase Flag` `itU8`) | `ISceneScriptFragmentsGetter.PhaseFragments` (`ScenePhaseFragment_Generated.cs:556-572`) | **MUTAGEN MIS-SPLIT (§8)**: Mutagen reads `itU32 Phase Index` + `wbUnknown(1)` as `Byte Index` + `UInt32 Unknown`! Reconstruct 32-bit `PhaseIndex = Index | ((Unknown & 0xFFFFFF) << 8)` and sort by `(PhaseIndex, Flags)` |
| `SCOL` | `DATA` `Placements` (`wbDefinitionsCommon.pas:9557`) | `wbArrayS` | Unkeyed `wbStruct` (full struct sort key) | **MISSING IN MUTAGEN** (`SCOL` not implemented in `Mutagen.Bethesda.Skyrim`) | **GAP (§8)** |
| `WTHR` | `TNAM` `Sky Statics` (`wbDefinitionsTES5.pas:10616`) | `wbRArrayS` | Primitive FormID | `IWeatherGetter.SkyStatics` (`Weather_Generated.cs:3176`) | `IReadOnlyList<IFormLinkGetter<IStaticGetter>>` |

*(Total accounted: 21 shared definitions + 84 record-specific definitions = **105** definitions = 100% of `sec1_sorted_raw.txt`.)*

---

### A.2 Angle Floats (`wbFloatAngle`) & Non-Default Float Normalization/Rounding (`gmSSE`)

In `TES5Edit/Core/wbInterface.pas:14972-15055` (`TwbFloatDef.ToValue`/`ToSortKey`):
1. `fdNormalizer` (`SetNormalizer`) runs first on the raw IEEE-754 `Single` (e.g., `wbNormalizeToRange(min, max)` clamps to `[min, max]`, `wbFloatAngle` wraps/converts radians -> degrees `[0, 360)` via `RadToDeg` and normalizes).
2. `fdScale` multiplies the value (`v * fdScale`).
3. `fdDigits` rounds to `fdDigits` decimal places (when `fdDigits >= 0`, overriding default `wbFloatDigits = 6`), using `SingleResolution = 5e-7` (`wbInterface.pas:6636`) for default floats.
- Zero active usages of `wbHalf`, `wbDouble`, `wbFloatT`, or `dfFloatSometimesBroken` exist in `gmSSE`.

#### 2.1 Every `wbFloatAngle` (`wbVec3Rot` / `wbVec3PosRot`) Active in `gmSSE`
All `wbFloatAngle` definitions originate from `wbVec3Rot` (`TES5Edit/Core/wbDefinitionsCommon.pas:6824-6855`) and `wbVec3PosRot` (`wbDefinitionsCommon.pas:6859-6891`). Every Mutagen counterpart stores **raw radians** (`P3Float`, NO radian-to-degree conversion performed by Mutagen) — the comparator MUST apply `wbFloatAngle` normalization (radians -> degrees mod 360, `wbFloatDigits = 6`).

| Record Sig(s) | xEdit Subrecord / Path & `file:line` | Mutagen `I*Getter` Property & `file:line` | Mutagen Stores |
|---|---|---|---|
| `REFR` | `DATA\Rotation` (`wbVec3PosRot(DATA)`, `wbDefinitionsTES5.pas:9879`) | `IPlacedObjectGetter.Placement.Rotation` (`PlacedObject_Generated.cs:3417`, `IPlacementGetter.Rotation`) | Raw radians (`P3Float`) |
| `REFR` | `XTEL\Position/Rotation\Rotation` (`wbVec3PosRot`, `wbDefinitionsTES5.pas:9724`) | `IPlacedObjectGetter.TeleportDestination.Rotation` (`TeleportDestination_Generated.cs:554`) | Raw radians (`P3Float`) |
| `ACHR` | `DATA\Rotation` (`wbVec3PosRot(DATA)`, `wbDefinitionsTES5.pas:3294`) | `IPlacedNpcGetter.Placement.Rotation` (`PlacedNpc_Generated.cs:1853`) | Raw radians (`P3Float`) |
| `PARW`, `PBAR`, `PBEA`, `PCON`, `PFLA`, `PGRE`, `PHZD`, `PMIS` | `DATA\Rotation` (`ReferenceRecord` `wbVec3PosRot(DATA)`, `wbDefinitionsTES5.pas:2169`) | `IAPlacedTrapGetter.Placement.Rotation` (`APlacedTrap_Generated.cs:1530`) | Raw radians (`P3Float`) |
| `BPTD` | `Body Parts[*]\BPND\Gore Effects Positioning\Rotation` (`wbVec3PosRot`, `wbDefinitionsTES5.pas:6048`) | `IBodyPartGetter.GoreRotation` (`BodyPart_Generated.cs:1604`) | Raw radians (`P3Float`) |
| `REFR`, `ACHR` | `XRGD` `Ragdoll Data[*]\Position/Rotation\Rotation` (`wbRagdoll`, `wbDefinitionsCommon.pas:9472`) | `IPlacedObjectGetter.RagdollData` (`PlacedObject_Generated.cs:3372`), `IPlacedNpcGetter.RagdollData` (`PlacedNpc_Generated.cs:1828`) | **OPAQUE `ReadOnlyMemorySlice<Byte>?` (§8)**: 28-byte structs `[u8 BoneId, wbUnused(3), Vec3 Pos, Vec3Rot Rot]` — MUST decode structurally! |
| `SCOL` | `DATA\Placements[*]\Rotation` (`wbStaticPartPlacements`, `wbDefinitionsCommon.pas:9560`) | **MISSING IN MUTAGEN** (`SCOL` not in `Mutagen.Bethesda.Skyrim`) | **GAP (§8)** |

*(Note: `REFR.XOCP` and `REFR.XPTL` use `wbSizePosRot` at `wbDefinitionsCommon.pas:6925-6940` whose 4-component `Rotation` is a quaternion `(Q1, Q2, Q3, Q4)` of plain `wbFloat`, NOT `wbFloatAngle`.)*

#### 2.2 Every `SetNormalizer` & `wbFloatColors` / `wbRFloatColors` / `wbFloatRGBA` Active in `gmSSE`
All `wbFloatColors` (`wbDefinitionsCommon.pas:7133-7171`), `wbRFloatColors` (`7174-7194`), and `wbFloatRGBA` (`7197-7243`) define each channel as `wbFloat(..., cpNormal, True, 255, 0).SetNormalizer(wbNormalizeToRange(0, 255))` — i.e., **clamp raw float to `[0.0, 1.0]` (after `*255` clamped to `[0, 255]`) and round to `0` decimal digits (integer `0..255`)**.

**CRITICAL MUTAGEN COLOR FLOAT BUG**: Mutagen's `ColorBinaryType.NoAlphaFloat` / `AlphaFloat` reads `Single` channels and converts via `GetColorByte` (`f * 255` cast to `(byte)` — **wrapping mod 256 without clamping** for out-of-range floats like `f > 1.0` or `f < 0.0`!). Where Mutagen exposes `Color`, binary-overlay reads lose out-of-range clamping unless verified against raw bytes; where Mutagen exposes `Single`, raw unclamped floats are preserved and the comparator MUST apply `Clamp(v * 255, 0, 255)` rounded to 0 digits.

| Record Sig(s) | xEdit Subrecord / Field & `file:line` | xEdit Normalizer / Scale / Digits | Mutagen `I*Getter` Property & `file:line` | Mutagen CLR Type & Pre-Scaling Status |
|---|---|---|---|---|
| `REFR`, `ACHR`, `PARW`, `PBAR`, `PBEA`, `PCON`, `PFLA`, `PGRE`, `PHZD`, `PMIS` | `XSCL` `Scale` (`wbXSCL`, `wbDefinitionsTES5.pas:2626`) | `Clamp([0.0, 10.0])`, scale `1`, default `6` digits | `IPlacedObjectGetter.Scale` (`PlacedObject_Generated.cs:3390`), `IPlacedNpcGetter.Scale` (`PlacedNpc_Generated.cs:1852`), `IAPlacedTrapGetter.Scale` (`APlacedTrap_Generated.cs:1529`) | `Single?` (RAW — comparator MUST clamp `[0.0f, 10.0f]`) |
| `LIGH` | `DATA\FOV` (`wbDefinitionsTES5.pas:7948-7949`) | `Clamp([0.001, 160])`, scale `1`, `4` digits | `ILightGetter.FOV` (`Light_Generated.cs:1449`) | `Single` (RAW — clamp `[0.001f, 160f]`, round 4 digits; also `wbLIGHSpotDontShow` §4) |
| `LIGH` | `FNAM` `Fade Value` (`wbDefinitionsTES5.pas:7963-7964`) | `Clamp([0, 10])`, scale `1`, `4` digits | `ILightGetter.FadeValue` (`Light_Generated.cs:1456`) | `Single` (RAW — clamp `[0f, 10f]`, round 4 digits) |
| `IMGS` | `ENAM\Tint\Color` (`wbFloatColors`, `wbDefinitionsTES5.pas:5736`) | `Clamp([0, 255])`, scale `255`, `0` digits | `IImageSpaceGetter.ENAM` (`ImageSpace_Generated.cs:692`) | **OPAQUE `ReadOnlyMemorySlice<Byte>?` (§8)**: legacy `ENAM` struct contains 3 float RGBs at Tint offset |
| `IMGS` | `TNAM\Color` (`wbFloatColors`, `wbDefinitionsTES5.pas:5757`) | `Clamp([0, 255])`, scale `255`, `0` digits | `IImageSpaceTintGetter.Color` (`ImageSpaceTint_Generated.cs:468`) | `Color` (`NoAlphaFloat`, already `byte` RGB) |
| `MATT` | `CNAM` `Havok Display Color` (`wbFloatColors`, `wbDefinitionsTES5.pas:6218`) | `Clamp([0, 255])`, scale `255`, `0` digits | `IMaterialTypeGetter.HavokDisplayColor` (`MaterialType_Generated.cs:722`) | `Color?` (`NoAlphaFloat`) |
| `MATO` | `DATA\Single Pass Color` (`wbFloatColors`, `wbDefinitionsTES5.pas:7459`) | `Clamp([0, 255])`, scale `255`, `0` digits | `IMaterialObjectGetter.SinglePassColor` (`MaterialObject_Generated.cs:1052`) | `Color` (`NoAlphaFloat`) |
| `NPC_` | `QNAM` `Texture lighting` (`wbFloatColors`, `wbDefinitionsTES5.pas:8440`) | `Clamp([0, 255])`, scale `255`, `0` digits | `INpcGetter.TextureLighting` (`Npc_Generated.cs:3141`) | `Color?` (`NoAlphaFloat`) |
| `LENS` | `LFSD\Tint` (`wbFloatColors`, `wbDefinitionsTES5.pas:10239`) | `Clamp([0, 255])`, scale `255`, `0` digits | `ILensFlareSpriteDataGetter.Tint` (`LensFlareSpriteData_Generated.cs:637`) | `Color` (`NoAlphaFloat`) |
| `VOLI` | `ENAM`/`FNAM`/`GNAM` `Colors` (`wbRFloatColors`, `wbDefinitionsTES5.pas:10219`) | `Clamp([0, 255])`, scale `255`, `0` digits | `IVolumetricLightingGetter.ColorR`, `.ColorG`, `.ColorB` (`VolumetricLighting_Generated.cs:900-902`) | **`Single?` (RAW!)** — comparator MUST apply `Round(Clamp(v * 255, 0, 255), 0)` |
| `REFR` | `XPRM\Color` (`wbFloatRGBA`, `wbDefinitionsTES5.pas:9641`) | `Clamp([0, 255])`, scale `255`, `0` digits (R, G, B, **Alpha**) | `IPlacedPrimitiveGetter.Color` (`NoAlphaFloat`, `PlacedPrimitive_Generated.cs:536`) + **`IPlacedPrimitiveGetter.Unknown`** (`Single`, `537` = **Alpha**!) | **SPLIT**: `Color` is RGB bytes; **`Unknown` is live Alpha float** — comparator MUST apply `Round(Clamp(Unknown * 255, 0, 255), 0)`! |
| `IMAD` | `TNAM` (`Tint`), `NAM3` (`Fade`) (`wbColorInterpolator` -> `wbFloatRGBA`, `wbDefinitionsCommon.pas:8527`) | `Clamp([0, 255])`, scale `255`, `0` digits | `IImageSpaceAdapterGetter.TintColor`, `.FadeColor` -> `IColorFrameGetter.Color` (`ColorFrame_Generated.cs:468`) | `Color` (`AlphaFloat`) |

#### 2.3 Every `wbFloat` with Non-Default `aScale <> 1.0` or `aDigits >= 0` Active in `gmSSE`
*(Excluding the `wbFloatColors`/`wbRFloatColors`/`wbFloatRGBA` channels already tabulated in §2.2.)*

| Record | xEdit Subrecord / Field & `file:line` | `aScale` | `aDigits` | Mutagen `I*Getter` Property & `file:line` | Mutagen Already Scales? | Comparator Rule |
|---|---|---|---|---|---|---|
| `ACHR` | `XRDS` `Radius` (`wbDefinitionsTES5.pas:3244`) | `1` | `2` | `IPlacedNpcGetter.Radius` (`PlacedNpc_Generated.cs:1834`) | No | Round to `2` decimals |
| `REFR` | `XRDS` `Radius` (`wbDefinitionsTES5.pas:9690`) | `1` | `2` | `IPlacedObjectGetter.Radius` (`PlacedObject_Generated.cs:3374`) | No | Round to `2` decimals |
| `SMQN` | `RNAM` `Hours until reset` (`wbDefinitionsTES5.pas:7082`) | `1/24` | default (`6`) | `IStoryManagerQuestGetter.HoursUntilReset` (`StoryManagerQuest_Generated.cs:521`, `StoryManagerNodes.xml` `div="24"`) | **YES** (already `/ 24`!) | Compare directly with default `6`-digit float tolerance (do NOT divide by 24 again!) |
| `MOVT` | `SPED`: `Left/Right/Forward/Back` × `Walk/Run` (8 fields, `wbDefinitionsTES5.pas:7473-7480`) | `1` | `2` | `IMovementTypeGetter.LeftWalk` .. `.BackRun` (`MovementType_Generated.cs:995-1002`) | No | Round to `2` decimals |
| `MOVT` | `SPED`: `Rotate In Place Walk`, `Rotate In Place Run`, `Rotate while Moving Run` (`7481-7483`) | `180/pi` | `2` | `IMovementTypeGetter.RotateInPlaceWalk`, `.RotateInPlaceRun`, `.RotateWhileMovingRun` (`MovementType_Generated.cs:1003-1005`) | No (raw radians) | Multiply by `180/pi`, round to `2` decimals (note `RotateWhileMovingRun` is `wbFromVersion(28)`) |
| `MOVT` | `INAM`: `Directional`, `Rotation Speed` (`7486`, `7488`) | `180/Pi` | `4` | `IAnimationChangeThresholdsGetter.Directional`, `.RotationSpeed` (on `IMovementTypeGetter.AnimationChangeThresholds`, `MovementType_Generated.cs:1006`) | No (raw radians) | Multiply by `180/Pi`, round to `4` decimals |
| `MOVT` | `INAM`: `Movement Speed` (`7487`) | `1` | `4` | `IAnimationChangeThresholdsGetter.MovementSpeed` | No | Round to `4` decimals |
| `LIGH` | `DATA`: `Falloff Exponent` (`7947`), `FOV` (`7948`), `Near Clip` (`7952`), `Intensity Amplitude` (`7957`), `Movement Amplitude` (`7958`), `Weight` (`7961`); `FNAM` `Fade Value` (`7963`) | `1` | `4` | `ILightGetter.FalloffExponent`, `.FOV`, `.NearClip`, `.FlickerIntensityAmplitude`, `.FlickerMovementAmplitude`, `.Weight`, `.FadeValue` (`Light_Generated.cs:1448-1456`) | No | Round to `4` decimals (plus `FOV` `[0.001,160]` & `FadeValue` `[0,10]` clamping, and `DontShow` guards §4) |
| `LIGH` | `DATA\Flicker Effect\Period` (`7956`) | `0.01` | `4` | `ILightGetter.FlickerPeriod` (`Light_Generated.cs:1451`) | No | Multiply by `0.01`, round to `4` decimals (also `wbLIGHFlickerDontShow` §4) |
| `REFR` | `XPRM\Bounds` (`X`, `Y`, `Z`, `wbDefinitionsTES5.pas:9636-9638`) | `2` | `4` | `IPlacedPrimitiveGetter.Bounds` (`PlacedPrimitive_Generated.cs:535`, `PlacedPrimitive.cs:22-24,44-46`) | **YES** (already `* 2`!) | Round each component to `4` decimals (do NOT multiply by 2 again!) |
| `REFR` | `XOCP` (`Occlusion Plane Data`) & `XPTL` (`Room Portal (unused)`): `Width`, `Height` (`wbSizePosRot`, `wbDefinitionsCommon.pas:6933-6934`) | `2` | default (`6`) | `IBoundingGetter.Width`, `.Height` (`IPlacedObjectGetter.OcclusionPlane` & `.RoomPortal`, `PlacedObject_Generated.cs:3364,3366`) | **NO** (`Bounding.xml` reads raw `Single`!) | Multiply by `2` before default `6`-digit float comparison |
| `WRLD` | `ONAM`: `Cell X/Y/Z Offset` (`wbWorldMapOffset`, `wbDefinitionsCommon.pas:10178,10181,10186`) | `0.01` | default (`6`) | `IWorldspaceGetter.WorldMapCellOffset` (`Worldspace_Generated.cs:2024`, `P3Float`) | **NO** (raw `P3Float`!) | Multiply each component by `0.01` before `6`-digit comparison |
| `WRLD` | `NAM0` (`ObjectBoundsMin`) & `NAM9` (`ObjectBoundsMax`): `X`, `Y` (`wbWorldObjectBounds`, `wbDefinitionsCommon.pas:10254,10257,10268,10271`) | `1/4096` (`gmSSE` branch; `1/100` is FO76/SF) | default (`6`) | `IWorldspaceGetter.ObjectBoundsMin`, `.ObjectBoundsMax` (`Worldspace_Generated.cs:2027-2028`, `Worldspace.cs:37-49,169-179`) | **YES** (already `/ 4096`!) | Compare directly with `6`-digit float tolerance (do NOT divide by 4096 again!) |

*(Mutagen integer-backed floats verified via XML `div=` in `sec2_mutagen_float_xml.txt`: `ARMO.ArmorRating` `/100`, `INFO.ENAM.ResetHours` `/65535*24`, `MUSC.PNAM.DuckingDecibel` `/100`, `SNCT.DefaultMenuVolume` & `.StaticVolumeMultiplier` `/65535`, `NPC_.TintLayer.InterpolationValue` `/100` — all map to xEdit `wbInteger` with `wbDiv`/`wbDivF`, audited completely in §7.2.)*


---

### A.3 `wbUnused`, `dfZeroSortKey`, Literal `'Unused'`, Flag Padding & Mutagen Suspect Property Reverse Audit (`gmSSE`)

In xEdit (`TES5Edit/Core/wbInterface.pas:13680-13730`), `wbUnused(...)` creates a definition named `'Unused'` (`ndUnused := True`, `ConflictPriority := cpIgnore`, `DontShow := wbHideUnused = True`). Crucially, **not everything named `Unknown*` or `Unused*` in Mutagen is `wbUnused` in xEdit**, and **several fields with innocent names in Mutagen contain hidden `wbUnused` bytes or literal `'Unused'` containers**.

#### 3.1 Active `wbUnused` & `wbNull` Definitions in `gmSSE`
Mechanically audited from `TES5Edit/Core/wbDefinitionsTES5.pas` (106 hits; excluding dead `IsFO4Plus`/`IsTES4`/`IsFO3` branches and obsolete unreferenced `wbBODT` at line 2332) and `TES5Edit/Core/wbDefinitionsCommon.pas` (15 raw hits -> 11 active in `gmSSE`; `wbIdleAnimation` line 8966 is `IsFO3`, `wbLeveledListEntry` line 9129 & `wbOwnership` lines 9431, 9433 are `IsFO4Plus`).

##### 3.1.1 Widened / Composite Mutagen Properties Containing Hidden `wbUnused` Bytes (CRITICAL BIT-MASK / SLICE RULES)
These Mutagen properties bundle **LIVE `cpNormal` bits/bytes together with `wbUnused` padding bytes** inside a single property. Blind equality fails on garbage padding; blind ignoring misses real edits!

| Record | xEdit Subrecord & `file:line` | xEdit Byte Layout | Mutagen `I*Getter` Property & XML Location | Required Comparator Mask / Handling |
|---|---|---|---|---|
| `ARMA`, `ARMO`, `RACE` | `BODT` (`wbBODTBOD2`, `wbDefinitionsTES5.pas:2348-2376`) | `[u8 Flags (LIVE), wbUnused(3)]` (only for `FormVersion < 44`) | `IBodyTemplateGetter.Flags` (`BodyTemplate.xml:10`, `byteLength="4"`) | Mask to low byte only: `((uint)Flags & 0xFF)` (ignore upper 24 bits) |
| `CELL` | `XCLC` (`wbCellGrid`, `wbDefinitionsCommon.pas:8745-8746`) | `[u8 Land Flags (bits 0..3 named, aUnknownIsUnused=True), wbUnused(3)]` | `ICellGridGetter.Flags` (`Cell.xml:74`, `byteLength="4"`) | Mask to bits 0..3 only: `((uint)Flags & 0x0F)` (ignore bits 4..31) |
| `EFSH` | `DATA` bytes 0..3 (`wbDefinitionsTES5.pas:4851-4862`) | `[u8 Flags (Unused) (LIVE cpNormal!), wbUnused(3)]` | `IEffectShaderGetter.Unknown` (`EffectShader.xml:12`, `Int32`) | Mask to low byte only: `(Unknown & 0xFF)` (byte 0 is LIVE!) |
| `EFSH` | `DATA` final 4 bytes (`wbDefinitionsTES5.pas:4992-4993`) | `[u16 Scene Graph Emit Depth Limit (unused) (LIVE cpNormal!), wbUnused(2)]` | `IEffectShaderGetter.SceneGraphEmitDepthLimit` (`EffectShader.xml:117`, `UInt32`) | Mask to low 16 bits only: `(val & 0xFFFF)` (ignore upper 16 bits) |
| `IMAD` | `DNAM` DoF bytes (`wbDefinitionsTES5.pas:5827-5837`) | `[u8 DoF-UseTarget (LIVE), u8 DoF Flags (bits 0..5 LIVE), wbUnused(2)]` | `IImageSpaceAdapterGetter.DepthOfFieldFlags` (`ImageSpaceAdapter.xml:13`, `byteLength="4"`) | Mask to low 16 bits: `((uint)val & 0xFFFF)` (ignore upper 16 bits `wbUnused(2)`) |
| `PERK` | `DATA` Quest+Stage (`wbDefinitionsTES5.pas:5926-5930`) | `[FormID Quest, u16 Quest Stage (LIVE), wbUnused(2)]` | `IPerkQuestEffectGetter.Stage` (`Byte`) + `.Unknown` (`ByteArray(3)`, `Perk.xml:40-41`) | **BYTE 0 of `Unknown` is HIGH BYTE of `u16 Quest Stage` (LIVE!)**; compare `Stage | (Unknown[0] << 8)` and IGNORE `Unknown[1..2]`! |
| `QUST` | `QSTA` (`wbDefinitionsTES5.pas:8764-8765`) | `[u8 Compass Marker Ignores Locks (LIVE), wbUnused(3)]` | `IQuestTargetGetter.Flags` (`Quest.xml:190`, `byteLength="4"`) | Mask to low byte only: `((uint)Flags & 0xFF)` (ignore upper 24 bits) |
| `REFR` | `TNAM` Map Marker (`wbDefinitionsTES5.pas:9872-9873`) | `[u8 Type (LIVE), wbUnused(1)]` | `IMapMarkerGetter.Type` (`PlacedObject.xml:164`, `byteLength="2"`) | Mask to low byte only: `((ushort)Type & 0xFF)` (ignore high byte) |
| `WATR` | `DNAM` bytes 48..67 (`wbDefinitionsTES5.pas:10353-10360`) | `[u8 Texture Blend (LIVE), wbUnused(3), 4×float Rain Simulator (LIVE!)]` | `IWaterGetter.Unknown3` (`Water.xml:29`, `ByteArray(20)`) | Compare byte `0` (`u8`) and bytes `4..19` as 4 `Single`s; **IGNORE bytes `1..3` (`wbUnused(3)`)** |
| `FLOR`, `FURN` | `PNAM` `Marker Color (Unused)` (`wbDefinitionsTES5.pas:5133, 10202`) | `wbByteColors`: `[u8 R, u8 G, u8 B, wbUnused(1)]` | `IFloraGetter.PNAM`, `IFurnitureGetter.PNAM` (`ReadOnlyMemorySlice<Byte>?`) | Compare bytes `0..2` (RGB); **IGNORE byte `3` (`wbUnused(1)`)** |
| **36 `Color` props** (13 types) | Every `wbByteColors` (`wbDefinitionsCommon.pas:7014, 7029`) | `[u8 R, u8 G, u8 B, wbUnused(1)]` | **36 of 42** Mutagen `<Color binaryType="Alpha">` properties (see §3.1.2 below!) | Compare `.R`, `.G`, `.B` ONLY; **IGNORE `.A`**! |

##### 3.1.2 The 42 Mutagen `<Color binaryType="Alpha">` Properties: 36 `wbByteColors` (IGNORE `.A`) vs 6 `wbByteRGBA` (COMPARE `.A`)
- **COMPARE `.A` (`wbByteRGBA` — ONLY 6 properties in `gmSSE`)**:
  1. `IKeywordGetter.Color` (`KYWD.CNAM`, `wbDefinitionsTES5.pas:5232`)
  2. `ILocationReferenceTypeGetter.Color` (`LCRT.CNAM`, `wbDefinitionsTES5.pas:5237`)
  3. `IActionRecordGetter.Color` (`AACT.CNAM`, `wbDefinitionsTES5.pas:5242`)
  4. `ILocationGetter.Color` (`LCTN.CNAM`, `wbDefinitionsTES5.pas:6429`)
  5. `IColorRecordGetter.Color` (`CLFM.CNAM`, `wbDefinitionsTES5.pas:7637`)
  6. `ITintLayerGetter.Color` (`NPC_.TINC`, `wbDefinitionsTES5.pas:8471`)
- **IGNORE `.A` (`wbByteColors` trailing `wbUnused(1)` — ALL OTHER 36 `<Color binaryType="Alpha">` properties)**:
  - `IAmbientColorsGetter`: `DirectionalXPlus`, `DirectionalXMinus`, `DirectionalYPlus`, `DirectionalYMinus`, `DirectionalZPlus`, `DirectionalZMinus`, `Specular` (7 props, `Common Subrecords/AmbientColors.xml:5-12`; used on `CELL`, `LGTM`, `WTHR`)
  - `IDecalGetter.Color` (`IPCT`/`TXST.DODT`, `Common Subrecords/Decal.xml:15`)
  - `IActivatorGetter.MarkerColor` (`ACTI.PNAM`, `Major Records/Activator.xml:13`)
  - `ICellLightingGetter`: `AmbientColor`, `DirectionalColor`, `FogNearColor`, `FogFarColor` (4 props, `Cell.xml:79-91`)
  - `ICollisionLayerGetter.DebugColor` (`COLL.FNAM`, `CollisionLayer.xml:7`)
  - `IEffectShaderGetter`: `FillColorKey1`, `EdgeEffectColor`, `ColorKey1`, `ColorKey2`, `ColorKey3`, `EdgeColor`, `FillColorKey2`, `FillColorKey3` (8 props, `EffectShader.xml:16-95`)
  - `ILightGetter.Color` (`LIGH.DATA`, `Light.xml:15`)
  - `ILightingTemplateGetter`: `AmbientColor`, `DirectionalColor`, `FogNearColor`, `FogFarColor` (4 props, `LightingTemplate.xml:7-19`)
  - `ILinkedReferenceColorGetter`: `Start`, `End` (`ACHR.XCLP`, `PlacedNpc.xml:48-49`)
  - `IRegionGetter.MapColor` (`REGN.RCLR`, `Region.xml:5`)
  - `IWaterGetter`: `ShallowColor`, `DeepColor`, `ReflectionColor` (3 props, `Water.xml:26-28`)
  - `IWeatherColorGetter`: `Sunrise`, `Day`, `Sunset`, `Night` (`WTHR.NAM0`/`PNAM`/`NAM2`/`NAM3`, 4 props, `Weather.xml:107-110`)

*(Note: `IWeatherGetter.LightningColor` uses `binaryType="NoAlpha"`, so `.A` is already absent/constant.)*

##### 3.1.3 Standalone `wbUnused` / `wbNull` Fields Mapped to Mutagen
- `wbNull := wbUnused(-255)` (`wbDefinitionsTES5.pas:2184, 2696`): `VMAD` script property `Type == 0` (`None`) -> Mutagen `ScriptProperty` base class has no value payload.
- `wbCOED` (`wbDefinitionsTES5.pas:2197`): `wbUnused(4)` when `Owner` is Null/neither `NPC_` nor `FACT` -> `IUntypedOwnerGetter.VariableData` (`ExtraData.xml:25`, IGNORE when `Owner` is `IUntypedOwnerGetter`).
- `wbScriptPropertyObject` (`wbDefinitionsTES5.pas:2634, 2651`): `wbUnused(2)` (both v1 & v2) -> `IScriptObjectPropertyGetter.Unused` (`UInt16`, IGNORE).
- `wbPLDT` (`wbDefinitionsTES5.pas:2974`) & `wbPLVD` (`2994`): `wbUnused(4)` when `Location.Type == 7` (Interrupt) — plus Types `{2, 3, 10, 11, 12}` are `cpIgnore` (`wbDefinitionsTES5.pas:2969-2979, 2989-2999`); Mutagen parses `IPackageDataLocationGetter` / `IPackageTarget*` subtypes (`LocationTargetRadius` types `NearPackageStart`, `NearEditorLocation`, `Interrupt`, etc. carry no live target payload).
- `wbXESP` (`wbDefinitionsTES5.pas:3070`): `wbUnused(3)` -> `IEnableParentGetter.Unknown` (`ByteArray(3)`, IGNORE).
- `wbConditions` `CTDA` (`wbDefinitionsTES5.pas:3977, 3983`): `wbUnused(3)` -> `IConditionGetter.Unknown1` (`ByteArray(3)`, IGNORE); `wbUnused(2)` -> `IConditionGetter.Unknown2` (`UInt16`, IGNORE).
- `BOOK.DATA` (`wbDefinitionsTES5.pas:4253, 4255`): `wbUnused(2)` -> `IBookGetter.Unused` (`UInt16`, IGNORE); `wbUnused(4)` (`Teaches` branch 0 when neither `Teaches Skill` nor `Teaches Spell` bit is set) -> `IBookGetter.Teaches` (`null` / `IBookTeachesNothingGetter.RawContent`, IGNORE).
- `IMGS.DNAM` (`wbDefinitionsTES5.pas:5763`): `wbUnused(2)` -> `IImageSpaceDepthOfFieldGetter.Unknown` (`Int16`, IGNORE).
- `LCTN.ACEP` / `LCEP` (`wbDefinitionsTES5.pas:6405, 6418`): `wbUnused(3)` inside `IEnableParentReferenceGetter.Grid` (entire subrecord is `cpBenign`; Mutagen mis-typed `[u8 Flags, wbUnused(3)]` as `P2Int16 Grid`!).
- `LGTM.DATA` (`wbDefinitionsTES5.pas:6987`): `wbFromVersion(34, wbUnused(4))` -> `ILightingTemplateGetter.Unknown` (`Int32`, IGNORE).
- `SOPM.CNAM` (`wbDefinitionsTES5.pas:7579`): `wbUnused(CNAM, 0)` -> `ISoundOutputModelGetter.CNAM` (`ReadOnlyMemorySlice<Byte>?`, IGNORE!). *(Warning: `SOPM.FNAM` & `SOPM.SNAM` at lines 7574, 7580 are `wbUnknown`, NOT `wbUnused` -> LIVE `cpNormal`!)*
- `SOPM.ANAM` (`wbDefinitionsTES5.pas:7598`): `wbUnused(4)` -> `ISoundOutputAttenuationGetter.Unknown` (`Int32`, IGNORE). *(Warning: `ISoundOutputAttenuationGetter.Unknown2` at line 7602 is `wbByteArray('Unknown', 3)` -> LIVE `cpNormal`!)*
- `GRAS.DATA` (`wbDefinitionsTES5.pas:7667, 7669, 7689`): `wbUnused(1)`, `wbUnused(2)`, `wbUnused(3)` -> `IGrassGetter.Unknown` (`Byte`), `.Unknown2` (`UInt16`), `.Unknown3` (`ByteArray(3)`) (all 3 IGNORE).
- `INFO.TRDT` (`wbDefinitionsTES5.pas:7799, 7801, 7804`): `wbUnused(4)`, `wbUnused(3)`, `wbUnused(3)` -> `IDialogResponseGetter.Unknown` (`Int32`), `.Unknown2` (`ByteArray(3)`), `.Unknown3` (`ByteArray(3)`) (all 3 IGNORE).
- `MGEF.DATA` (`wbDefinitionsTES5.pas:8129`): `wbUnused(2)` -> `IMagicEffectGetter.Unknown1` (`UInt16`, IGNORE).
- `NPC_.PRKR` (`wbDefinitionsTES5.pas:8357`): `wbUnused(3)` -> `IPerkPlacementGetter.Fluff` (`ByteArray(3)`, IGNORE).
- `NPC_.SNAM` (`wbDefinitionsCommon.pas:8856`): `wbUnused(3)` -> `IRankPlacementGetter.Fluff` (`ByteArray(3)`, IGNORE).
- `NPC_.DNAM` (`wbDefinitionsTES5.pas:8419, 8422`): `wbUnused(2)` -> `IPlayerSkillsGetter.Unused` (`UInt16`, IGNORE); `wbUnused(3)` -> `IPlayerSkillsGetter.Unused2` (`ByteArray(3)`, IGNORE).
- `PACK.PSDT` (`wbDefinitionsTES5.pas:8532`): `wbUnused(3)` -> `IPackageGetter.Unknown3` (`ByteArray(3)`, IGNORE).
- `PACK.PFO2` (`wbDefinitionsTES5.pas:8617`): `wbUnused(3)` -> `IPackageFlagsOverrideGetter.Unknown` (`ByteArray(3)`, IGNORE).
- `RACE` Body Data (`wbBodyParts`, `wbDefinitionsTES5.pas:9274`): `wbUnused(INDX, 0)` -> `IBodyDataGetter.Index` (`Race.xml:178`, **NON-OBVIOUS NAME** — MUST IGNORE!).
- `REFR.XLOC` (`wbDefinitionsTES5.pas:9813, 9816, 9817`): `wbUnused(3)` -> `ILockDataGetter.Unused` (`ByteArray(3)`, IGNORE); `wbUnused(3)` + `wbUnused(8)` -> `ILockDataGetter.Unused2` (`ByteArray(11)`, IGNORE).
- `REFR.XNDP` (`wbDefinitionsTES5.pas:9826`): `wbUnused(2)` -> `INavigationDoorLinkGetter.Unused` (`Int16`, IGNORE).
- `REGN.RDAT` (`wbDefinitionsTES5.pas:9907`): `wbUnused(2)` -> skipped internally by Mutagen `RegionData` `HeaderLogic` (not exposed on `IRegionDataGetter`).
- `STAT.DNAM` (`wbDefinitionsTES5.pas:10106`, `IsSSE`): `wbUnused(3)` -> `IStaticGetter.Unused` (`ByteArray(3)`, IGNORE).
- `RGDL.DATA` (`wbDefinitionsTES5.pas:10260, 10268, 10303`): `wbUnused(4)`, `wbUnused(1)`, `wbUnused(1)` — `RGDL` is **MISSING IN MUTAGEN** (§8).
- `WEAP.DNAM` (`wbDefinitionsTES5.pas:10477, 10490`): `wbUnused(3)` -> `IWeaponDataGetter.Unused` (`ByteArray(3)`, IGNORE); `wbUnused(2)` -> `IWeaponDataGetter.Unused2` (`Int16`, IGNORE).
- `WEAP.CRDT` (`wbDefinitionsTES5.pas:10546, 10550, 10555`, `IsSSE`): `wbUnused(2)` -> `ICriticalDataGetter.Unused` (`Int16`), `wbUnused(7)` -> `.Unused2` (`ByteArray(3)`) + `.Unused3` (`Int32`), `wbUnused(4)` -> `.Unused4` (`Int32`) (all 4 IGNORE).
- `WTHR.DATA` (`wbDefinitionsTES5.pas:10589`): `wbUnused(2)` -> `IWeatherGetter.Unknown` (`UInt16`, IGNORE).
- `LAND.VHGT` (`wbDefinitionsCommon.pas:9039`): `wbUnused(3)` -> `ILandscapeVertexHeightMapGetter.Unknown` (`P3UInt8`, IGNORE).
- `LAND.BTXT` / `ATXT` (`wbDefinitionsCommon.pas:9052, 9066`): `wbUnused(1)` -> `ILayerHeaderGetter.Unused` (`Byte`, IGNORE).
- `LAND.VTXT` (`wbDefinitionsCommon.pas:9080`): `wbUnused(2)` -> `IAlphaLayerDataGetter.Unused` (`UInt16`, IGNORE).
- `LVLI` / `LVLN` / `LVSP` `LVLO` (`wbDefinitionsCommon.pas:9122, 9127`): `wbUnused(2)` & `wbUnused(2)` -> `ILeveledItemEntryDataGetter` / `ILeveledNpcEntryDataGetter` / `ILeveledSpellEntryDataGetter` `.Unknown` (`Int16`) & `.Unknown2` (`Int16`) (all 6 IGNORE).
- `wbRagdoll` (`ACHR`/`REFR.XRGD`, `wbDefinitionsCommon.pas:9471`): `wbUnused(3)` at bytes `1..3` of every 28-byte bone struct inside opaque `RagdollData` (`ReadOnlyMemorySlice<Byte>?`) -> IGNORE bytes `1..3` of each 28-byte chunk!
- Legacy CK script leftover `wbUnused(SCHR/SCDA/SCTX/QNAM/SCRO/TNAM, 0)` blocks (`ACHR` 5×, `SCEN` 25×, `INFO` 2×, `PACK` 13×, `QUST` 3× — lines `3224-3228, 7242-7255, 7355-7380, 7818-7819, 8634-8666, 8737-8739`): all wrapped in `wbRStruct('Unused', ...).SetDontShow(wbNeverShow)` -> IGNORE!

#### 3.2 Literal `'Unused'` Containers & Fields (`ndUnused = True`, `cpIgnore`, `DontShow = True`)
Because `TwbNamedDef.Create` (`wbInterface.pas:13680-13684`) marks ANY definition whose exact name is `'Unused'` as `ndUnused := True` + `cpIgnore` + `DontShow := wbHideUnused`, **all of the following are COMPLETELY IGNORED along with their entire subtrees**:

| Record | xEdit Def & `file:line` | Mutagen `I*Getter` Property | Comparator Action |
|---|---|---|---|
| `LGTM` | `DATA`: `wbAmbientColors('Unused')` (`wbDefinitionsTES5.pas:6980`) | `ILightingTemplateGetter.AmbientColors` (`LightingTemplate.xml:17` — **NOT** `DirectionalAmbientColors` (`DALC`)!) | **IGNORE ENTIRE SUBSTRUCT** (non-obvious name trap!) |
| `WTHR` | `NAM0[2]`: `wbWeatherTimeOfDay('Unused')` (`wbDefinitionsCommon.pas:9774`) | `IWeatherGetter.UnknownColor` (`Weather_Generated.cs:3136`) | **IGNORE ENTIRE SUBSTRUCT** |
| `IMAD` | `DNAM`: 10× `wbIMADMultAddCount('Unused')` (`wbDefinitionsTES5.pas:5799-5807, 5813`) + 10× `wbTimeInterpolatorsMultAdd(_08..10/_14, _48..50/_54, 'Unused')` (`5869-5877, 5883`, `wbDefinitionsCommon.pas:9620`) | `IImageSpaceAdapterGetter`: `Unknown08..Unknown10`, `Unknown48..Unknown50`, `Unknown14`, `Unknown54` (20 `IReadOnlyList<IKeyFrameGetter>?` lists!) | **IGNORE ALL 20 LISTS** |
| `NPC_` | `wbAIDT`: `wbInteger('Unused', itU8, nil, nil, cpIgnore)` (`wbDefinitionsTES5.pas:4576`) | `IAIDataGetter.Unused` (`Byte`) | **IGNORE** |
| `MGEF` | `DATA\Assoc. Item` union branch `0`: `wbFormIDCk('Unused', [NULL])` (`wbDefinitionsTES5.pas:8116`) | `IMagicEffectGetter.AssociatedItem` when `wbMGEFAssocItemDecider == 0` (archetypes without an associated item, see §7.4) | **IGNORE `AssociatedItem`** when archetype resolves to decider branch `0`! |
| `NAVI` | `NVMI\Optional Island Data` branch `0`: `wbStruct('Unused', [wbEmpty('Unused')])` (`wbDefinitionsTES5.pas:5611`) | `INavigationMapInfoGetter.Island == null` | Already `null` in Mutagen |
| `ACHR`, `INFO`, `PACK`, `QUST`, `SCEN`, `REFR` | Legacy CK script leftover `wbRStruct('Unused', ...)` / `wbRArray('Unused', ...)` / `wbByteArray(SCHR/SCTX, 'Unused', ...)` (`wbDefinitionsTES5.pas:3223, 7241, 7250, 7354, 7366, 7375, 7816-7817, 8633, 8647, 8661, 8736, 9849-9850`) | `ISceneGetter.Unused`/`.Unused2`, `IScenePhaseGetter.Unused`/`.Unused2`, `ISceneActionGetter.Unused`, `IDialogResponsesGetter.UnknownData` (plus dropped by Mutagen on `ACHR`/`PACK`/`QUST`/`REFR`) | **IGNORE ALL** |
| All 39+ model types | `wbModelInfo` (`MODT`/`MO*T`/`DMDT` `wbDefinitionsCommon.pas:9347-9365`): branches 0/1/2/3 `wbEmpty('Unused')` / `wbByteArray('Unused')` when `DecodeTextureHashes` / FormVersion `< 40` | `IModelGetter.Data` (`ReadOnlyMemorySlice<Byte>?`) | See §4.3 & §8: `MODT` texture hash comparison rules! |

*(WARNING: Fields whose name merely **contains** `(Unused)` or `(unused)` — such as `EFSH.DATA` `'Flags (Unused)'` & `'Scene Graph Emit Depth Limit (unused)'`, `FLOR.PNAM`/`FURN.PNAM` `'Marker Color (Unused)'`, `WATR.DNAM` `'Wind Velocity (Unused)'`..`'Rain Simulator (Unused)'`, `WATR.GNAM` `'Related Waters (Unused)'`, `WTHR.ONAM` `'Old Cloud Speeds (Unused)'`, `SCEN.DNAM` `'Death Pause (unused)'` — are **NOT** literal `'Unused'` and remain **LIVE `cpNormal`** unless explicitly marked `cpIgnore`!)*

#### 3.3 Every `dfZeroSortKey` in `gmSSE` (9 Definitions)
In `TES5Edit/Core/wbInterface.pas:14149-14155`, `dfZeroSortKey` forces `ToSortKey` to return a zero-filled key of length `Size` (so the field never distinguishes elements during sort-key matching in addition to carrying `cpIgnore`). All **9** active usages in `gmSSE` are inside `CTDA` conditions:
1. **`wbConditionParameters[1]`** (`wbDefinitionsTES5.pas:3909`): `wbByteArray('None', 4, cpIgnore).IncludeFlag(dfZeroSortKey)` -> maps to **1,385** Mutagen `IConditionDataGetter` unused-parameter properties (`FirstUnusedIntParameter`: 212, `FirstUnusedStringParameter`: 401, `SecondUnusedIntParameter`: 373, `SecondUnusedStringParameter`: 399).
2. **`wbConditionVATSValueParameters` slots `{7, 8, 11, 12, 13, 14, 16, 17}`** (`wbDefinitionsTES5.pas:3867-3877`, 8 entries, all `wbByteArray('Unknown', 4, cpIgnore).IncludeFlag(dfZeroSortKey)`) -> map to `Unused` (`Int32`) on:
   - `IGetVATSValueIsSuccessConditionDataGetter` (7)
   - `IGetVATSValueIsCriticalConditionDataGetter` (8)
   - `IGetVATSValueIsFatalConditionDataGetter` (11)
   - `IGetVATSValueExplodePartConditionDataGetter` (12)
   - `IGetVATSValueDismemberPartConditionDataGetter` (13)
   - `IGetVATSValueCripplePartConditionDataGetter` (14)
   - `IGetVATSValueIsStrangerConditionDataGetter` (16)
   - `IGetVATSValueIsParalyzingPalmConditionDataGetter` (17)
   *(Slot `{4}` `wbDefinitionsTES5.pas:3850` -> `IGetVATSValueTargetDistanceConditionDataGetter.Unused` also carries `cpIgnore` without `dfZeroSortKey` -> still **IGNORE**.)*

#### 3.4 Flags with `aUnknownIsUnused = True` (`gmSSE`, 15 Active Definitions)
When `wbFlags(..., aUnknownIsUnused = True)` is set (`TES5Edit/Core/wbInterface.pas:19260-19272`), **every unnamed bit is added to `flgUnusedMask` and ignored in BOTH Path A and Path B**:

| Record(s) | xEdit Field & `file:line` | Valid Named Bit Mask (Compare ONLY These Bits!) | Mutagen `I*Getter` Property |
|---|---|---|---|
| `PARW`, `PBAR`, `PBEA`, `PCON`, `PFLA`, `PGRE`, `PHZD`, `PMIS` | Record Flags (`wbDefinitionsTES5.pas:2124`) | `wbFlagsList([7,10,11,28,29,30], True, True)` + base `wbFlagsList` bits (see §4.4) | `IAPlacedTrapGetter.MajorRecordFlagsRaw` |
| `ACHR` | Record Flags (`wbDefinitionsTES5.pas:3201`) | `wbFlagsList([9,10,11,15,25,29], True, True)` + base `wbFlagsList` bits (see §4.4) | `IPlacedNpcGetter.MajorRecordFlagsRaw` |
| `TES4` | Record Flags (`wbDefinitionsTES5.pas:10119`) | Bits `{0,1,2,3,4,5,7,8,9(ESL),20(Update)}` | `ISkyrimModHeaderGetter.Flags` (header record, not cleaned) |
| `ARMA`, `ARMO`, `RACE` | `BODT\Flags` (`wbDefinitionsTES5.pas:2348, 2366`) | Bits `0..7` (`0xFF`; bits 0..7 are all named; upper 24 bits in Mutagen are `wbUnused(3)`) | `IBodyTemplateGetter.Flags` (`& 0xFF`) |
| `IPCT`, `TXST` | `DODT\Flags` (`wbDefinitionsTES5.pas:2396`) | Bits `0..3` (`0x0F`: Parallax, Alpha-Blending, Alpha-Testing, No Subtextures) | `IDecalGetter.Flags` (`& 0x0F`) |
| `IDLE` | `DATA\Flags` (`wbDefinitionsTES5.pas:7707`) | Bits `0..3` (`0x0F`: Loose, Sequence, No Attacking, Blocking) | `IIdleAnimationGetter.Flags` (`& 0x0F`) |
| `PACK` | `PKDT\Interrupt Flags` & `PFO2\Set/Clear Interrupt Flags` (`wbDefinitionsTES5.pas:8478`) | Bits `{0..6, 7, 9}` (`0x02FF` — bit 8 and bits 10..15 unnamed -> IGNORE!) | `IPackageGetter.InterruptFlags`, `IPackageFlagsOverrideGetter.SetInterruptFlags` / `.ClearInterruptFlags` (`& 0x02FF`) |
| `RACE` | `MPAV` Brow Morph Flags (`wbDefinitionsTES5.pas:8981`) | Bits `0..20` (`0x001FFFFF`) | `IRaceGetter.HeadData` `AvailableMorphs.Brows` (`& 0x001FFFFF`) |
| `RACE` | `MPAV` Eyes Morph Flags 02 (`wbDefinitionsTES5.pas:9040`) | Bits `0..6` (`0x7F` — EyesType32..38) | `IRaceGetter.HeadData` `AvailableMorphs.Eyes` (second word `& 0x7F`) |
| `RACE` | `VNAM` Equipment Flags (`wbDefinitionsTES5.pas:9429`) | Bits `0..12` (`0x1FFF`) | `IRaceGetter.EquipmentFlags` (`& 0x1FFF`) |
| `WRLD` | `PNAM` `Parent Use Flags` (`wbDefinitionsTES5.pas:10670`) | Bits `{0,1,2,3,4,6}` (`0x5F` — bit 5 and bits 7..15 unnamed -> IGNORE!) | `IWorldspaceGetter.ParentUseFlags` (`& 0x5F`) |
| `WRLD` | `DATA` `Flags` (`wbDefinitionsTES5.pas:10699`) | Bits `{0,1,3,4,5,6,7}` (`0xFB` — bit 2 unnamed -> IGNORE!) | `IWorldspaceGetter.Flags` (`& 0xFB`) |
| `CELL` | `XCLC\Land Flags` (`wbDefinitionsCommon.pas:8325`) | Bits `0..3` (`0x0F`: Hide Quad 1..4; bits 4..7 are empty in SSE!) | `ICellGridGetter.Flags` (`& 0x0F`) |

*(Also note `aFlagsToIgnore` masks on `WEAP.DNAM.Flags` `[1,2,4,6]`, `WEAP.DNAM.Flags2` `[2,8]`, `TACT` record flag `[17]` — tabulated completely in §4.1.)*

#### 3.5 Complete Reverse Audit of ALL 1,570 Mutagen Suspect Properties (+ 2 `Fluff` Properties)
Every `I*Getter` property in `Mutagen.Bethesda.Skyrim` matching `*Unused*`, `*Unknown*`, `*Versioning*`, `*DataTypeState*`, or `*Fluff*` (total **1,572** properties):

- **1,394 `ConditionData` unused parameter properties** (`FirstUnused*`: 613, `SecondUnused*`: 772, `GetVATSValue*.Unused`: 9) -> **ALL IGNORE** (§3.3).
- **31 `*Versioning` / `*DataTypeState` synthetic properties** -> **IGNORE synthetic enum itself** (compare the actual fields using xEdit's `esOptionalAndMissing` semantics, §7.3).
- **11 GRUP / container-header `Unknown*` properties** (`ISkyrimGroupGetter.Unknown`, `ISkyrimListGroupGetter.Unknown`, `ICellBlockGetter.Unknown`, `ICellSubBlockGetter.Unknown`, `IWorldspaceBlockGetter.Unknown`, `IWorldspaceSubBlockGetter.Unknown`, `ICellGetter.UnknownGroupData`/`.PersistentUnknownGroupData`/`.TemporaryUnknownGroupData`, `IDialogTopicGetter.Unknown`, `IWorldspaceGetter.SubCellsUnknown`) -> **IGNORE** (binary GRUP header metadata, not record subrecords).
- **2 `*Fluff*` properties** (`IPerkPlacementGetter.Fluff`, `IRankPlacementGetter.Fluff`) -> **IGNORE** (`wbUnused(3)`).

##### 3.5.1 Complete Disposition of All 27 Non-`ConditionData` `*Unused*` Properties
| Disposition | Count | Exact Mutagen `I*Getter.Property` List | xEdit Verification |
|---|---|---|---|
| **IGNORE** (`wbUnused` / literal `'Unused'`) | **22** | `IAIDataGetter.Unused`, `IAlphaLayerDataGetter.Unused`, `IBookGetter.Unused`, `ICriticalDataGetter.Unused`/`.Unused2`/`.Unused3`/`.Unused4`, `ILayerHeaderGetter.Unused`, `ILockDataGetter.Unused`/`.Unused2`, `INavigationDoorLinkGetter.Unused`, `IPlayerSkillsGetter.Unused`/`.Unused2`, `ISceneActionGetter.Unused`, `ISceneGetter.Unused`/`.Unused2`, `IScenePhaseGetter.Unused`/`.Unused2`, `IScriptObjectPropertyGetter.Unused`, `IStaticGetter.Unused`, `IWeaponDataGetter.Unused`/`.Unused2` | Verified `wbUnused` or literal `'Unused'` (§3.1–§3.2) |
| **LIVE `cpNormal` — DO NOT IGNORE!** | **4** | **`ICellNavmeshParentGetter.UnusedWorldspaceParent`** (`NAVM.NVNM` `Parent World`, `TES5:5474` — LIVE FormID!), **`INavigationMapInfoCellParentGetter.Unused`** (`NAVI.NVMI` `Parent World`, `TES5:5638` — LIVE FormID!), **`IWaterGetter.UnusedNoisemaps`** (`WATR.NNAM` `Old Noise Textures`, `TES5:10315-10319` — LIVE `wbString`s!), **`IWeaponGetter.Unused`** (`WEAP.NNAM` `Embedded Weapon Node`, `TES5:10460` — LIVE `wbString`!) | **CRITICAL TRAPS**: Mutagen misnamed live xEdit fields as `Unused*`! |
| **CONDITIONAL (`DontShow`)** | **1** | **`IPackageBranchGetter.FlagsOverrideUnused`** (`PACK` 2nd `PFO2` subrecord, `TES5:8604`) — LIVE `cpNormal` inside `Procedure Tree` when `PackageTemplate == Null` (`wbPACKTemplateDontShow` hides entire `Procedure Tree` when `PackageTemplate != Null`, §4.2; note inner `PFO2.Unknown` is `wbUnused(3)`). | `22 + 4 + 1 = 27` (100% of `sec3_mutagen_noncond_suspects.txt:1-28`) |

##### 3.5.2 Complete Disposition of All 118 `*Unknown*` Properties
Subtracting the **11** GRUP/header `Unknown*` properties listed above leaves **107** record/subrecord `*Unknown*` properties:

| Disposition | Count | Exact Mutagen `I*Getter.Property` List | xEdit Verification |
|---|---|---|---|
| **IGNORE** (`wbUnused` / literal `'Unused'` / `wbNeverShow`) | **45** | `IConditionGetter.Unknown1`, `.Unknown2` (2); `IDialogResponseGetter.Unknown`, `.Unknown2`, `.Unknown3` (3); `IDialogResponsesGetter.UnknownData` (1, `INFO` `wbRArray('Unused')`); `IEnableParentGetter.Unknown` (1); `IGrassGetter.Unknown`, `.Unknown2`, `.Unknown3` (3); `IImageSpaceAdapterGetter.Unknown08..Unknown10`, `Unknown48..Unknown50`, `Unknown14`, `Unknown54` (20, literal `'Unused'`); `IImageSpaceDepthOfFieldGetter.Unknown` (1); `ILandscapeVertexHeightMapGetter.Unknown` (1); `ILeveledItemEntryDataGetter.Unknown`/`.Unknown2`, `ILeveledNpcEntryDataGetter.Unknown`/`.Unknown2`, `ILeveledSpellEntryDataGetter.Unknown`/`.Unknown2` (6); `ILightingTemplateGetter.Unknown` (1); `IMagicEffectGetter.Unknown1` (1); `IPackageFlagsOverrideGetter.Unknown` (1); `IPackageGetter.Unknown3` (1); `ISoundOutputAttenuationGetter.Unknown` (1); `IWeatherGetter.Unknown` (1); `IWeatherGetter.UnknownColor` (1) | Verified `wbUnused` / literal `'Unused'` (§3.1–§3.2) |
| **MIXED — PARTIAL BYTE MASK!** | **3** | 1. **`IEffectShaderGetter.Unknown`** (`Int32`): compare byte `0` (`Flags (Unused)` LIVE), IGNORE bytes `1..3` (`wbUnused(3)`).<br>2. **`IPerkQuestEffectGetter.Unknown`** (`ByteArray(3)`): compare byte `0` (high byte of `u16 Quest Stage` LIVE), IGNORE bytes `1..2` (`wbUnused(2)`).<br>3. **`IWaterGetter.Unknown3`** (`ByteArray(20)`): compare byte `0` (`Texture Blend` `u8` LIVE) + bytes `4..19` (4 `Single` `Rain Simulator` floats LIVE), IGNORE bytes `1..3` (`wbUnused(3)`). | **CRITICAL MIXED-BYTE TRAPS** |
| **CONDITIONAL (`DontShow`)** | **1** | **`IPackageBranchGetter.Unknown`** (`PACK.PFOR`, `TES5:8619`): `wbRArray('Unknown', wbUnknown(PFOR), cpIgnore)` -> **constructor `cpIgnore` does NOT propagate to `wbUnknown(PFOR)` children**, so LIVE `cpNormal` when `PackageTemplate == Null`, IGNORED when `PackageTemplate != Null` (`wbPACKTemplateDontShow`)! | Verified §0.2 & §4.2 |
| **LIVE `cpNormal` — DO NOT IGNORE!** | **58** | `IArmorAddonGetter.Unknown` (2B), `.Unknown2` (1B); `IBodyPartGetter.Unknown` (2B); `ICellWaterVelocityGetter.Unknown`, `.Unknown2` (`XWCU`, see §8 — Mutagen mis-structs 16B `[Vec3, float]` array!); `IClassGetter.Unknown` (4B), `.Unknown2` (`Attribute Weights[3]`); `ICrimeValuesGetter.Unknown` (`u16`); `IDecalGetter.Unknown` (2B); `IDestructableDataGetter.Unknown` (2B); `IDoorTriangleGetter.Unknown` (`CRC Hash`, `NAVM` — **NOTE `NAVM` benign rule**); `IEdgeLinkGetter.Unknown` (`NAVM` `Edge Link Type` — `SetGetCP` §4.2!); `IImpactGetter.Unknown` (2B); **`IIndexedScriptFragmentGetter.Unknown`** (HIGH 16 BITS of `u32 Fragment Index`!), `.Unknown2` (`wbUnknown(1)`); `ILightDataGetter.Unknown` (`REFR.XLIG` `wbUnknown(4)`); `ILinkedDoorGetter.Unknown` (`NAVI` `CRC Hash`); `INavigationMapInfoGetter.Unknown` (`NAVI` `Flags` `u32`!), `.Unknown2` (`NAVI` `Pathing Cell CRC Hash`!); `INpcFaceMorphGetter.Unknown` (`VampireMorph` float!); `INpcFacePartsGetter.Unknown` (`s32`); `IPackageGetter.Unknown` (`PKDT` `wbUnknown(1)`), `.Unknown2` (`PKDT` `wbUnknown(2)`), `.Unknown4` (`IDLB` `wbUnknown`); `IPlacedObjectGetter.Unknown` (`XRMR` 2B); **`IPlacedPrimitiveGetter.Unknown`** (**LIVE Alpha float** of `XPRM.Color`, scale ×255 clamp `[0,255]` 0 digits, §2.2!); `IQuestGetter.Unknown` (`QUST.DNAM` 4B); **`IQuestScriptFragmentGetter.Unknown`** (HIGH 16 BITS of `u32 Quest Stage`!), `.Unknown2` (`wbUnknown(1)`); `IQuestStageGetter.Unknown` (`INDX` `wbUnknown(1)`); `IRaceGetter.Unknown` (`DATA` 2B); **`IRegionGrassGetter.Unknown`** (**LIVE `LTEX` FormID** `Landscape Texture`, `TES5:9961`!); `IRegionObjectGetter.Unknown` (2B), `.Unknown2` (6B); `IRelationshipGetter.Unknown` (1B); `IReverbParametersGetter.Unknown` (`u8`); **`IScenePhaseFragmentGetter.Unknown`** (HIGH 24 BITS of `u32 Phase Index` + `wbUnknown(1)`, §1.3 & §8!); `ISoundLoopAndRumbleGetter.Unknown` (1B), `.Unknown2` (1B); `ISoundOutputAttenuationGetter.Unknown2` (3B); `ISoundOutputDataGetter.Unknown` (2B); `ISpeedOverridesGetter.Unknown` (`RACE.SPED` float); **`ITreeGetter.Unknown`** (**8 LIVE `wbFloat`s** in `TREE.CNAM`, 32B!); `IVendorValuesGetter.Unknown` (2B), `.Unknown2` (2B); **`IWaterGetter.Unknown`** (4 LIVE floats), **`.Unknown2`** (1 LIVE float), **`.Unknown4`** (1 LIVE float), **`.Unknown5`** (2 LIVE floats), **`.Unknown6`** (1 LIVE float), **`.Unknown7`** (1 LIVE float); `IWaterVelocityGetter.Unknown`, `.Unknown2` (`REFR.XWCU` — mis-struct of `[Vec3, float]` array, §8!); `IWeaponDataGetter.Unknown` (4B), **`.Unknown2`** (**LIVE `Fire Rate` float**!), **`.Unknown3`** (**2 LIVE floats + 4B Unknown**!), `.Unknown4` (8B), `.Unknown5` (4B). | Exact count: `11 GRUP + 45 IGNORE + 3 MIXED + 1 CONDITIONAL + 58 LIVE = 118` (100% of `sec3_mutagen_noncond_suspects.txt`!) |

*(Double-check sum: 58 LIVE items counted individually: ARMA(2)+BPTD(1)+CellWaterVel(2)+CLAS(2)+CRVA(1)+DODT(1)+DEST(1)+DoorTri(1)+EdgeLink(1)+IPCT(1)+IndexedFrag(2)+XLIG(1)+LinkedDoor(1)+NavMapInfo(2)+NpcFaceMorph(1)+NpcFaceParts(1)+PACK(3)+REFR(1)+XPRM(1)+QUST(1)+QuestFrag(2)+QuestStage(1)+RACE(1)+RDGS(1)+RDOT(2)+RELA(1)+REVB(1)+ScenePhaseFrag(1)+SNDR(2)+SOPM_Atten2(1)+SOPM_Data(1)+RACE_SPED(1)+TREE(1)+VENV(2)+WATR(6)+WaterVel(2)+WEAP_DNAM(5) = **58** exact!)*


---

### A.4 Unconditional & Conditional `cpIgnore`, `cpNormalIgnoreEmpty`, `SetDontShow`, `wbNeverShow`, `SetGetCP`, Partial Forms & Record Header Flags (`gmSSE`)

#### 4.1 Unconditional `cpIgnore` Fields & `aFlagsToIgnore` Bitmasks
Every active unconditional `cpIgnore` subrecord/leaf in `gmSSE` (excluding `wbUnused`/literal `'Unused'`/`dfZeroSortKey` already tabulated in §3):

| Record(s) | xEdit Subrecord / Field & `file:line` | Mutagen `I*Getter` Property | Comparator Rule |
|---|---|---|---|
| **All 134 records** | `Record Header`: `Data Size`, `Version Control Info 1`, `Form Version`, `Version Control Info 2` (`wbRecordHeader`, `wbDefinitionsCommon.pas:8618-8626`) | `ISkyrimMajorRecordGetter`: `FormVersion`, `VersionControl`, `Version2` (plus `Timestamp` / `Unknown` on GRUPs) | **IGNORE ALL** (`FormVersion` still drives version-gated union/subrecord rules §4.5!) |
| **All 36 scripted types** | `VMAD`: `Version` (`wbVMADVersion`, `wbDefinitionsTES5.pas:2723`) & `Object Format` (`wbVMADObjectFormat`, `2728`) — including inside `QUST` `VMAD\Aliases[*]` (`2854-2855`) | `IAVirtualMachineAdapterGetter.Version`, `.ObjectFormat`; `IQuestFragmentAliasGetter.Version`, `.ObjectFormat` | **IGNORE** (`ObjectFormat` only affects binary encoding of `ScriptObjectProperty`, already decoded by Mutagen!) |
| **All 22 conditioned types** | `CTDA\Parameter #1/#2`: `{4} wbInteger('String', itU32, ..., cpIgnore)` (`wbDefinitionsTES5.pas:3912`) | `IConditionDataGetter` string-parameter index int (Mutagen replaces with `CIS1`/`CIS2` string — actual `CIS1`/`CIS2` strings ARE LIVE `cpNormal`!) | Ignore raw 4-byte `String` int placeholder; compare `CIS1`/`CIS2` string values |
| **All 22 conditioned types** | `CTDA\Reference`: branch `{0} wbInteger('Unused', itU32, nil, cpIgnore)` (`wbDefinitionsTES5.pas:3998`) | `IConditionGetter.Data.Reference` when `RunOnType != Reference` (`wbConditionReferenceDecider == 0`, i.e., `RunOn != 2`) | **IGNORE `Reference`** whenever `RunOnType != Condition.RunOnType.Reference`! |
| `CELL` | `LNAM` `Unknown` (`wbDefinitionsTES5.pas:4355`, `cpIgnore`) | `ICellGetter.LNAM` (`ReadOnlyMemorySlice<Byte>?`) | **IGNORE** |
| `CSTY` | `CSMD` (`wbUnknown(CSMD, cpIgnore)`, `wbDefinitionsTES5.pas:4624`) | `ICombatStyleGetter.CSMD` (`ReadOnlyMemorySlice<Byte>?`) | **IGNORE** |
| `DIAL` | `DATA\Subtype` (`wbDefinitionsTES5.pas:4794`, `cpIgnore`) | `IDialogTopicGetter.Subtype` (`DialogTopic.SubtypeEnum`) | **IGNORE** (`SNAM` `SubtypeName` is LIVE `cpNormal` and authoritative!) |
| `DIAL` | `TIFC` `Info Count` (`wbDefinitionsTES5.pas:4811`, `cpIgnore`) | Not exposed in Mutagen (computed on write) | Already absent |
| `INFO` | `TRDT\Voice Filename` (`wbEmpty('Voice Filename', cpIgnore)`, `wbDefinitionsTES5.pas:7794`) | Virtual UI-only empty element (not on disk / not in Mutagen) | N/A |
| `MATO` | `Property Data` (`DNAM`, `wbDefinitionsTES5.pas:7450-7451`, `cpIgnore` + `SetDontShow(wbNeverShow)`) | `IMaterialObjectGetter.DNAMs` (`IReadOnlyList<ReadOnlyMemorySlice<Byte>>`) | **IGNORE** |
| `MESG` | `INAM` `Icon (unused)` (`wbDefinitionsTES5.pas:6528`, `cpIgnore`) | `IMessageGetter.INAM` (`ReadOnlyMemorySlice<Byte>`) | **IGNORE** |
| `NPC_` | `ACBS\Disposition Base (unused)` (`wbDefinitionsTES5.pas:8330`, `cpIgnore`) | `INpcConfigurationGetter.DispositionBase` (`Int16`) | **IGNORE** |
| `PACK` | `PTDA\Target`: branches `{5}` & `{6}` (`Self`) (`wbByteArray('Unknown', 4, cpIgnore)`, `wbDefinitionsTES5.pas:8576-8577`); `PLDT` branches `{2,3,10,11,12}` (`2969-2979`) | `IPackageTargetUnknownGetter` / `IPackageTargetSelfGetter` payload; `PLDT` `NearPackageStart`/`NearEditorLocation`/unknown location payloads | **IGNORE** payload bytes for those union branches |
| `FACT` | `PLVD` branches `{2,3,10,11,12}` (`wbDefinitionsTES5.pas:2989-2999`, `cpIgnore`) | `IFactionGetter.VendorLocation` (`ILocationTargetRadiusGetter`) when Type is `{2,3,10,11,12}` | **IGNORE** payload bytes for those union branches |
| `PERK` | `DATA\Entry Point\Perk Condition Tab Count` (`wbDefinitionsTES5.pas:5953`, `cpIgnore`) | `IAPerkEntryPointEffectGetter.PerkConditionTabCount` (`Byte`) | **IGNORE** |
| `PERK` | `PRKF` `End Marker` (`wbDefinitionsTES5.pas:6000`, `cpIgnore`) | Structural marker (not exposed in Mutagen) | Already absent |
| `QUST` | `DNAM\Form Version` (`wbDefinitionsTES5.pas:8700`, `cpIgnore`) | `IQuestGetter.QuestFormVersion` (`Byte`) | **IGNORE** |
| `REFR` | `XMBP` `MultiBound Primitive Marker` (`wbDefinitionsTES5.pas:9687`, `cpIgnore`) | `IPlacedObjectGetter.IsMultiBoundPrimitive` (`Boolean`) | **IGNORE** |
| `SOUN` | `FNAM` & `SNDD` (`wbUnknown(..., cpIgnore)`, `wbDefinitionsTES5.pas:9977-9978`) | `ISoundMarkerGetter.FNAM`, `.SNDD` (`ReadOnlyMemorySlice<Byte>?`) | **IGNORE** |
| `TACT` | `PNAM` & `FNAM` (`wbUnknown(..., cpIgnore, True)`, `wbDefinitionsTES5.pas:3349, 3351`) | `ITalkingActivatorGetter.PNAM` (`Int32?`), `.FNAM` (`Int16?`) | **IGNORE** |
| `TES4` | `OFST`, `DELE`, `Master File\DATA` (`wbDefinitionsTES5.pas:10132, 10133, 10138`, `cpIgnore`) | File header record (`ISkyrimModHeaderGetter`, never ITM-cleaned) | N/A |
| `WATR` | `MNAM` `Material ID (Unused)` (`wbDefinitionsTES5.pas:10331`, `cpIgnore`) | `IWaterGetter.MNAM` (`ReadOnlyMemorySlice<Byte>?`) | **IGNORE** |
| `WRLD` | `RNAM` `Large References` (`wbWorldLargeRefs`, `wbDefinitionsCommon.pas:10079-10097`, all leaves `cpIgnore` + `SetDontShow(wbNeverShow)`) | `IWorldspaceGetter.LargeReferences` (`IReadOnlyList<IWorldspaceGridReferenceGetter>`) | **IGNORE** |
| `WRLD` | `OFST` `Offset Data` (`wbWorldOffsetData`, `wbDefinitionsCommon.pas:10292-10304`, `cpIgnore` + `SetDontShow(wbNeverShow)`) | `IWorldspaceGetter.OffsetData` (`ReadOnlyMemorySlice<Byte>?`) | **IGNORE** |
| `WRLD` | `NNAM` `Canopy Shadow (unused)` (`wbDefinitionsTES5.pas:10713`, `cpIgnore`) | `IWorldspaceGetter.CanopyShadow` (`AssetLinkGetter?`) | **IGNORE** |

**Non-Propagating Constructor `cpIgnore` Containers (CRITICAL TRAP — DO NOT IGNORE CHILDREN!)**:
- `IDLE.DATA` (`'Data (unused)'`, `wbDefinitionsTES5.pas:7702-7715`): constructed with `cpIgnore` on the struct, NOT on its 5 child leaves (`LoopingSecondsMin`, `LoopingSecondsMax`, `Flags`, `AnimationGroupSection`, `ReplayDelay`). **All 5 leaves ARE LIVE `cpNormal`!** (Only `Flags` unnamed bits 4..7 are ignored via `aUnknownIsUnused = True`.)
- `REFR.XPTL` (`'Room Portal (unused)'`, `wbDefinitionsTES5.pas:9664`): `wbSizePosRot(..., cpIgnore)` — children are `cpNormal`! **Note**: `wbREFRAfterLoad` (§7.4) clears `XPTL` when `XLOC` is present, otherwise `IPlacedObjectGetter.RoomPortal` is compared as LIVE `cpNormal` (with `Width`/`Height` ×2, §2.3)!
- `PACK.PFOR` (`wbDefinitionsTES5.pas:8619`): `wbRArray('Unknown', wbUnknown(PFOR), cpIgnore)` — child `wbUnknown(PFOR)` is LIVE `cpNormal` when `PackageTemplate == Null`, hidden only by `wbPACKTemplateDontShow` when `PackageTemplate != Null`!

**`aFlagsToIgnore` Bitmasks (Always `cpIgnore` on Named Flag Bits)**:
- `WEAP.DNAM.Flags` (`wbDefinitionsTES5.pas:10480-10489`, `[1, 2, 4, 6]`): IGNORE bits `1` (`Automatic`), `2` (`Has Scope`), `4` (`Hide Backpack`), `6` (`Don't Use 1st Person IS Anim`) -> mask `& ~0x0056` on `IWeaponDataGetter.Flags` (note: Mutagen merges `Flags` & `Flags2` into `WeaponData.Flag`! Verify bit positions in `WeaponData.cs`: low 16 bits = `Flags`, high bits = `Flags2`! Ignore `DNAM.Flags2` bits `[2, 8]` too!).
- `WEAP.DNAM.Flags2` (`wbDefinitionsTES5.pas:10514-10529`, `[2, 8]`): IGNORE bits `2` (`No Jam After Reload`, `0x04`) and `8` (`Don't Use 3rd Person IS Anim`, `0x0100`) -> mask `& ~0x0104` on `Flags2`!
- Record Flag `aFlagsToIgnore` masks: `TACT` `[17]` (`Radio Station`), `ANIO` `[9]` (`Unknown 9`), `CELL` `[14, 18]` (`Partial Form`, `Compressed`), `DIAL` `[14]` (`Partial Form`), `NAVM` `[18]` (`Compressed`), `LAND` `[18]` (`Compressed`), `NPC_` `[18]` (`Compressed`), `WRLD` `[14]` (`Partial Form`) — see complete §4.4!

#### 4.2 Conditional `SetDontShow` & `SetGetCP` Callbacks (`gmSSE`)
Because `wbConflictInitNodes` (`wbConflict.pas:751-754`) nulls `NodeData.Element` whenever `Element.DontShow = True`, **every `SetDontShow` predicate returning `True` acts as an unconditional skip/ignore of that element (and all its descendants) on that record instance**!

| Record(s) | xEdit Callback & `file:line` | Affected Subrecord / Field | Exact Hide / Ignore Condition (`gmSSE`) | Mutagen `I*Getter` Property(ies) |
|---|---|---|---|---|
| `AVIF` | Anonymous `SetDontShow` (`wbDefinitionsTES5.pas:6118-6126`) | `Perk Tree[*]\FNAM` (`Parent Required`) | Hidden when node is **index `0`** AND `PNAM == 0` (`Perk.IsNull`) AND `INAM == 0` (`Index == 0`) | `IActorValuePerkNodeGetter.FNAM` on `PerkTree[0]` |
| `BOOK` | `wbBookTeachesDontSHow` (`wbDefinitionsTES5.pas:4258`, `wbDefinitionsCommon.pas:2112-2119`) | `DATA\Teaches` | Hidden when `(BOOK.DATA.Flags & 0x05) == 0` (neither `TeachesSkill` `0x01` nor `TeachesSpell` `0x04` set) | `IBookGetter.Teaches` |
| `CELL` | `wbCellInteriorDontShow` (`wbDefinitionsCommon.pas:2121-2124, 8753`; `wbDefinitionsTES5.pas:4365`) | `XCLC` (`Grid`), `XCLR` (`Regions`) | Hidden when `(CELL.DATA & 1) == 1` (`IsInteriorCell` set) | `ICellGetter.Grid`, `ICellGetter.Regions` |
| `CELL` | `wbCellExteriorDontShow` (`wbDefinitionsCommon.pas:2126-2129`; `wbDefinitionsTES5.pas:4349, 4385`) | `XCLL` (`Lighting`), `XWEM` (`Water Environment Map`) | Hidden when `(CELL.DATA & 1) == 0` (`IsInteriorCell` NOT set) | `ICellGetter.Lighting`, `ICellGetter.WaterEnvironmentMap` |
| `CELL` | `wbCELLXCLWGetConflictPriority` (`wbDefinitionsTES5.pas:1681-1683, 4358`) | `XCLW` (`Water Height`) | **`cpIgnore`** when `(CELL.DATA & 1) == 1` (`IsInteriorCell` set) and record is not Deleted | `ICellGetter.WaterHeight` |
| `LAND` | `wbLandNormalsGetCP` (`wbDefinitionsCommon.pas:2406-2426, 9097-9103`) | `VNML` (`Vertex Normals`) | **`cpBenign`** if `VHGT` matches master (presence & bytes); **`cpNormal`** if `VHGT` differs from master! *(Note: for `LAND` ITM removal, both `cpBenign` and `cpNormal` prevent removal!)* | `ILandscapeGetter.VertexNormals` |
| `LCTN` | `wbLCTNCellDontShow` (`wbDefinitionsCommon.pas:2270-2289`; `wbDefinitionsTES5.pas:6303-6350`) | `ACPR`/`LCPR`/`ACSR`/`LCSR` `Grid Y`, `Grid X` | Hidden when sibling `World/Cell` resolves to a `CELL` record (all 4 arrays are also `cpBenign`, §5) | `IPersistentActorReferenceGetter.Grid`, `ILocationRefTypeReferenceGetter.Grid` |
| `LIGH` | `wbLIGHCarryDontShow` (`wbDefinitionsCommon.pas:2141-2162`; `wbDefinitionsTES5.pas:7918, 7923, 7960, 7961`) | `FULL`, `DATA\Time`, `DATA\Value`, `DATA\Weight` | Hidden when `(LIGH.DATA.Flags & 0x02) == 0` (`CanBeCarried` NOT set) | `ILightGetter.Name`, `.Time`, `.Value`, `.Weight` |
| `LIGH` | `wbLIGHFalloffDontShow` (`wbDefinitionsCommon.pas:2164-2187`; `wbDefinitionsTES5.pas:7947`) | `DATA\Falloff Exponent` | Hidden when `(LIGH.DATA.Flags & 0x0C00) == 0` (neither `ShadowSpotlight` `0x400` nor `ShadowHemisphere` `0x800` set; `gcCommunityShaders = False`) | `ILightGetter.FalloffExponent` |
| `LIGH` | `wbLIGHShadowSpotDontShow` (`wbDefinitionsCommon.pas:2216-2239`; `wbDefinitionsTES5.pas:7951, 7954`) | `DATA\FOV`, `DATA\Near Clip` | Hidden when `(LIGH.DATA.Flags & 0x0400) == 0` (`ShadowSpotlight` NOT set) | `ILightGetter.FOV`, `ILightGetter.NearClip` |
| `LIGH` | `wbLIGHFlickerDontShow` (`wbDefinitionsCommon.pas:2189-2214`; `wbDefinitionsTES5.pas:7959`) | `DATA\Flicker Effect` (`Period`, `Intensity Amplitude`, `Movement Amplitude`) | Hidden when `(LIGH.DATA.Flags & 0x01C8) == 0` (none of `Flicker` `0x08`, `FlickerSlow` `0x40`, `Pulse` `0x80`, `PulseSlow` `0x100` set) | `ILightGetter.FlickerPeriod`, `.FlickerIntensityAmplitude`, `.FlickerMovementAmplitude` |
| `MESG` | `wbMESGTNAMDontShow` (`wbDefinitionsCommon.pas:2241-2250`; `wbDefinitionsTES5.pas:6540`) | `TNAM` (`Display Time`) | Hidden when `(MESG.DNAM & 1) != 0` (`MessageBox` flag set) | `IMessageGetter.DisplayTime` |
| `NAVM` | `wbNAVMEdgeLinksGetCP` (`wbDefinitionsCommon.pas:2447-2453`; `wbDefinitionsTES5.pas:5513-5515`) | `NVNM\Edge Links[*]` (`Type`, `Navmesh`, `Triangle`) | **`cpIgnore`** whenever `SimpleRecords = False` (**ALWAYS in QAC!**) — edge links are instead compared transitively via `NVNM\Triangles[*]\Edge *` (`wbEdgeToStr`, §7.1)! | `INavigationMeshDataGetter.EdgeLinks` |
| `PACK` | `wbPACKTemplateDontShow` (`wbDefinitionsCommon.pas:2291-2303`; `wbDefinitionsTES5.pas:8621, 8628`) | `Procedure Tree` (`Branches[*]`) AND `Data Inputs` (`BNAM`/`PNAM` on `Data`) | Hidden when `PKCU\Package Template != 0` (`!IPackageGetter.PackageTemplate.IsNull`) | `IPackageGetter.ProcedureTree` + `IAPackageDataGetter.Name`/`.Flags` on `IPackageGetter.Data` |
| `REGN` | `wbREGN{Objects,Weather,Map,Land,Grass,Sound}DontShow` (`wbDefinitionsCommon.pas:2305-2338`; `wbDefinitionsTES5.pas:9911-9969`) | Each `Region Data Entry` payload subrecord | Hidden if `RDAT.Type` doesn't match (`2=Objects, 3=Weather, 4=Map, 5=Land, 6=Grass, 7=Sound`) — Mutagen already splits into 6 typed properties! | `IRegionGetter.Objects`/`.Weather`/`.Map`/`.Land`/`.Grasses`/`.Sounds` |
| `WRLD` | `wbWorldXWEMDontShow` (`wbDefinitionsCommon.pas:2384-2387`; `wbDefinitionsTES5.pas:10715`) | `XWEM` (`Water Environment Map`) | Hidden when `(WRLD.DATA & 1) == 0` (`SmallWorld` flag NOT set) | `IWorldspaceGetter.WaterEnvironmentMap` |
| **44 model types** | `wbModelInfoDontShow` + `wbModelInfoGetCP` (`wbDefinitionsCommon.pas:2252-2268, 2428-2445, 9368-9369`) | `MODT` / `MO2T` / `MO3T` / `MO4T` / `MO5T` / `DMDT` / `NAM5` | Hidden & **`cpIgnore`** when `MainRecord.FormVersion < 38` (see §4.3 below!) | `ISimpleModelGetter.Data` (`ReadOnlyMemorySlice<Byte>?`) |

#### 4.3 `wbModelInfo` (`MODT`/`MO*T`/`DMDT` -> `ISimpleModelGetter.Data`) Complete Rule (`gmSSE`)
With `gcModelTextureFileHashList = False` and `DecodeTextureHashes = True` (`wbDefinitionsCommon.pas:6246-6269, 9271-9370`):
1. **`FormVersion < 38`**: `DontShow = True` AND `cpIgnore` -> **COMPLETELY IGNORED**.
2. **`FormVersion >= 40` with `first_u32 <= 8` (standard SSE v44)** OR **`FormVersion 38..39` with `first_u32 > 8`**:
   - Decodes as `NewModelInfo` (branch 3) or legacy `Textures` array (branch 2).
   - **EVERY leaf is `cpBenign`** (`Counters`, `Textures[FileHash, Extension (case-insensitive 4-char wbString!), FolderHash]`, `Addon Nodes`).
   - Although `wbModelInfoGetCP` leaves the `MODT` union container at `cpNormal` for `FormVersion >= 38`, every leaf inside the decoded branches carries `cpBenign`. Whether both sides have `MODT` with differing leaves or only one side has `MODT` (`cnsHasChildren` compares leaves against `nil` at `cpBenign`), the resulting conflict is `ctConflictBenign`. On all 44 non-`NAVM` model types, **`ctConflictBenign` is NOT removed as ITM** — differences in valid `MODT` (`FormVersion >= 38`) still prevent ITM removal (and note `Extension` 4-char strings inside `MODT` are compared case-insensitively by xEdit).
3. **Mismatched format** (`FormVersion >= 40` with `first_u32 > 8`, or `FormVersion 38..39` with `first_u32 <= 8`): branch 1 (`wbByteArray('ERROR')`, `cpNormal` leaf / `cpCritical` struct) -> raw byte comparison, prevents ITM!

#### 4.4 `cpNormalIgnoreEmpty` (`DOBJ.DNAM`)
Only **2** definitions in all of `gmSSE` use `cpNormalIgnoreEmpty`: `DOBJ.DNAM\Object\Use` (`wbDefinitionsTES5.pas:6960`) and `DOBJ.DNAM\Object\Object ID` (`6961`), mapped to `IDefaultObjectManagerGetter.Objects` (`IDefaultObjectGetter.Use`, `.Object`).
- Exact `wbConflict.pas:494-556` semantics for 2-file Master vs Plugin comparison (after `wbDOBJObjectsAfterLoad` drops any `Use == 0` entries, §7.4):
  - Key `Use` present in **Master**, **omitted** in Plugin -> `ctIgnored` (**does NOT prevent ITM!**).
  - Key `Use` **omitted** in Master, **added** in Plugin -> `MasterPosition` shifts to Plugin -> `ctMaster` (`> ctIdenticalToMaster`, **PREVENTS ITM!**).
  - Key `Use` present in **both** with different `Object ID` -> `ctOverride`/`ctConflictWins` (**PREVENTS ITM!**).
  - Key `Use` present in **both** with identical `Object ID` -> `ctIdenticalToMaster`.

#### 4.5 Record Header Flags (`dfIsRecordFlags`) & `SetFlagHasDontShow` (`gmSSE`)
From `TES5Edit/Core/wbInterface.pas:9210-9230, 19022-19032, 19224-19272, 19389-19399` and `sec4_all_special_flags.txt`:

1. **Universal `dfIsRecordFlags` Rules**:
   - **`Deleted` (bit 5, `0x20`)** and **`Ignored` (bit 12, `0x1000`)** are injected into every record's `wbFlagsList` (except `TES4` which passes `aDeleted = False`).
   - **Deleted / Partial Override Rule (`wbInterface.pas:19224-19246`)**: If a record has bit 5 (`Deleted`) OR bit 14 (`Partial Form`, valid on `CELL`/`DIAL`/`WRLD`) set, **ALL other record flag bits receive `cpIgnore`**!
   - **Two-Path Unnamed-Bit Trap (`wbInterface.pas:19389-19399`, `wbConflict.pas:785-789`)**:
     - For `ACHR` and the 8 `ReferenceRecord` trap/projectile types (`PARW`, `PBAR`, `PBEA`, `PCON`, `PFLA`, `PGRE`, `PHZD`, `PMIS`), `wbFlagsList(..., True, True)` sets `aUnknowns = True` AND `aUnknownIsUnused = True` -> every bit 0..31 is named (as `'Unknown N'` if not specifically named) -> **ALL 32 bits are compared!**
     - For all OTHER 124 major record types (`aUnknownIsUnused = False`), bit 18 (`Compressed`, `0x40000`) is ONLY named & ignored in `aFlagsToIgnore` on **`CELL`, `NAVM`, `LAND`, `NPC_`**. On the other 120 record types, bit 18 is **unnamed**:
       - If **either** master or override has **>= 1 named record flag bit set** (Path A): unnamed bits (including `Compressed`!) have no `TwbFlag` child and are **NOT compared**.
       - If **neither** master nor override has **any named record flag bit set** (Path B): `ToSortKey` compares the raw 32-bit integer (minus `DontShow` bits), so a differing `Compressed` (`0x40000`) bit **DOES cause a conflict and prevents ITM in xEdit**! *(For Mutagen parity: replicate xEdit's exact Path A / Path B rule using each record type's named flag mask and `aFlagsToIgnore` mask!)*
2. **Record-Specific `aFlagsToIgnore` Bits**:
   - `TACT`: bit `17` (`0x00020000`, `Radio Station`)
   - `ANIO`: bit `9` (`0x00000200`, `Unknown 9`)
   - `CELL`: bits `14` (`0x00004000`, `Partial Form`) and `18` (`0x00040000`, `Compressed`)
   - `DIAL`: bit `14` (`0x00004000`, `Partial Form`)
   - `WRLD`: bit `14` (`0x00004000`, `Partial Form`)
   - `NAVM`, `LAND`, `NPC_`: bit `18` (`0x00040000`, `Compressed`)
3. **All 36 `SetFlagHasDontShow` Record-Flag Conditions** (`sec45_dontshow_getcp_partial.txt`, `sec45_callbacks_pascal.txt`):
   - **Navmesh Mutually-Exclusive Flags** on `ACTI`, `CONT`, `MSTT`, `STAT`, `SCOL` (`wbDefinitionsTES5.pas:3314-3316, 4512-4514, 5332-5334, 10093-10095, 10742-10744`; `wbDefinitionsCommon.pas:1996-2072`):
     - Bit `26` (`Navmesh - Filter`, `0x04000000`): hidden when bit `27` (`0x08000000`) OR bit `30` (`0x40000000`) is set.
     - Bit `27` (`Navmesh - Bounding Box`, `0x08000000`): hidden when bit `26` (`0x04000000`) OR bit `30` (`0x40000000`) is set.
     - Bit `30` (`Navmesh - Ground`, `0x40000000`): hidden when bit `26` (`0x04000000`) OR bit `27` (`0x08000000`) is set.
     *(Note: when a flag bit is `DontShow` on a record, that bit is masked out on THAT record — e.g. if both bit 26 and bit 27 are simultaneously set on a record, both `DontShow` callbacks return `True`!)*
   - **`CELL` Partial Form Flag** (`wbDefinitionsTES5.pas:4294`, `wbDefinitionsCommon.pas:2074-2085`): bit `14` (`Partial Form`) hidden when `not IsPartialForm and not CanBePartial` (temporary exterior cells); already `cpIgnore` via `aFlagsToIgnore: [14, 18]`.
   - **`REFR` Interior-Cell Flag Hiding** (`wbDefinitionsTES5.pas:9504-9619`, `wbDefinitionsCommon.pas:1978-1994`, `wbREFRRecordFlagsDecider` at `1860-1918`):
     - When the `REFR`'s containing `CELL` has `DATA & 1 != 0` (**Interior Cell**):
       - **Bit `28` (`Reflected By Auto Water`, `0x10000000`)** is hidden for ALL 10 base-type branches (when `NAME` resolves to `ACTI`, `ADDN`, `ARTO`, `ASPC`, `FLOR`, `FURN`, `IDLM`, `SOUN`, `TACT`, `TXST`, `ALCH`, `AMMO`, `APPA`, `ARMO`, `BOOK`, `INGR`, `KEYM`, `MISC`, `SCRL`, `SLGM`, `WEAP`, `CONT`, `DOOR`, `LIGH`, `MSTT`, `SCOL`, `STAT`, `TREE`; NOT hidden if `NAME` is unresolved/branch 0).
       - **Bit `16` (`Is Full LOD`, `0x00010000`)** is hidden for 9 of those 10 base-type branches — **EXCEPT `LIGH` (branch 6, `TES5:9552-9564`), where bit 16 is `'Never Fades'` and is NOT hidden in interiors!**
   - **`REFR` Sky Marker Flag Hiding** (`wbDefinitionsTES5.pas:9604`, `wbDefinitionsCommon.pas:2087-2103`):
     - When `REFR.NAME` resolves to a `STAT` (branch 9): **Bit `13` (`Sky Marker`, `0x2000`)** is hidden when the base `STAT` record does NOT have bit `24` (`0x01000000`) set in its record flags!

#### 4.6 Partial Forms (`dfKeepInPartialForm`) & FormVersion-Gated Fields (`wbFromVersion`/`wbBelowVersion`)
- **Partial-Form-Capable Record Types (`gmSSE`)**: ONLY `CELL` (interior or persistent only — `wbImplementation.pas:18347-18364` excludes temporary exterior cells), `DIAL`, and `WRLD`. When bit `14` (`0x4000`) is set on an override:
  - Missing subrecords inherit from master (`ctIgnored`, `wbConflict.pas:545-546`).
  - Only `dfKeepInPartialForm` subrecords (`EDID`, `WRLD.NAM0`/`NAM9`, `WRLD.OFST`) plus explicitly present subrecords exist on a partial form.
  - During QAC (`wbCleanDecide`, `wbConflict.pas:1715-1752`), an ITM parent `CELL`/`DIAL`/`WRLD` with live child records (`aLiveChildren > 0`) is converted to Partial Form (`qcMakePartial`) rather than deleted; an already-partial record with 0 live children is deleted (`qcRemove`).
- **Active `wbFromVersion` / `wbBelowVersion` Gates in `gmSSE`** (note: `wbFromVersion(111/119/120/130/152)` in `wbDefinitionsCommon.pas` are FO4/FO76/SF versions — SSE FormVersion caps at `44`, so those `>= 111` gates NEVER trigger in `gmSSE`, ALWAYS resolving to their `wbEmpty(..., cpIgnore)` branch!):
  - `LGTM.DATA`: `Fog Color Far`, `Fog Max`, `Light Fade Distances`, `wbUnused(4)` (`wbFromVersion(34)`, `TES5:6981-6987`) -> ignored (`wbEmpty cpIgnore`) if `FormVersion < 34`.
  - `MATO.DATA`: `Normal Dampener` (`>= 19`), `Single Pass Color` & `Single Pass` (`>= 25`), `Is Snow` (`>= 43`) (`TES5:7458-7462`) -> ignored if `FormVersion` below threshold!
  - `MOVT.SPED`: `Rotate while Moving Run` (`>= 28`, `TES5:7483`) -> ignored if `FormVersion < 28`.
  - `SNDR`: `FNAM` (`wbBelowVersion(35)`, `TES5:7504`, ignored if `FormVersion >= 35`! Note Mutagen mis-models `SNDR.FNAM` as `ITranslatedStringGetter? String` — see §8!), `LNAM` (`wbFromVersion(34)`, `TES5:7514`, ignored if `FormVersion < 34`).
  - `wbAmbientColors` (`CELL`, `LGTM`, `WTHR` `DALC`/embedded): `Specular` & `Fresnel Power` (`wbFromVersion(30)`, `wbDefinitionsCommon.pas:6974-6999`) -> ignored if `FormVersion < 30`.
  - `WTHR.NAM0` (`wbWeatherColors`, `wbDefinitionsCommon.pas:9787-9805`): `Cloud LOD Diffuse`, `Cloud LOD Ambient`, `Fog Far` (`>= 31`); `Sky Statics` (`>= 35`); `Water Multiplier`, `Sun Glare`, `Moon Glare` (`>= 37`) -> ignored if `FormVersion` below threshold!
  - `IPCT.SNAM`/`NAM1` (`TES5:6256, 6260`): `wbFormVersionDecider(27)` (FormID check target `SOUN` vs `SNDR` — same 4-byte FormID value).
  - `ARMA`/`ARMO`/`RACE` `BODT`/`BOD2` (`TES5:2342-2382`): `wbFormVersionDecider(44)` (FormVersion `< 44` uses `BODT` with `Flags`+`wbUnused(3)`; `>= 44` uses `BOD2` without `Flags`; Mutagen `BodyTemplate.ActsLike44` handles v43 quirk).

---

### A.5 `cpBenign`, `cpBenignIfAdded`, `cpOverride`, `cpTranslate`, `cpCritical`, & `cpFormID` (`gmSSE`)

#### 5.1 Crucial QAC ITM Distinction (`TES5Edit/Core/wbConflict.pas`)
- **`cpBenignIfAdded` -> `ctIdenticalToMaster` (REMOVED AS ITM)**: Per `wbConflict.pas:579-586`, when a field has `cpBenignIfAdded`, the originating Master lacks the subrecord, and no subsequent Master modifies it (`SameAsLast`), xEdit forces `SameAsFirst := True`, producing **`ctIdenticalToMaster`** — eligible for QAC ITM removal on ALL record types.
- **`cpBenign` -> `ctConflictBenign` (PRESERVED ON NON-`NAVM`)**: Per `wbCleanDecide` (`wbConflict.pas:1724-1726`), QAC removes records with `ConflictThis = ctIdenticalToMaster` universally, and **additionally removes `NAVM` on `ctConflictBenign`**.
- **CRITICAL SKYRIM SE/AE FINDING — `NAVM` HAS ZERO `cpBenign` FIELDS**: Direct inspection of `wbDefinitionsTES5.pas:5469-5582` confirms that `NAVM` defines **no** `cpBenign` fields in `gmSSE` (`NVNM\Edge Links` uses `wbNAVMEdgeLinksGetCP`, which returns **`cpIgnore`** under QAC's `SimpleRecords = False` per `wbDefinitionsCommon.pas:2447-2453`, and `NVNM\Door Links` is `cpNormal` sorted `wbArrayS`). Consequently, **no `cpBenign` field in `gmSSE` ever causes QAC ITM removal on its own** — comparator rules MUST NOT ignore `cpBenign` fields (treating them as normal non-ITM differences on non-`NAVM` records prevents false-positive ITM deletion on `OBND`, `LCTN`, `LAND.VNML`, `WRLD.MHDT`, `INFO.PNAM`, etc., while preserving `NAVM` `ctConflictBenign` support in the engine core for exact `wbCleanDecide` fidelity and future games).

#### 5.2 Complete `cpBenignIfAdded` Inventory (All 10 Placed Reference Types — `XLRL`)
| Record Sig(s) | xEdit Definition & `file:line` | Mutagen `I*Getter` Property | Comparator Rule |
|---|---|---|---|
| `REFR` | `wbFormIDCk(XLRL, 'Location Reference', [LCRT, LCTN, NULL], False, cpBenignIfAdded)` (`wbDefinitionsTES5.pas:9837`) | `IPlacedObjectGetter.LocationReference` (`PlacedObject_Generated.cs:3401`) | `BenignIfAdded`: if OriginatingMaster has `LocationReference.IsNull` (subrecord absent), target adding it without intermediate-Master conflict still evaluates as `ctIdenticalToMaster`. |
| `ACHR` | `wbFormIDCk(XLRL, 'Location Reference', [LCRT, LCTN, NULL], False, cpBenignIfAdded)` (`wbDefinitionsTES5.pas:3270`) | `IPlacedNpcGetter.LocationReference` (`PlacedNpc_Generated.cs:1844`) | Same `BenignIfAdded` rule. |
| `PARW`, `PBAR`, `PBEA`, `PCON`, `PFLA`, `PGRE`, `PHZD`, `PMIS` | `ReferenceRecord`: `wbFormIDCk(XLRL, ..., cpBenignIfAdded)` (`wbDefinitionsTES5.pas:2166`) | `IAPlacedTrapGetter.LocationReference` (`APlacedTrap_Generated.cs:1525`) | Same `BenignIfAdded` rule (covers all 8 trap/projectile placed types via `IPlacedGetter.LocationReference`). |

#### 5.3 Complete `cpBenign` Inventory (`143` Active Annotations in `gmSSE` — Kept Non-ITM When Changed)
- **Count subrecords & fields (synthesized automatically by Mutagen on write, omitted from getters or exposed as raw bytes)**:
  - `wbLLCT` (`LLCT` on `LVLI`/`LVLN`/`LVSP`, `TES5:2185`), `wbCITC`/`wbCITCReq` (`CITC` on `FACT`/`MUST`/`PACK`/`SMBN`/`SMEN`/`SMQN`, `TES5:2186-2187`), `wbSPCT` (`SPCT` on `NPC_`/`RACE`, `TES5:2190`), `wbCOCT` (`COCT` on `COBJ`/`CONT`/`NPC_`/`QUST`, `TES5:2219`), `QUST` `VMAD\FragmentCount` (`TES5:2832`), `SMQN.QNAM` (`TES5:7077`), `NPC_.PRKZ` (`TES5:8352`), `LENS.LFSP` (`TES5:10233`), `IDLM`/`PACK` `IDLC` (`Common:8965-8970`), `KSIZ` (`wbKeywords`, 20 sites, `Common:8991`).
  - **Raw-byte counter trap**: `CELL.XWCN`/`XWCS` (`TES5:4369-4370`) and `REFR.XWCN`/`XWCS` (`TES5:9733, 9743`) are exposed as `ReadOnlyMemorySlice<byte>?` (`ICellGetter.XWCN`/`XWCS`, `IPlacedObjectGetter.XWCN`/`XWCS`); keep them compared as `cpBenign` (non-ITM if differing, though redundant with `XWCU` count).
- **`FLST` `EDID`**: `wbString(EDID, 'Editor ID', 0, cpBenign)` (`TES5:5888`) — case-insensitive plain `wbString` (NOT `wbStringKC`) with `cpBenign` (still preserved by QAC if changed, since `FLST` != `NAVM`).
- **Prev/Parent sibling links**: `CPTH.ANAM` (`Parent`/`Previous`, `TES5:6192-6193`), `IDLE.ANAM` (`Parent`/`Previous`, `TES5:7699-7700`), `SMBN`/`SMQN`/`SMEN` `SNAM` (`Previous Node`, `TES5:7048, 7063, 7090`), `INFO.PNAM` (`Previous INFO`, `TES5:7780`), `DIAL` `INOA`/`INOM` (`Common:8931, 8942` — internal xEdit order arrays, not stored in `.esp`).
- **16 `LCTN` CK-computed reference arrays (`TES5:6301-6420`)**: `ACPR`, `LCPR`, `RCPR`, `ACUN`, `LCUN`, `RCUN`, `ACSR`, `LCSR`, `RCSR`, `ACEC`, `LCEC`, `RCEC`, `ACID`, `LCID`, `ACEP`, `LCEP` — all sorted `wbArrayS`/`wbRArrayS` with `cpBenign` (non-ITM when changed; note `ACEP`/`LCEP` `Grid` 3-byte `wbUnused(3)` bug in §8).
- **Object Bounds (`OBND`)**: `wbObjectBounds` (`Common:9410-9417`, 39 record types in `gmSSE`) -> `IObjectBoundedGetter.ObjectBounds` (`cpBenign`, NOT ignored).
- **Model Texture Hashes (`MODT`/`MO*T`/`DMDT`/`NAM2`/`NAM5`)**: `wbModelInfo` (`Common:9256-9342`) — **`cpIgnore` if `FormVersion < 38`** (`wbModelInfoGetCP`, §4.3), **`cpBenign` if `FormVersion >= 38`** (non-ITM when changed on SSE FormVersion 44 records!).
- **`LAND.VNML` (Vertex Normals)**: `wbLandNormals` (`Common:9097-9103`) — `cpBenign` via `wbLandNormalsGetCP` (non-ITM when changed).
- **`WRLD.MHDT` (Max Height Data)**: `wbWorldMaxHeight` (`Common:10197-10225`) — `cpBenign` (non-ITM when changed).
- **Note**: `wbTexturedModel` `Bound Radius` (`Common:9584`) is `IsOblivion`-only (inactive in `gmSSE`).

#### 5.4 `cpOverride`, `cpTranslate`, `cpCritical`, & `cpFormID`
- **`cpOverride` (`1`)**: `wbEDID` (`TES5:2621`, 131 record types) -> `IEditorIDGetter.EditorID`. Produces `ctOverride` on difference (not ITM).
- **`cpCritical` (`3`)**: Record Header `Signature` (`Common:8617`), `GMST.EDID` (`TES5:5220`, case-insensitive `wbString`, primary match key for `GMST` override chain alongside `cpBenign`/`cpFormID` FormID), and `wbModelInfo` error branch (`Common:9360`).
- **`cpFormID` (`1`)**: Record Header `FormID` (`Common:8620`). Per `wbImplementation.pas:29157-29162, 34589-34594, 34952-34957`, `cpFormID` dynamically resolves to `cpCritical` on normal records and **`cpBenign`** on `GMST` (and `DFOB` in FO4). Because `GMST` chains overrides by case-insensitive `EDID` (`wbConflict.pas:1251-1290`), a differing `FormID` on a `GMST` produces `ctConflictBenign` (`wbConflict.pas:596-597`), which `wbCleanDecide` (`wbConflict.pas:1724-1726`) **preserves** (non-ITM, since `GMST != NAVM`), whereas an identical-`FormID` `GMST` with matching `EDID`/`DATA` and no conflicting intermediate `EDID` override produces `ctIdenticalToMaster` and **is removed as ITM**.
- **`cpTranslate` (`27`)**: Identical to `cpNormal` for ITM conflict calculation (`TranslationMode = False` in QAC).

---

### A.6 String Casing, Trimming & Special String Exceptions (`gmSSE`)

#### 6.1 xEdit String `ToSortKey` Mechanics (`TES5Edit/Core/wbInterface.pas`)
- **`TwbStringDef` (`wbString`, `wbStringForward`, `wbLString`)**: `ToSortKey` (`wbInterface.pas:20375-20380`) calls `UpperCase(ToStringTransform(...))` -> **CASE-INSENSITIVE**.
- **`TwbLenStringDef` (`wbLenString`, 22 sites in `gmSSE`: `AlternateTexture.Name` + all `VMAD` strings)**: inherits `TwbValueDef.ToSortKey` (`wbInterface.pas:23851-23856`), which calls `UpperCase(ToString(...))` -> **CASE-INSENSITIVE**.
- **`TwbStringKCDef` (`wbStringKC`) & `TwbLStringKCDef` (`wbLStringKC`)**: override `ToSortKey` (`wbInterface.pas:26583-26597`) WITHOUT `UpperCase` -> **CASE-SENSITIVE**.
- **`dfStringTrim`**: applied inside `TransformString` (`wbInterface.pas:20545`) when `aTransformType in [ttToString, ttToSortKey, ...]` via Delphi `Trim()` (strips leading & trailing ASCII `<= 0x20`, i.e., spaces, tabs, CR, LF, control chars `\x00..\x20`).
- **`wbStringForward`**: `ValueLength` (`wbInterface.pas:20412-20419`) stops at the **first `#0` byte**, ignoring trailing garbage bytes in fixed-size buffers (`STAT.MNAM` 260-byte levels & `TES4.MAST`). Verified in `Mutagen/Mutagen.Bethesda.Skyrim/Records/Major Records/Lod.cs:22-27, 50-116`: Mutagen's `LodBinaryCreateTranslation.ReadString` already parses `StringBinaryType.NullTerminate` (stopping at first `\0` and discarding trailing bytes on `ILodGetter.Level0..Level3`!).
- **Skyrim `IAssetLinkGetter` (48 properties in `Mutagen.Bethesda.Skyrim`, 0 in Fallout 4)**: ALL 48 map to xEdit `wbString` / `wbStringForward` (case-insensitive). Comparator MUST compare `IAssetLinkGetter.GivenPath` (NOT `DataRelativePath`, which prepends default asset roots) with `StringComparison.OrdinalIgnoreCase`.
- **Inactive in `gmSSE`**: `wbStringLC` (0), `wbStringScript` (0), `wbStringMgefCode` (0), `wbLenStringT` (0), `dfNoZeroTerminator` (0).

#### 6.2 Exhaustive Exception Catalog Against ADR-0005 Defaults
*(ADR-0005 baseline: plain `string` / `IAssetLinkGetter` = **case-insensitive**; `EditorID` & `ITranslatedStringGetter` = **case-sensitive**.)*

##### A. Plain `string` Properties That MUST Be Case-Sensitive (Beyond `EditorID`)
- **NONE (`0` exceptions)**! Across all 153 plain `wbString` + 22 `wbLenString` + 5 `wbStringForward` definitions in `gmSSE`, the **ONLY** `wbStringKC` is `wbEDID` (`wbDefinitionsTES5.pas:2621`). Every non-`EDID` plain `string` and `IAssetLinkGetter` property in `Mutagen.Bethesda.Skyrim` is **case-insensitive** (`OrdinalIgnoreCase`).

##### B. `EditorID` Properties That MUST Be Case-Insensitive (`2` Exceptions!)
| Record | xEdit Definition & `file:line` | Mutagen Property | Comparator Rule |
|---|---|---|---|
| `GMST` | `wbString(EDID, 'Editor ID', 0, cpCritical, True)` (`TES5:5220`) | `IGameSettingGetter.EditorID` | **Case-insensitive** (`OrdinalIgnoreCase`) — uses `wbString`, NOT `wbEDID` (`wbStringKC`)! |
| `FLST` | `wbString(EDID, 'Editor ID', 0, cpBenign)` (`TES5:5888`) | `IFormListGetter.EditorID` | **Case-insensitive** (`OrdinalIgnoreCase`) — uses `wbString`, NOT `wbEDID` (`wbStringKC`)! |

##### C. `ITranslatedStringGetter` Properties That MUST Be Case-Insensitive (`15` Properties Across `14` Sites!)
Cross-audit of all **81** `ITranslatedStringGetter` properties in `Mutagen.Bethesda.Skyrim` against all **13** `wbLString` (non-KC) and **10** `wbLStringKC` definitions in `wbDefinitionsTES5.pas`:

| # | Record | Subrecord | xEdit Def & `file:line` | Mutagen `I*Getter` Property & `file:line` | Reason / Rule |
|---|---|---|---|---|---|
| 1 | `ACTI` | `RNAM` | `wbLString(RNAM, 'Activate Text Override', 0, cpTranslate)` (`TES5:3328`) | `IActivatorGetter.ActivateTextOverride` (`Activator_Generated.cs:1251`) | `wbLString` (non-KC) -> **case-insensitive** (contrast FO4 `ATTX` which is `wbLStringKC`!) |
| 2 | `BOOK` | `CNAM` | `wbLString(CNAM, 'Description', 0, cpTranslate)` (`TES5:4263`) | `IBookGetter.Description` (`Book_Generated.cs:1459`) | `wbLString` (non-KC) -> **case-insensitive** (contrast FO4 `BOOK.CNAM` `wbLStringKC`; `BOOK.DESC` `BookText` IS `wbLStringKC`!) |
| 3 | `FACT` | `MNAM` | `wbLString(MNAM, 'Male Title', 0, cpTranslate)` (`TES5:5048`) | `IRankGetter.Title.Male` (`Rank_Generated.cs:514`, `IGenderedItemGetter<ITranslatedStringGetter?>?`) | `wbLString` (non-KC) -> **case-insensitive** |
| 4 | `FACT` | `FNAM` | `wbLString(FNAM, 'Female Title', 0, cpTranslate)` (`TES5:5049`) | `IRankGetter.Title.Female` (`Rank_Generated.cs:514`) | `wbLString` (non-KC) -> **case-insensitive** |
| 5 | `GMST` | `DATA` (`s*`) | `wbLString('Name', 0, cpTranslate)` (`TES5:5222`) | `IGameSettingStringGetter.Data` (`GameSettingString_Generated.cs:499`) | `wbLString` (non-KC) -> **case-insensitive** |
| 6 | `PERK` | `EPF2` | `wbLString(EPF2, 'Button Label', 0, cpTranslate)` (`TES5:5973`) | `IAPerkEffectGetter.ButtonLabel` (`APerkEffect_Generated.cs:649`) | `wbLString` (non-KC) -> **case-insensitive** |
| 7 | `PERK` | `EPFD` `{7}` | `{7} wbLString('Text', 0, cpTranslate)` (`TES5:5993`) | `IPerkEntryPointSetTextGetter.Text` (`PerkEntryPointSetText_Generated.cs:431`) | `wbLString` (non-KC) -> **case-insensitive** |
| 8 | `BPTD` | `BPTN` | `wbLString(BPTN, 'Part Name', 0, cpTranslate)` (`TES5:6009`) | `IBodyPartGetter.Name` (`BodyPart_Generated.cs:1581`) | `wbLString` (non-KC) -> **case-insensitive** |
| 9 | `MESG` | `ITXT` | `wbLString(ITXT, 'Button Text', 0, cpTranslate)` (`TES5:6544`) | `IMessageButtonGetter.Text` (`MessageButton_Generated.cs:554`) | `wbLString` (non-KC) -> **case-insensitive** (contrast FO4 `MESG.ITXT` `wbLStringKC`!) |
| 10 | `NPC_` | `SHRT` | `wbLString(SHRT, 'Short Name', 0, cpTranslate)` (`TES5:8372`) | `INpcGetter.ShortName` (`Npc_Generated.cs:3125`) | `wbLString` (non-KC) -> **case-insensitive** (contrast FO4 `NPC_.SHRT` `wbLStringKC`!) |
| 11 | `REGN` | `RDMP` | `wbLString(RDMP, 'Map Name', 0, cpTranslate)` (`TES5:9918`) | `IRegionMapGetter.Name` (`RegionMap_Generated.cs:473`) | `wbLString` (non-KC) -> **case-insensitive** (also `wbREGNMapDontShow` §4.2) |
| 12 | `FLOR` | `RNAM` | `wbLString(RNAM, 'Activate Text Override', 0, cpTranslate)` (`TES5:10203`) | `IFloraGetter.ActivateTextOverride` (`Flora_Generated.cs:1202`) | `wbLString` (non-KC) -> **case-insensitive** (contrast FO4 `FLOR.RNAM` `wbLStringKC`!) |
| 13 | `WOOP` | `TNAM` | `wbLString(TNAM, 'Translation', 0, cpTranslate, True)` (`TES5:10650`) | `IWordOfPowerGetter.Translation` (`WordOfPower_Generated.cs:585`) | `wbLString` (non-KC) -> **case-insensitive** |
| 14 | `QUST` | `NNAM` (root) | **`wbString(NNAM, 'Description')`** (`TES5:8934`, plain non-localized string!) | `IQuestGetter.Description` (`Quest_Generated.cs:1617`, `Quest.xml:28` `translated="DL"` **SCHEMA BUG!**) | **CRITICAL MUTAGEN BUG**: Mutagen marked `QUST.NNAM` (root) `translated="DL"` (`ITranslatedStringGetter?`), whereas xEdit treats it as plain non-localized `wbString` (case-insensitive)! (Note: `IQuestObjectiveGetter.DisplayText` `NNAM` at `TES5:8759` IS genuine `wbLStringKC`!) |
| 15 | `SNDR` | `FNAM` | `wbBelowVersion(35, FNAM, wbInteger('Flags', itU32, wbFlags(...)))` (`TES5:7504-7512`) | `ISoundDescriptorGetter.String` (`SoundDescriptor_Generated.cs:1118`, `SoundDescriptor.xml:12` `translated="Normal"` **SCHEMA BUG!**) | **CRITICAL MUTAGEN BUG**: NOT a string at all! 4-byte `uint32` flags when `FormVersion < 35`; `cpIgnore` when `FormVersion >= 35` (§8). |

*(All other **66** `ITranslatedStringGetter` properties in `Mutagen.Bethesda.Skyrim` map cleanly to `wbFULL`/`wbFULLReq`/`wbDESC`/`wbDESCReq` or inline `wbLStringKC` — `BOOK.DESC`, `INFO.NAM1`, `INFO.RNAM`, `MGEF.DNAM`, `QUST.CNAM`, `QuestObjective.NNAM` — and are strictly **case-sensitive**.)*

##### D. `dfStringTrim` Fields (`3` Total in `gmSSE`)
| # | Record | Subrecord | xEdit Def & `file:line` | Mutagen `I*Getter` Property & `file:line` | Comparator Rule |
|---|---|---|---|---|---|
| 1 | `DIAL` | `FULL` | `wbFULL.IncludeFlagOnValue(dfStringTrim)` (`TES5:4669`) | `IDialogTopicGetter.Name` (`DialogTopic_Generated.cs:1030`) | Case-sensitive + trim leading/trailing ASCII `<= 0x20` on every language string (note: NOT only `INFO.NAM1`/`RNAM` — **`DIAL.FULL`** is the 3rd `dfStringTrim` field!). |
| 2 | `INFO` | `NAM1` | `wbLStringKC(NAM1, 'Response Text', 0, cpTranslate).IncludeFlagOnValue(dfStringTrim)` (`TES5:7806`) | `IDialogResponseGetter.Text` (`DialogResponse_Generated.cs:895`) | Case-sensitive + trim leading/trailing ASCII `<= 0x20`. |
| 3 | `INFO` | `RNAM` | `wbLStringKC(RNAM, 'Prompt', 0, cpTranslate).IncludeFlagOnValue(dfStringTrim)` (`TES5:7824`) | `IDialogResponsesGetter.Prompt` (`DialogResponses_Generated.cs:1410`) | Case-sensitive + trim leading/trailing ASCII `<= 0x20`. |

---

### A.7 Custom `ctToSortKey` Callbacks, `wbDiv`/`wbDivF`, `SetAfterLoad`, & `SetOptionalFrom` (`gmSSE`)

#### 7.1 `SetToStr` & Inline Integer `ctToSortKey` Callbacks
- **`SetToSortKey`**: **0** occurrences in `wbDefinitionsTES5.pas` / `wbDefinitionsCommon.pas`.
- **`SetToStr` (`42` sites)**: ALL 42 callbacks check `aType = ctToStr`/`ctToSummary`/`ctCheck` and **do NOT modify `ctToSortKey`** (display-only).
- **Inline integer callbacks (`39` sites)**: Most return standard `IntToHex64(aInt, N)` (order-preserving raw integer equality — no special comparator rule needed). **EXACTLY 6 inline callbacks alter semantic equality on `ctToSortKey`**:
  1. **`wbEdgeToStr0/1/2` (`NAVM.NVNM.Triangles[*].Edge 0-1 / 1-2 / 2-0`, `TES5:5501-5503`, `Common:3759-3799`)**: When `Triangle.Flags & (1 << edge) != 0` (**external edge**), `ctToSortKey` dereferences `NVNM\Edge Links[edgeIndex]` and produces `EdgeLink.Navmesh.LoadOrderFormID + IntToHex(EdgeLink.Triangle, 4)`! Because `Edge Links` itself is `cpIgnore`, reindexing `Edge Links` while pointing to the same `(Navmesh FormKey, Triangle)` evaluates as **EQUAL (ITM)**! When internal, compares `MainRecord.LoadOrderFormID + IntToHex(aInt, 4)` (raw edge index).
  2. **`wbVertexToStr0/1/2` (`NAVM.NVNM.Triangles[*].Vertex 0 / 1 / 2`, `TES5:5498-5500`, `Common:4528-4557`)**: `ctToSortKey` dereferences `NVNM\Vertices[vertexIndex]` and returns `Vertex.SortKey[False]` (normalized `(X, Y, Z)` floats)! Reindexing vertices without moving coordinates (while `Vertices` array itself still compares in-order) affects triangle sort keys.
  3. **`wbClmtTime` (`CLMT.TNAM` Sunrise/Sunset Begin/End, `Common:3546-3556`)**: loops `while aInt > 143 do aInt := aInt - 143` BEFORE `ctToSortKey` (`IntToHex64(aInt, 4)`). **CRITICAL MUTAGEN BUG**: `Climate.cs:51-54` throws `ArgumentException` for any raw byte `> 144` (and treats `144` as `24:00` = `00:00` instead of `144 - 143 = 1` = `00:10`)!
  4. **`wbConditionStringToStr` (`CTDA` Param1/Param2 when `String` type, `TES5:3912`, `Common:3613`)**: `ctToSortKey` returns constant `'0'` (and has `cpIgnore` anyway — actual string lives in `CIS1`/`CIS2`).
  5. **`wbConditionTypeToStr` (`CTDA.Type`, `TES5:3976`, `Common:3673`)**: masks/reorders operator + flags bits identically to raw byte bijection (check bits `0xE0` compare op + `0x1F` flags — 1:1 with `Condition.CompareOperator` + `Condition.Flags`, except note unused bits if any).
  6. **`wbVTXTPosition` (`LAND.VTXT.Position`, `Common:4580-4587`)**: `IntToHex64(aInt div 17, 2) + IntToHex64(aInt mod 17, 2)` — bijection on `0..288` (`uint16`), sorts `(row, col)` in row-major order inside sorted `wbArrayS(VTXT)`!

#### 7.2 `wbDiv` & `wbDivF` Integer Formatters (`12` Active in `gmSSE`; `wbMul` = `0`)
**CRITICAL ENGINE DISCOVERY (`wbInterface.pas:23348-23407`)**: `TwbDivDef.ToSortKey` and `TwbDivFDef.ToSortKey` **ROUND-TRIP THROUGH `ToEditValue` -> `FromEditValue`**:
```pascal
Result := PlusMinus[aInt < 0] + IntToHex64(Abs(FromEditValue(ToEditValue(aInt, aElement), aElement)), 16);
```
Because default `aPrecision = wbFloatDigits = 6` (`wbInterface.pas:13235`), most `wbDiv` fields are lossless (`100` -> 2 decimals, `1000` -> 3 decimals, `65535` -> 6 decimals is 1:1 for `uint16`). **HOWEVER, 2 fields specify low explicit `aPrecision = 2` and ARE LOSSY (quantizing distinct raw integers to the same `SortKey`!)**:

| Record | xEdit Field & `file:line` | Formatter | Lossy? | Mutagen Property & Pre-Scaling | Comparator Rule |
|---|---|---|---|---|---|
| `ARMO` | `DNAM` `Armor Rating` (`TES5:4182`) | `itS32`, `wbDiv(100)` (6 dec) | No (exact) | `IArmorGetter.ArmorRating` (`float`, XML `divisor="100"`) | Exact integer / `MathF.Round(v * 100)` |
| `MUSC` | `PNAM\Ducking (dB)` (`TES5:7005`) | `itU16`, `wbDiv(100)` (6 dec) | No (exact) | `IMusicTypeDataGetter.DuckingDecibel` (`float`, `divisor="100"`) | Exact integer / `MathF.Round(v * 100)` |
| `SNDR` | `BNAM\Static Attenuation (db)` (`TES5:7531`) | `itU16`, `wbDiv(100)` (6 dec) | No (exact) | `ISoundDescriptorGetter.StaticAttenuation` (`float`, `divisor="100"`) | Exact integer |
| `SNCT` | `VNAM`/`UNAM` (`TES5:7560-7561`) | `itU16`, `wbDiv(65535)` (6 dec) | No (1:1 for U16) | `ISoundCategoryGetter.StaticVolumeMultiplier`, `.DefaultMenuVolume` (`float`, `divisor="65535"`) | Exact raw `UInt16` (`MathF.Round(v * 65535)`) |
| `REVB` | `DATA\Decay HF Ratio` (`TES5:7650`) | `itU8`, `wbDiv(100)` (6 dec) | No (exact) | `IReverbParametersGetter.DecayHfRatio` (`float`, `divisor="100"`) | Exact raw byte |
| **`INFO`** | `ENAM\Reset Hours` (`TES5:7777`) | `itU16`, **`wbDivF(2730.625, 2)`** | **YES (LOSSY!)** | `IDialogResponseFlagsGetter.ResetHours` (`float`, `divisor="65535" multiplier="24"`) | **Round to 2 decimal places (`Math.Round(v, 2, MidpointRounding.ToEven)`)**! Multiple raw `uint16`s map to identical 2-decimal hours! |
| **`NPC_`** | `ACBS\Level Mult` (`TES5:8324`) | `itU16`, **`wbDiv(1000, 2)`** | **YES (LOSSY!)** + `wbACBSLevelMultAfterLoad` | `IPcLevelMultGetter.LevelMult` (`float`, `NpcConfiguration.cs:78,148` `/1000`) | **Clamp `[0.10f, 10.00f]` (raw `[100, 10000]`) AND round to 2 decimal places**! (e.g., raw `1001` and `1004` both sort as `1.00`!) |
| `NPC_` | `TINV` `Interpolation Value` (`TES5:8472`) | `itU32`, `wbDiv(100)` (6 dec) | No (exact) | `ITintLayerGetter.InterpolationValue` (`float`, `divisor="100"`) | Exact raw integer |
| `PACK` | `PSDT\Duration (Hours)` (`TES5:8533`) | `itU32`, `wbDiv(60, 4)` | No (exact for mins) | `IPackageGetter.ScheduleDurationInMinutes` (`int`, raw minutes!) | Exact integer (`aInt / 60` to 4 decimals is 1:1 on `int32` minutes!) |
| `RGDL` | `RAFD\Projectile`, `Melee` (`TES5:10291-10292`) | `itS32`, `wbDiv(1000)` | No | **MISSING IN MUTAGEN** (`RGDL` not in `Mutagen.Bethesda.Skyrim`) | GAP (§8) |

#### 7.3 Active `SetAfterLoad` Hooks Affecting Semantic Comparison (`21` Sites in `gmSSE`)
Because xEdit runs `AfterLoad` on **BOTH** originating Master and override in memory BEFORE conflict analysis, any in-memory normalization performed by `AfterLoad` can make two binary-different records semantically equal (ITM) in xEdit!
- **No-ops / already ignored in `gmSSE`**:
  - `wbARMOAfterLoad` (`TES5:4184`), `wbARMAAfterLoad` (`4225`), `wbRACEAfterLoad` (`9486`): all call `wbReplaceBODTwithBOD2` (`TES5:1547`), whose first line is **`Exit;`** (disabled due to Dawnguard.esm).
  - `wbLargeRefsAfterLoad` / `wbLargeRefsRNAMAfterLoad` (`Common:10094, 10096`): on `WRLD.RNAM`, already `cpIgnore` + `wbNeverShow`.
  - `wbWorldAfterLoad` (`TES5:10719`, `Common:1312-1343`): calls `wbWorldAfterSet` (which prunes/adds parent-inherited `DNAM`/`LOD Data`/`ICON`/`MNAM`/`NAM2`/`CNAM` based on `Parent Worldspace\PNAM` flags — **NOTE**: affects `WRLD` ITM comparison when parent flags strip child subrecords!).
- **Active semantic normalizations (comparator MUST replicate for strict xEdit parity)**:
  1. **`NPC_.ACBS.LevelMult`** (`wbACBSLevelMultAfterLoad`, `Common:897-910`): clamps raw `uint16` to `[100, 10000]` (`LevelMult` `[0.10f, 10.00f]`).
  2. **`AVIF.CNAM`** (`wbAVIFSkillAfterLoad`, `Common:912-923`, `TES5:6106`): clamps `uint32` values `> 3` to `0` (`IActorValueInformationGetter.CNAM` — raw `ReadOnlyMemorySlice<byte>?`!).
  3. **`CELL`** (`wbCELLAfterLoad`, `TES5:1702-1742, 4393`): (a) expands 1-byte `DATA` to 2-byte flags (Mutagen `Cell.cs:613` already handles this); (b) if `DATA & 2 != 0` (`HasWater`) and `XCLW` absent, synthesizes `XCLW = Default` (`0x7F7FFFFF` / `float.MaxValue`, matching `ICellGetter.WaterHeight`); (c) replaces `XCLW = Min` (`-float.MaxValue` / `0xFF7FFFFF`) with `0.0f`!
  4. **`DOBJ.DNAM`** (`wbDOBJObjectsAfterLoad`, `Common:925-948`, `TES5:6963`): drops entries where `Use == 0`.
  5. **`EFIT` (`ALCH`/`ENCH`/`INGR`/`SCRL`/`SPEL`)** (`wbEFITAfterLoad`, `TES5:1789-1820, 3837-3843`): **Verified no-op in `gmSSE`** — `wbEFIT` in SSE contains only `Magnitude`, `Area`, and `Duration` (no `Actor Value` member), so `ElementNativeValues['Actor Value']` is null and skipped.
  6. **`MESG`** (`wbMESGAfterLoad`, `Common:1053-1069`, `TES5:6547`): when `DNAM & 1 != 0` (`MessageBox`), strips `TNAM` (`IMessageGetter.DisplayTime` ignored when `Flags.HasFlag(Message.Flag.MessageBox)`!).
  7. **`NAVI.NVMI`** (`wbNAVINavmeshInfosAfterLoad`, `Common:1071-1107`, `TES5:5660`): removes `NVMI` entries whose `Navmesh` does not link to a `NAVM` (note `NAVI` is never ITM anyway).
  8. **`PACK.PSDT.Date`** (`wbPACKDateAfterLoad`, `Common:1109-1138`, `TES5:8528`): clamps `ScheduleDate` to `[0, maxDayForMonth]` (`28` for Feb, `30` for Apr/Jun/Sep/Nov, `31` otherwise; `FormVersion < 122` uses 0-based month `+ 1`).
  9. **`PACK.CNAM` Bool** (`wbPACKDataBoolAfterLoad`, `Common:1140-1151`, `TES5:8552`): clamps `> 1` to `1` (Mutagen `PackageDataBool.Data` is `bool`, already normalizes nonzero -> `true`).
  10. **`PERK.DATA.NumRanks`** (`wbPERKNumRanksAfterLoad`, `Common:1153-1165`, `TES5:5911`): normalizes `0` -> `1` (`IPerkGetter.NumRanks`).
  11. **`REFR`** (`wbREFRAfterLoad`, `TES5:1589-1608, 9882`): ONLY when `XLOC` exists: normalizes `XLOC\Level == 0` -> `1` (`ILockDataGetter.Level`) AND removes `XPTL` (`IPlacedObjectGetter.RoomPortal`).
  12. **`REGN.RPLD`** (`wbRPLDAfterLoad`, `Common:1225-1255, 9492`): reverses `IRegionAreaGetter.RegionPointListData` polygon vertex order if `first.X > last.X` (or `first.X == last.X && first.Y > last.Y`).
  13. **`SCRL.SPIT`** (`wbScrollTypeAfterLoad` & `wbScrollCastAfterLoad`, `Common:1257-1281`, `TES5:10058, 10065`): forces `IScrollGetter.Type = 0` (`Spell`) and `CastType = 3` (`Scroll`) — effectively normalizing/ignoring invalid values on `IScrollGetter.Type` and `.CastType`!
  14. **`WEAP.DNAM`** (`wbWEAPAfterLoad`, `TES5:1615-1649, 10561`): **CLEARS TWO RANDOM CK-CORRUPTED FLAGS** on every `WEAP`: masks off **`DNAM\Flags` bit 6 (`0x0040`)** (`IWeaponDataGetter.Flags`) and **`DNAM\Flags2` bit 8 (`0x0100`)** (`IWeaponDataGetter.Flags2`)! **CRITICAL FOR PARITY** — CK randomly flips these two bits on Skyrim `WEAP` records!

#### 7.4 `SetOptionalFrom` (`esOptionalAndMissing` All-Zero Tail Equivalence — `38` Active Structs in `gmSSE`)
When xEdit truncates a struct at or after its `SetOptionalFrom(N)` member index, missing trailing members have state `esOptionalAndMissing` and compare equal to explicit all-zero values in the override (and vice versa). All **38** active `SetOptionalFrom` structs in `gmSSE` (`sec7_xedit_callbacks_raw.txt:104-142`):
- **Common (`4`)**: `wbAmbientColors` (`CELL`/`LGTM`/`WTHR`, from index 1), `wbCellGrid` (`CELL.XCLC`, from index 2 — `Flags`), `wbLeveledListEntry` (`LVLO`, from index 3).
- **TES5 (`34`)**: `ReferenceRecord`/`ACHR`/`REFR` `XLKR` (from 1), `ReferenceRecord` `XPWR` (from 1), `wbBODT`/`wbBODTBOD2` (from 3), `VMAD` Fragmented (`INFO`/`PACK`/`PERK`/`QUST`/`SCEN`, from 3), `AMMO.DATA` (from 4), `CELL.XCLL` (from 11), `SPGD.DATA` (from 10), `CSTY` `CSGD`/`CSME`/`CSCR`/`CSLR` (from 0!), `EFSH.DATA` (from 0!), `ENCH.ENIT` (from 8), `FACT.CRVA` (from 7), `PROJ.DATA` (from 22), `EXPL.DATA` (from 10), `IMGS.DNAM` (from 3), `CAMS.DATA` (from 8), `IPCT.DATA` (from 4), `MATO.DATA` (from 8), `RACE` `wbPHWT`/`DATA` (from 8 / 29), `REFR` `XPWR`/`XLTW`/`XLOC`/`XRGB` (from 1 / 4 / 4 / 1), `STAT.DNAM` (from 2), `WATR.DNAM` (from 36).
- **Mutagen mapping**: Mutagen expresses truncated struct tails via `*DataTypeState` `Break0`/`Break1` flags (which MUST be ignored per §3.5) and defaults omitted fields to `0` (`default(T)`) — **matching xEdit `esOptionalAndMissing` automatically** whenever `*DataTypeState` is ignored AND omitted tail fields equal `0` (verify non-zero default fields like `CellGrid.Flags` / `Break` flags do not inject synthetic non-zero defaults!).

---

### A.8 Gaps, Mutagen `0.54.4` Bugs, `<ByteArray>` Audit & `SkyrimSemanticRules` Special-Handling Catalog

#### 8.1 Missing Whole Records in `Mutagen.Bethesda.Skyrim` (`6` of `134` xEdit Signatures)
`wbDefinitionsTES5.pas` registers **134** record signatures; `Mutagen.Bethesda.Skyrim` models **128** (`sec7_tail_and_rec_diff.txt:383-392`):
- **Missing (`6`)**: `CLDC` (empty `EDID`-only legacy), `PLYR` (`EDID` + `PLYR` FormID), `PWAT` (empty `EDID`-only legacy), `RGDL` (Ragdoll, full struct with `wbUnused`/`wbDiv`), `SCOL` (Static Collection, `wbStaticPartPlacements` with `wbFloatAngle`), `SCPT` (empty `EDID`-only legacy, present in `Skyrim.esm`).
- **Comparator rule**: If a target plugin overrides any of these 6 signatures, `RecordLocator` sees them, Mutagen cannot model them -> **fail-safe non-ITM with informational warning** (matching ADR-0005).

#### 8.2 `wbByteColors` Alpha-Byte Padding Trap (`37` `<Color binaryType="Alpha">` + `2` `<ByteArray>` = `39` Properties!)
Across all **51** `<Color>` tags in `Mutagen.Bethesda.Skyrim` XMLs:
- **ONLY `6` `<Color binaryType="Alpha">` properties map to live 4-byte `wbByteRGBA`** (compare `R, G, B, A` all 4 bytes):
  1. `IKeywordGetter.Color` (`KYWD.CNAM`, `TES5:5232`)
  2. `ILocationReferenceTypeGetter.Color` (`LCRT.CNAM`, `TES5:5237`)
  3. `IActionRecordGetter.Color` (`AACT.CNAM`, `TES5:5242`)
  4. `ILocationGetter.Color` (`LCTN.CNAM`, `TES5:6429`)
  5. `IColorRecordGetter.Color` (`CLFM.CNAM`, `TES5:7637`)
  6. `ITintLayerGetter.Color` (`NPC_.TINC`, `TES5:8471`)
- **`1` `<Color binaryType="AlphaFloat">` maps to live 4-float `wbFloatRGBA`**: `IColorFrameGetter.Color` (`IMAD`, `Common:8527`) — compare `R, G, B, A`.
- **ALL OTHER `37` `<Color binaryType="Alpha">` properties map to `wbByteColors` (3-byte RGB + `wbUnused(1)` Alpha!)** — comparator MUST compare **RGB ONLY (`Color.R`, `Color.G`, `Color.B`; ignore `Color.A`)**:
  - `IAmbientColorsGetter`: `DirectionalXPlus`, `DirectionalXMinus`, `DirectionalYPlus`, `DirectionalYMinus`, `DirectionalZPlus`, `DirectionalZMinus`, `Specular` (`7`)
  - `IDecalGetter.Color` (`1`), `IActivatorGetter.MarkerColor` (`1`), `ICollisionLayerGetter.DebugColor` (`1`), `ILightGetter.Color` (`1`), `IRegionGetter.MapColor` (`1`)
  - `ICellLightingGetter`: `AmbientColor`, `DirectionalColor`, `FogNearColor`, `FogFarColor` (`4`)
  - `ILightingTemplateGetter`: `AmbientColor`, `DirectionalColor`, `FogNearColor`, `FogFarColor` (`4`)
  - `IEffectShaderGetter`: `FillColorKey1`, `FillColorKey2`, `FillColorKey3`, `EdgeEffectColor`, `ColorKey1`, `ColorKey2`, `ColorKey3`, `EdgeColor` (`8`)
  - `ILinkedReferenceColorGetter`: `Start`, `End` (`2`)
  - `IWaterGetter`: `ShallowColor`, `DeepColor`, `ReflectionColor` (`3`)
  - `IWeatherColorGetter`: `Sunrise`, `Day`, `Sunset`, `Night` (`4`)
- **`2` raw `<ByteArray>` `wbByteColors`**: `IFloraGetter.PNAM` (`TES5:10202`) & `IFurnitureGetter.PNAM` (`TES5:5133`) — compare bytes `[0..2]` ONLY (ignore byte `[3]` `wbUnused(1)`!).
- **`1` split `wbFloatRGBA`**: `IPlacedPrimitiveGetter` (`REFR.XPRM`, `PlacedObject.xml:90-91`, `TES5:9641`) splits `wbFloatRGBA` into `.Color` (`NoAlphaFloat`, RGB) + `.Unknown` (`Single`, Alpha!) — apply `Clamp(v * 255, 0, 255)` rounded to 0 digits on `.Unknown` too!

#### 8.3 Confirmed Mutagen `0.54.4` Schema, Parser & Overlay Bugs in `Mutagen.Bethesda.Skyrim`
1. **`IPerkQuestEffectGetter.Stage` / `.Unknown` (`Perk.xml:40-41` vs `TES5:5928-5929`)**: Mutagen reads `Stage` as `UInt8` + `Unknown` as `ByteArray(3)`, whereas xEdit defines `Quest Stage` as `itU16` + `wbUnused(2)`! **`Unknown[0]` is the LIVE high byte of `Quest Stage`; only `Unknown[1..2]` are `wbUnused(2)`!**
2. **`IEnableParentReferenceGetter.Grid` (`Location.xml:106` vs `TES5:6400-6418`, `ACEP`/`LCEP`)**: Mutagen parses `Flags (itU8)` + `wbUnused(3)` as `P2Int16 Grid` (`swapCoords="true"`), leaking 3 `wbUnused` bytes! Compare ONLY low byte (`Grid.Y & 0xFF` — verify byte 0 after `swapCoords`, i.e., raw offset `+8`!).
3. **`IWeaponGetter.Unused` (`WEAP.NNAM`, `Weapon.xml:29` vs `TES5:10460`)**: Named `Unused` (`ReadOnlyMemorySlice<byte>?`), but xEdit defines `wbString(NNAM, 'Embedded Weapon Node')` — **LIVE case-insensitive string**, NOT unused!
4. **`ISoundDescriptorGetter.String` (`SNDR.FNAM`, `SoundDescriptor.xml:12` vs `TES5:7504-7512`)**: Modeled as `ITranslatedStringGetter?` (`translated="Normal"`), whereas xEdit defines `wbBelowVersion(35, FNAM, wbInteger('Flags', itU32, wbFlags(...)))`! Must ignore when `FormVersion >= 35`, and compare raw 4-byte flags (not localized string!) when `FormVersion < 35`.
5. **`IQuestGetter.Description` (`QUST.NNAM`, `Quest.xml:28` vs `TES5:8934`)**: Modeled as `ITranslatedStringGetter?` (`translated="DL"`), whereas xEdit defines plain non-localized `wbString(NNAM, 'Description')` (case-insensitive!).
6. **`IWeatherGetter.CloudTextures` (`Weather.cs:63, 406` vs `Common:9727-9758`)**: `WeatherBinaryOverlay._cloudTextures` allocates only `29` elements (`00TX..L0TX`), while xEdit defines `32` cloud layers (`00TX..O0TX`)! Layers 29–31 (`M0TX`/`N0TX`/`O0TX`) throw `ArgumentException` in `FillCloudTexture` (`layer > 29`)!
7. **`INavmeshTriangleGetter.Vertices` (`NavigationMesh.xml:47` vs `TES5:5498-5500`)**: Signed `P3Int16` instead of `itU16` — cast `(ushort)` before dereferencing `Vertices` for `wbVertexToStr`.
8. **`IClimateGetter` Sunrise/Sunset (`Climate.cs:51-54` vs `Common:3546-3556`)**: Throws `ArgumentException` for raw byte `> 144`, and maps `144` to `00:00` instead of xEdit's `while aInt > 143 do aInt -= 143`.
9. **`PartialForm` (`0x4000`) omitted from ALL Skyrim XMLs**: Zero Skyrim XML files set `partialForm="true"`; comparator MUST check `(MajorRecordFlagsRaw & 0x4000) != 0` directly on `CELL`, `DIAL`, and `WRLD`.
10. **`CellBinaryOverlay.CustomEnd` interleaved-`NAVM` overwrite bug (`Cell.cs:568-578`)**: Already neutralized by ADR-0005 (`RecordLocator` + direct `NavigationMesh.CreateFromBinary`).
11. **`ColorBinaryType.NoAlphaFloat` / `AlphaFloat` unclamped wrap-around**: Mutagen casts `(byte)(f * 255)` without clamping `[0, 1]` (§2.2).
12. **`BodyTemplate.ActsLike44` (`BodyTemplate.cs:46,126`)**: Synthetic Mutagen serialization helper flag — MUST be ignored in ITM comparison!

#### 8.4 Critical `<ByteArray>` Properties (`107` Total in `Mutagen.Bethesda.Skyrim`) Requiring Special Handling
- **UNREMAPPED `FormID` `<ByteArray>` Properties (`4` LIVE — raw byte comparison FAILS across differing master indices!)**:
  1. `INavigationMeshInfoMapGetter.NVSI` (`NAVI.NVSI`, `TES5:5673`): **SORTED `wbArrayS` of `NAVM` FormIDs** (note `NAVI` is never ITM in QAC, but still unremapped FormIDs!).
  2. `IPlacedObjectGetter.XORD` (`REFR.XORD`, `TES5:9652`): 4× `REFR` FormIDs (`Right`, `Left`, `Bottom`, `Top`) — MUST decode as 4 remapped `FormKey`s!
  3. `IPackageDataTopicGetter.TPIC` (`PACK.TPIC`, `TES5:8581`): 1× `DIAL` FormID — MUST decode as remapped `FormKey`!
  4. `IWaterGetter.GNAM` (`WATR.GNAM`, `TES5:10420-10424`): 3× `WATR` FormIDs (`Daytime`, `Nighttime`, `Underwater`, `cpNormal` despite `(Unused)` in name!) — MUST decode as 3 remapped `FormKey`s!
- **Opaque Structs Containing `wbFloatAngle` / `wbUnused` / `wbFloatColors` / `wbString`**:
  - `IPlacedObjectGetter.RagdollData` & `IPlacedNpcGetter.RagdollData` (`XRGD`, `Common:9472`): array of 28-byte `[u8 BoneId, wbUnused(3), Vec3 Pos, Vec3Rot Rot (3× wbFloatAngle)]` — MUST decode structurally!
  - `IImageSpaceGetter.ENAM` (`IMGS.ENAM`, `TES5:5736`): legacy struct containing `wbFloatColors` RGB floats — decode structurally if present!
  - `IWeaponGetter.Unused` (`WEAP.NNAM`, `TES5:10460`) & `IWeatherGetter.DNAM`/`CNAM`/`ANAM`/`BNAM` (`TES5:10566-10569`): `wbString` (case-insensitive null-terminated strings, NOT raw bytes!).
  - `IFloraGetter.PNAM` & `IFurnitureGetter.PNAM`: `wbByteColors` (compare bytes `[0..2]`, ignore `[3]`).
  - `IActorValueInformationGetter.CNAM` (`TES5:6101-6106`): `uint32` clamped `> 3 -> 0` (`wbAVIFSkillAfterLoad`).
  - `IActorValuePerkNodeGetter.FNAM` (`TES5:6116-6126`): hidden (`DontShow`) on root node (`index 0 && Perk.IsNull && Index == 0`).
  - `IPerkQuestEffectGetter.Unknown` (`Perk.xml:41`): byte `[0]` is LIVE `Quest Stage` high byte; bytes `[1..2]` are `wbUnused(2)`.
  - `ISimpleModelGetter.Data` / `IModelBehaviorGetter.Data` / `IModelBodyTextureGetter.Data` / `IBodyPartGetter.TextureFilesHashes` / `IDebrisModelGetter.TextureFileHashes` / `IProjectileGetter.TextureFilesHashes` (`wbModelInfo`): `cpIgnore` if `FormVersion < 38`, `cpBenign` (live) if `FormVersion >= 38` (§4.3).
  - **Completely Ignored `<ByteArray>`s (`wbUnused` / `cpIgnore` / `DontShow`)**: `CTDA.Unknown1`, `XESP.Unknown`, `CELL.LNAM`, `CSTY.CSMD`, `DialogResponse.Unknown2`/`Unknown3`, `DLVW.ENAM`/`DNAM`, `GRAS.Unknown3`, `MATO.<unnamed>` (`DNAM`), `MESG.INAM`, `RankPlacement.Fluff`, `PerkPlacement.Fluff`, `PlayerSkills.Unused2`, `PACK.Unknown3`, `PackageFlagsOverride.Unknown`, `PackageBranch.PFOR` (when templated), `Patrol`/`DialogResponsesUnknownData`/`PackageEvent`/`QuestLogEntry`/`ScenePhaseUnusedData` `SCHR`/`SCDA`/`SCTX`/`QNAM`/`SCRO`/`TNAM` (`wbNeverShow`), `LockData.Unused`/`Unused2`, `RegionObject.Unknown2`, `SOUN.FNAM`/`SNDD`, `SOPM.CNAM`, `SoundOutputAttenuation.Unknown2`, `STAT.Unused`, `WATR.MNAM`, `WeaponData.Unused`, `CriticalData.Unused2`, `WRLD.OFST`, `SkyrimModHeader.TypeOffsets`/`Deleted` (plus `INavigationMeshDataGetter.NavmeshGrid`: live `cpNormal` structured grid — note compare byte-exact or per-cell uint16).
  - **All other `<ByteArray>`s** (e.g., `CELL.OcclusionData` `TVDT`, `REFR.RagdollBipedData` `XRGB`, `REFR.DistantLodData` `XLOD`, `REFR.XCVL`/`XCZA`, `NAVM.ONAM`/`PNAM`/`NNAM`, `Race.Morph.Data`, `SCEN.VNAM`/`LNAM`, `SOPM.FNAM`/`SNAM`/`Curve`, `TREE.Unknown`, `WATR.Unknown`/`Unknown3`/`Unknown5`, `WeaponData.Unknown3`, `WTHR.LNAM`/`ONAM`/`NAM2`/`NAM3`, `WRLD.MaxHeight.CellData`): **LIVE `cpNormal`/`cpBenign`** (MUST NOT be ignored!).

#### 8.5 GRUP Child Collections Embedded on Mutagen MajorRecords (MUST Exclude From MajorRecord ITM!)
When comparing a container MajorRecord (`CELL`, `WRLD`, `DIAL`) itself for ITM, Mutagen attaches its sibling child `GRUP`s onto the MajorRecord getter interface. The compiled property-graph comparator MUST exclude all of them (each child record is evaluated independently via `RecordLocator`):
- `ICellGetter`: `Landscape`, `NavigationMeshes`, `Persistent`, `Temporary`, `Timestamp`, `UnknownGroupData`, `PersistentTimestamp`, `PersistentUnknownGroupData`, `TemporaryTimestamp`, `TemporaryUnknownGroupData` (`Cell.xml:54-67`).
- `IWorldspaceGetter`: `TopCell`, `SubCells`, `SubCellsTimestamp`, `SubCellsUnknown` (`Worldspace.xml:46-49`).
- `IDialogTopicGetter`: `Responses`, `Timestamp` (`DialogTopic.xml:18-20`).

---

## Part B: Fallout 4 (`gmFO4`) -> `Mutagen.Bethesda.Fallout4` (`Fallout4SemanticRules`)

### B.0 Core `gmFO4` Engine & Comparison Mechanics

1. **Game Mode Registration (`TES5Edit/Core/wbDefinitionsFO4.pas:20, 13290-13311`)**:
   - `TwbGameDefFO4 = class(TwbGameDefCommon)` serves `[gmFO4, gmFO4VR]`.
   - Active `gmFO4` vs `gmFO4VR` branches in `wbDefinitionsFO4.pas` are strictly limited to: `DOBJ` VR default-object enum additions (`L8546`) and DLC/HEDR/hardcoded-range metadata (`L13290-13307`). No structural ITM comparison rule differs between `gmFO4` and `gmFO4VR` except `gcPartialCellsFromGameMasterOnly` (`wbInterface.pas:6837-6838`), which is enabled ONLY for `gmFO4` (not `gmFO4VR`).
2. **Capabilities Active in `gmFO4` (`TES5Edit/Core/wbInterface.pas:6825-6877`)**:
   - `gcCompressedRecords`, `gcHardcodedPlayerRef`, `gcDeletedRecordKeepsBaseRecord`, `gcWorkbenchRecipes`, `gcNPCRelationships`, `gcQuestScenesAndDialogue`, `gcPartialCellsFromGameMasterOnly` (`gmFO4` only), `gcConditionWrapsCTDA`, `gcBoolGameSettings`, `gcMasterFlagFromExtension`, `gcResourceKeyCRC32NoExtension`, `gcWeatherExtendedColors`, `gcWeatherFogPower`, `gcWeatherFogMax`, `gcVWDInTemporary`, `gcVWDAsQuestChildren`, `gcOffsetDataPerFile`.
   - **NOT active in `gmFO4`**: `gcModelTextureFileHashList` (`L6861-6862`, TES3–FNV only), `gcCanSortINFO` (`L6873-6874`, TES4–SSE only), `gcPrecombinedMeshPerCell` (`L6839`, FO76 only).
3. **Conflict Status & QAC Removal Rule (`TES5Edit/Core/wbConflict.pas:440-760, 1705-1765`)**:
   - An override is removed as ITM when `ConflictAll = ctIdenticalToMaster` (`wbConflict.pas:1728-1748`), OR when `GetSignature = 'NAVM'` and `ConflictAll = ctConflictBenign`.
   - `cpIgnore` elements and `DontShow = True` elements are skipped entirely during conflict comparison (`wbConflict.pas:445-560`).
   - `cpNormalIgnoreEmpty`: if an element is empty/zero/missing on one side and missing on the other, conflict is ignored (`wbConflict.pas:503-520`).
   - `cpBenignIfAdded` (`TES5Edit/Core/wbConflict.pas:579-590`): when the subrecord does NOT exist on the master (`not Assigned(FirstElementNotIgnored)`) and IS added on the override (`not SameAsFirst and SameAsLast`), xEdit downgrades it (`ThisPriority := cpBenign; Priority := cpBenign; SameAsFirst := True`) so `ConflictThis` stays `ctIdenticalToMaster` (removed by QAC if no other differences exist). If the master ALREADY has the subrecord and the override modifies or removes it, it evaluates as `cpNormal` (`ctConflictWins`, NOT ITM).
   - `esOptionalAndMissing` (`wbImplementation.pas:FlagAsOptionalAndMissing`, `wbConflict.pas:525-545`): for structs with `.SetOptionalFrom(k)`, trailing fields at index `>= k` omitted due to shorter subrecord size are treated as equal to explicit all-zero bytes (`0`, `0.0`, `FormKey.Null`, `false`, empty).
   - **Multiset Sorted Matching (`wbConflict.pas:850-908`)**: Sorted containers align elements by `DisplaySortKey[False]`; duplicate keys receive `<0000>`, `<0001>`, ... (`DupCounter`) suffixes. Thus sorted containers are compared as **multisets** (order-independent, duplicate-count-exact), NOT deduplicated sets.

---

### B.1 Sorted Arrays & Containers (`wbArrayS`, `wbRArrayS`, `SetIsSorted`)

#### 1.1 Verification of Auxiliary Constructors
- `wbRStructsSK` (`TES5Edit/Core/wbInterface.pas:12771`, wraps `wbRArrayS`): **0 usages** in `wbDefinitionsFO4.pas` and `wbDefinitionsCommon.pas`.
- `wbMarker(..., aSorted := True)`: **0 usages** in `gmFO4` (`wbMarkerReq(ANAM)` at `wbDefinitionsFO4.pas:9040` is unsorted).
- `SetIsSorted`: **1 usage** in `gmFO4` — `FLST.LNAM` (`wbDefinitionsFO4.pas:7514-7516`), whose callback `wbFLSTLNAMIsSorted` (`wbDefinitionsFO4.pas:1377-1395`) **unconditionally returns `False`**! Therefore `IFormListGetter.Items` is **UNSORTED** in Fallout 4.
- `Sorted := True`: **1 procedural usage** in `wbCheckMorphKeyOrder` (`wbDefinitionsFO4.pas:1943-2015`, called by `wbNPCAfterLoad` at `L10426`), which dynamically reorders `NPC_.MSDK` (`MorphKeys`) and `NPC_.MSDV` (`MorphValues`) in lockstep to match the master's `MSDK` order when `override.Count >= master.Count` and all keys align. In Mutagen (`INpcGetter.Morphs`), compare `Morphs` as an unordered `(Key -> Value)` map when key sets match (see Section 7.4).

#### 1.2 Critical Sortedness Traps in `gmFO4`
1. **`REFR.XLKR` is UNSORTED, while `ACHR.XLKR` and `APlacedTrap.XLKR` ARE SORTED**:
   - `REFR.XLKR`: `wbRArray('Linked References', wbStruct(XLKR, ...))` (`wbDefinitionsFO4.pas:11631`) -> **UNSORTED** (`IPlacedObjectGetter.LinkedReferences`).
   - `ACHR.XLKR`: `wbRArrayS('Linked References', wbStructSK(XLKR, [0], ...))` (`wbDefinitionsFO4.pas:4489`) -> **SORTED** by `KeywordOrReference` (`IPlacedNpcGetter.LinkedReferences`).
   - `PARW`/`PBAR`/`PBEA`/`PCON`/`PFLA`/`PGRE`/`PHZD`/`PMIS` (`ReferenceRecord`): `wbRArrayS('Linked References', wbStructSK(XLKR, [0], ...))` (`wbDefinitionsFO4.pas:3159`) -> **SORTED** by `KeywordOrReference` (`IAPlacedTrapGetter.LinkedReferences`).
2. **`IKeywordedGetter<IKeywordGetter>.Keywords` — 2 of 29 Types Are UNSORTED**:
   - **27 types** use `wbKeywords` (`wbDefinitionsCommon.pas:8994`, `wbArrayS(KWDA, ...)`): **SORTED** (`ACTI`, `ALCH`, `AMMO`, `ARMO`, `ARTO`, `BOOK`, `CONT`, `DOOR`, `FLOR`, `FURN`, `IDLM`, `INGR`, `INNR`, `KEYM`, `LCTN`, `LIGH`, `MGEF`, `MISC`, `MSTT`, `NPC_`, `QUST`, `RACE`, `SCEN`, `SPEL`, `TACT`, `TERM`, `WEAP`).
   - **2 types** implement `IKeywordedGetter<IKeywordGetter>` in Mutagen but are **UNSORTED** in xEdit:
     - `ISoundKeywordMappingGetter.Keywords` (`KSSM.KNAM`, `wbDefinitionsFO4.pas:12330`: `wbRArray`) -> **UNSORTED**!
     - `IObjectTemplateGetter<T>.Keywords` (`OBTS.Keywords`, `wbDefinitionsFO4.pas:5444`: `wbArray`) -> **UNSORTED**!
   - Comparator MUST NOT blindly apply sorted semantics to `IKeywordedGetter<IKeywordGetter>.Keywords` without excluding `ISoundKeywordMappingGetter` and `IObjectTemplateGetter<T>`.
3. **`FLST.LNAM` (`IFormListGetter.Items`) is UNSORTED** (`wbDefinitionsFO4.pas:1377-1395, 7514-7516`).
4. **All `wbArrayS`/`wbRArrayS` use multiset semantics** (`wbConflict.pas:850-908`) — sort elements by their full element sort key (primary xEdit `SK` fields, tie-broken by remaining element fields so multiset comparison is exact even on duplicate primary sort keys).

#### 1.3 Exhaustive Table of All 118 Active Sorted Containers in `gmFO4`

*(Plus `FLST.LNAM` documented as dynamically unsorted and `NPC_.Morphs` documented under `AfterLoad`.)*

| # | Record Sig(s) | xEdit Subrecord / Path | xEdit Source (`file:line`) | Sort-Key Fields (`SK` / Primitive) | Mutagen `I*Getter` Property Path & CLR Type | Notes / Special Handling |
| ---: | --- | --- | --- | --- | --- | --- |
| 1 | `ACTI`, `ALCH`, `AMMO`, `ARMO`, `ARTO`, `BOOK`, `CONT`, `DOOR`, `FLOR`, `FURN`, `IDLM`, `INGR`, `INNR`, `KEYM`, `LCTN`, `LIGH`, `MGEF`, `MISC`, `MSTT`, `NPC_`, `QUST`, `RACE`, `SCEN`, `SPEL`, `TACT`, `TERM`, `WEAP` (27) | `KWDA` (`wbKeywords`) | `wbDefinitionsCommon.pas:8994` | Primitive `FormID` (`Keyword`) | `IKeywordedGetter<IKeywordGetter>.Keywords` (`IReadOnlyList<IFormLinkGetter<IKeywordGetter>>?`) | **EXCLUDE** `ISoundKeywordMappingGetter` & `IObjectTemplateGetter<T>` (unsorted!). |
| 2 | All `IScriptedGetter` (via `wbVMAD` + 6 fragmented VMADs) | `VMAD\Scripts` (`wbVMADScripts`) | `wbDefinitionsFO4.pas:3819` | `wbScriptEntry` `SK([0])`: `ScriptName` (CI `wbLenString`) | `IAVirtualMachineAdapterGetter.Scripts` (`IReadOnlyList<IScriptEntryGetter>`) | `ScriptName` compared case-insensitively (`wbLenString`). |
| 3 | All `IScriptedGetter` | `VMAD\Scripts[*]\Properties` (`wbScriptProperties`) | `wbDefinitionsFO4.pas:3759` | `SK([0])`: `propertyName` (CI `wbLenString`) | `IScriptEntryGetter.Properties` (`IReadOnlyList<IScriptPropertyGetter>`) | `Name` compared case-insensitively. |
| 4 | All `IScriptedGetter` | `VMAD\...\Struct` (`wbScriptPropertyStruct`) | `wbDefinitionsFO4.pas:3691` | `SK([0])`: `memberName` (CI `wbLenString`) | `IScriptStructPropertyGetter.Members` / `IScriptStructListPropertyGetter.Structs[*].Members` (`IReadOnlyList<IScriptPropertyGetter>`) | `Name` compared case-insensitively. |
| 5 | `PERK`, `TERM` | `VMAD\Script Fragments\Fragments` (`wbVMADFragmentedPERK`) | `wbDefinitionsFO4.pas:3894` | `SK([0])`: `Fragment Index` (`u32`) | `IPerkScriptFragmentsGetter.Fragments` (`IReadOnlyList<IPerkScriptFragmentGetter>`); `IScriptFragmentsIndexedGetter.Fragments` (`IReadOnlyList<IScriptFragmentIndexedGetter>`) | Note Mutagen splits `u32` into `UInt16 Index/FragmentIndex` + `Int16 Unknown` (both LIVE!). Sort key is full 32-bit `(Unknown << 16) \| Index`. |
| 6 | `QUST` | `VMAD\Script Fragments\Fragments` (`wbVMADFragmentedQUST`) | `wbDefinitionsFO4.pas:3928` | `SK([0, 1])`: `Quest Stage` (`u32`), `Quest Stage Index` (`u32`) | `IQuestAdapterGetter.Fragments` (`IReadOnlyList<IQuestScriptFragmentGetter>`) | Mutagen splits `u32 Quest Stage` into `UInt16 Stage` + `Int16 Unknown` (both LIVE!). |
| 7 | `QUST` | `VMAD\Aliases` (`wbVMADFragmentedQUST`) | `wbDefinitionsFO4.pas:3945` | `SK([0])`: `Object` (`wbScriptPropertyObject`: `FormID` + `Alias`) | `IQuestAdapterGetter.Aliases` (`IReadOnlyList<IQuestFragmentAliasGetter>`) | `Property.Unused` (`wbUnused(2)`) ignored in sort key. |
| 8 | `QUST` | `VMAD\Aliases[*]\Alias Scripts` (`wbVMADFragmentedQUST`) | `wbDefinitionsFO4.pas:3950` | `wbScriptEntry` `SK([0])`: `ScriptName` | `IQuestFragmentAliasGetter.Scripts` (`IReadOnlyList<IScriptEntryGetter>`) | Nested inside `Aliases`. |
| 9 | `SCEN` | `VMAD\Script Fragments\Phase Fragments` (`wbVMADFragmentedSCEN`) | `wbDefinitionsFO4.pas:3984` | `SK([1, 0])`: `Phase Index` (`u32`), `Phase Flag` (`u8`) | `ISceneScriptFragmentsGetter.PhaseFragments` (`IReadOnlyList<IScenePhaseFragmentGetter>`) | **GAP**: Mutagen swaps widths (`UInt8 Index` + `UInt32 Unknown` vs xEdit `UInt32 Phase Index` + `SByte Unknown`, `Scene.xml:41-42`). |
| 10 | `ACTI`, `ALCH`, `AMMO`, `ARMO`, `BOOK`, `CONT`, `DOOR`, `FLOR`, `FURN`, `INGR`, `KEYM`, `LIGH`, `MISC`, `MSTT`, `NPC_`, `PROJ`, `TACT`, `WEAP` (18) | `DEST\DAMC` (`wbDEST` Resistances) | `wbDefinitionsFO4.pas:4224` | `SK([0])`: `Damage Type` (`FormID`) | `IDestructibleGetter.Resistances` (`IReadOnlyList<IResistanceDestructibleGetter>?`) | `Stages` (`DSTD`) is UNSORTED (`wbRArray`). |
| 11 | `ACTI`, `FURN`, `NAVM`, `STAT` (4) | `NVNM\Door Links` (`wbNVNM`) | `wbDefinitionsFO4.pas:4348` | `SK([0, 2])`: `Triangle` (`s16`), `Door Ref` (`FormID`) | `INavmeshGeometryGetter.DoorTriangles` (`IReadOnlyList<IDoorTriangleGetter>`) | `Vertices`, `Triangles`, `Cover`, `CoverTriangleMappings`, `Waypoints`, `GridArrays` are UNSORTED. `EdgeLinks` is `cpIgnore`. |
| 12 | `PARW`, `PBAR`, `PBEA`, `PCON`, `PFLA`, `PGRE`, `PHZD`, `PMIS` (8) | `XPWR` (`Reflected/Refracted By`) | `wbDefinitionsFO4.pas:3150` | `SK([0])`: `Reference` (`FormID`) | `IAPlacedTrapGetter.Reflections` (`IReadOnlyList<IWaterReflectionGetter>`) | `Type` optional from index 1 (`SetOptionalFrom(1)`). |
| 13 | `PARW`, `PBAR`, `PBEA`, `PCON`, `PFLA`, `PGRE`, `PHZD`, `PMIS` (8) | `XLKR` (`Linked References`) | `wbDefinitionsFO4.pas:3159` | `SK([0])`: `Keyword/Ref` (`FormID`) | `IAPlacedTrapGetter.LinkedReferences` (`IReadOnlyList<ILinkedReferencesGetter>`) | Sorted on `APlacedTrap` & `ACHR`; UNSORTED on `REFR`! |
| 14 | `PARW`, `PBAR`, `PBEA`, `PCON`, `PFLA`, `PGRE`, `PHZD`, `PMIS` (8) | `XAPR` (`Activate Parent Refs`) | `wbDefinitionsFO4.pas:3166` | `SK([0])`: `Reference` (`FormID`) | `IActivateParentsGetter.Parents` (`IReadOnlyList<IActivateParentGetter>`) | Shared `IActivateParentsGetter` across `APlacedTrap`, `ACHR`, `REFR`. |
| 15 | `NPC_`, `RACE` (2) | `SPLO` (`wbSPLOs` Actor Effects) | `wbDefinitionsFO4.pas:3220` | Primitive `FormID` (`Spell`) | `INpcGetter.ActorEffect` (`IReadOnlyList<IFormLinkGetter<ISpellRecordGetter>>?`); `IRaceGetter.ActorEffect` (`IReadOnlyList<IFormLinkGetter<ISpellRecordGetter>>?`) | Count `SPCT` is `cpBenign`. |
| 16 | `CONT`, `FURN`, `NPC_`, `QUST` (4) | `CNTO` (`wbCNTOs` Items) | `wbDefinitionsFO4.pas:3251` | `wbCNTO` `SK([0])`: `CNTO\Item` (`FormID`) | `IContainerGetter.Items`, `IFurnitureGetter.Items`, `INpcGetter.Items`, `IQuestReferenceAliasGetter.Items` (`IReadOnlyList<IContainerEntryGetter>?`) | Count `COCT` is `cpBenign`. |
| 17 | `ACHR` | `XLTW` (`Lit Water`) | `wbDefinitionsFO4.pas:4460` | Primitive `FormID` (`Water`) | **MISSING IN MUTAGEN** (`PlacedNpc.xml` omits `XLTW`) | See Section 8 gap. |
| 18 | `ACHR` | `XPWR` (`Reflected/Refracted By`) | `wbDefinitionsFO4.pas:4463` | `SK([0])`: `Reference` (`FormID`) | **MISSING IN MUTAGEN** (`PlacedNpc.xml` omits `XPWR`) | See Section 8 gap. |
| 19 | `ACHR` | `XLKR` (`Linked References`) | `wbDefinitionsFO4.pas:4489` | `SK([0])`: `Keyword/Ref` (`FormID`) | `IPlacedNpcGetter.LinkedReferences` (`IReadOnlyList<ILinkedReferencesGetter>`) | Sorted on `ACHR` (unlike `REFR`!). |
| 20 | `ACHR` | `XAPR` (`Activate Parent Refs`) | `wbDefinitionsFO4.pas:4498` | `SK([0])`: `Reference` (`FormID`) | `IPlacedNpcGetter.ActivateParents.Parents` (`IReadOnlyList<IActivateParentGetter>`) | Same `IActivateParentsGetter`. |
| 21 | `ACTI`, `CLAS`, `CONT`, `FLOR`, `FURN`, `LIGH`, `MSTT`, `NPC_`, `RACE`, `STAT`, `TERM` (11) | `PRPS` (`wbPRPS` Properties) | `wbDefinitionsFO4.pas:5208` | `wbObjectProperty` `SK([0])`: `Actor Value` (`FormID`) | `*.Properties` (`IReadOnlyList<IObjectPropertyGetter>?`) on all 11 types | Multiset by `ActorValue` FormKey. |
| 22 | `ARMO`, `FURN`, `NPC_`, `RACE`, `WEAP` (5) | `APPR` (`wbAPPR` Attach Parent Slots) | `wbDefinitionsFO4.pas:5211` | Primitive `FormID` (`Keyword`) | `*.AttachParentSlots` (`IReadOnlyList<IFormLinkGetter<IKeywordGetter>>?`) on `IArmorGetter`, `IFurnitureGetter`, `INpcGetter`, `IRaceGetter`, `IWeaponGetter` | Note `OMOD.DATA\Attach Parent Slots` (`L12456`) is UNSORTED `wbArray`! |
| 23 | `ARMO`, `FURN`, `NPC_`, `OMOD`, `WEAP` (5) | `OBTS\Properties` & `OMOD\DATA\Properties` (`wbObjectModProperties`) | `wbDefinitionsFO4.pas:5395` | `SK([4])`: `Property` (`u16` enum) | `IObjectTemplateGetter<T>.Properties`, `IArmorModificationGetter.Properties`, `INpcModificationGetter.Properties`, `IWeaponModificationGetter.Properties`, `IObjectModificationGetter.Properties`, `IUnknownObjectModificationGetter.Properties` | `OBTS.Includes` & `OMOD.Includes` are UNSORTED. |
| 24 | `RACE` | `BSMP` -> `BSMB`/`BSMS` (`Bone Weight Scales`) & `BMMP` -> `BSMB` (`Bone Range Modifiers` — Male/Female) | `wbDefinitionsFO4.pas:5472-5496` | `SK([0])`: `Name` (`BSMB`, CI `wbString`) | `IRaceGetter.BoneData` (`IGenderedItemGetter<IReadOnlyList<IBoneGetter>?>?`) | **GAP**: Mutagen merges `Bone Weight Scales` (`BSMP`+`BSMB`+`BSMS`) and `Bone Range Modifiers` (`BMMP`+`BSMB`) into `IBoneGetter` list (`Race.cs`). Compare `BoneData` sorted by `Name` (CI). |
| 25 | `RACE` | `BSMB`/`BSMS` (`Bone Range Modifiers` — Male/Female) | `wbDefinitionsFO4.pas:5494` | `SK([0])`: `Name` (`BSMB`, CI `wbString`) | `IRaceGetter.BoneData` / `IBoneGetter` | See Section 8 (`Race.xml` / `Bone.xml`). |
| 26 | `ARMA` | `BSMB`/`BSMS` (`Bone Scale Modifiers` — Male/Female) | `wbDefinitionsFO4.pas:5520` | `SK([0])`: `Bone Name` (`BSMB`, CI `wbString`) | `IArmorAddonGetter.BoneData` (`IGenderedItemGetter<IReadOnlyList<IBoneGetter>?>?`) | Sorted by `Bone.Name` (CI). |
| 27 | `ALCH`, `ENCH`, `INGR`, `SPEL` (4) | `EFID`/`EFIT`/`CTDA` (`wbEffectsReq`) | `wbDefinitionsFO4.pas:5545` | `wbEffect` `SK([0, 1])`: `EFID` (`Base Effect` FormID), `EFIT` (`Magnitude`, `Area`, `Duration`) | `IIngestibleGetter.Effects`, `IObjectEffectGetter.Effects`, `IIngredientGetter.Effects`, `ISpellGetter.Effects` (`IReadOnlyList<IEffectGetter>`) | Conditions inside each `IEffectGetter.Conditions` are UNSORTED. |
| 28 | `ARMA` | `MODL` (`Additional Races`) | `wbDefinitionsFO4.pas:5821` | Primitive `FormID` (`Race`) | `IArmorAddonGetter.AdditionalRaces` (`IReadOnlyList<IFormLinkGetter<IRaceGetter>>`) | Sorted by FormKey. |
| 29 | `CELL` | `XCLR` (`Regions`) | `wbDefinitionsFO4.pas:5982` | Primitive `FormID` (`Region`) | `ICellGetter.Regions` (`IReadOnlyList<IFormLinkGetter<IRegionGetter>>?`) | Also has `.SetDontShow(wbCellInteriorDontShow)` (ignored on interior cells!). |
| 30 | `CELL` | `XPRI` (`PreVis Reference Index`) | `wbDefinitionsFO4.pas:6023` | Primitive `FormID` (`Reference`) | `ICellGetter.PreVisReferences` (`IReadOnlyList<IFormLinkGetter<IPlacedGetter>>?`) | Sorted by FormKey. |
| 31 | `CELL` | `XCRI\Meshes` | `wbDefinitionsFO4.pas:6027` | Primitive `u32` (`Combined Mesh` ID) | `ICellGetter.CombinedMeshes` (`IReadOnlyList<UInt32>`) | Sorted by `UInt32`. |
| 32 | `CELL` | `XCRI\References` | `wbDefinitionsFO4.pas:6030` | `SK([0])`: `Reference` (`FormID`) | `ICellGetter.CombinedMeshReferences` (`IReadOnlyList<ICellCombinedMeshReferenceGetter>`) | Sorted by `Reference` FormKey. |
| 33 | `CLMT` | `WLST` (`Weather Types`) | `wbDefinitionsFO4.pas:6053` | `SK([0])`: `Weather` (`FormID`) | `IClimateGetter.Weather` (`IReadOnlyList<IWeatherTypeGetter>?`) | Sorted by `Weather` FormKey. |
| 34 | `DOOR` | `TNAM` (`Random teleport destinations`) | `wbDefinitionsFO4.pas:6443` | Primitive `FormID` (`Destination`) | **MISSING IN MUTAGEN** (`Door.xml` omits `TNAM`) | See Section 8 gap. |
| 35 | `FACT` | `RNAM`/`MNAM`/`FNAM`/`INAM` (`Ranks`) | `wbDefinitionsFO4.pas:6766` | `wbFactionRank` `SK([0])`: `RNAM` (`Rank#`, `u32`) | `IFactionGetter.Ranks` (`IReadOnlyList<IRankGetter>`) | `Title` (`MNAM`/`FNAM`) is non-KC `wbLString` (CI!). |
| 36 | `HDPT` | `HNAM` (`Extra Parts`) | `wbDefinitionsFO4.pas:6974` | Primitive `FormID` (`Head Part`) | `IHeadPartGetter.ExtraParts` (`IReadOnlyList<IFormLinkGetter<IHeadPartGetter>>`) | Sorted by FormKey. |
| 37 | `NAVM` | `MNAM` (`PreCut Map Entries`) | `wbDefinitionsFO4.pas:7165` | `SK([0])`: `Reference` (`FormID`) | `INavigationMeshGetter.PreCutMapEntries` (`IReadOnlyList<IPreCutMapEntryGetter>?`) | `cpNormal` (NOT `cpBenign`!). Doubly sorted (see #38). |
| 38 | `NAVM` | `MNAM[*]\Triangles` | `wbDefinitionsFO4.pas:7168` | Primitive `u16` (`Triangle`) | `IPreCutMapEntryGetter.Triangles` (`IReadOnlyList<UInt16>`) | Nested sorted array inside `PreCutMapEntries`. |
| 39 | `NAVI` | `NVMI` (`Navmesh Infos`) | `wbDefinitionsFO4.pas:7179` | `SK([0])`: `Navmesh` (`FormID`) | `INavigationMeshInfoMapGetter.MapInfos` (`IReadOnlyList<INavigationMapInfoGetter>`) | Also `.SetAfterLoad(wbNAVINavmeshInfosAfterLoad)` removes dangling non-`NAVM` entries. |
| 40 | `NAVI` | `NVMI[*]\Edge Links` | `wbDefinitionsFO4.pas:7190` | Primitive `FormID` (`Navmesh`) | `INavigationMapInfoGetter.MergedTo` (`IReadOnlyList<IFormLinkGetter<INavigationMeshGetter>>`) | Sorted by FormKey. |
| 41 | `NAVI` | `NVMI[*]\Preferred Edge Links` | `wbDefinitionsFO4.pas:7191` | Primitive `FormID` (`Navmesh`) | `INavigationMapInfoGetter.PreferredMerges` (`IReadOnlyList<IFormLinkGetter<INavigationMeshGetter>>`) | Sorted by FormKey. |
| 42 | `NAVI` | `NVMI[*]\Door Links` | `wbDefinitionsFO4.pas:7192` | `SK([1])`: `Door Ref` (`FormID`) | `INavigationMapInfoGetter.LinkedDoors` (`IReadOnlyList<ILinkedDoorGetter>`) | Sorted by `Door` FormKey. |
| 43 | `NAVI` | `NVPP\Road Marker Index` | `wbDefinitionsFO4.pas:7261` | `SK([1])`: `Index` (`u32`) | `IPreferredPathingGetter.NavmeshTree` (`IReadOnlyList<INavmeshNodeGetter>`) | `NavmeshSets` (`NVPP` first array) is UNSORTED. |
| 44 | `NAVI` | `NVSI` (`Deleted Navmeshes`) | `wbDefinitionsFO4.pas:7268` | Primitive `FormID` (`Navmesh`) | `INavigationMeshInfoMapGetter.NVSI` (`ReadOnlyMemorySlice<Byte>?`) | **CRITICAL GAP**: Raw unparsed `ByteArray` in Mutagen — must parse as `u32[]` FormIDs, remap via master table to `FormKey`, and sort! |
| 45 | `PERK` | `PRKE`/`DATA`/… (`Effects`) | `wbDefinitionsFO4.pas:7543` | `SK([0, 1])`: `PRKE` (`Rank`, `Priority`, `Type`), `DATA` | `IPerkGetter.Effects` (`IReadOnlyList<IAPerkEffectGetter>`) | `PRKE` inner `SK([1, 2, 0])`. |
| 46 | `PERK` | `Effects[*]\PRKC`/`CTDA` (`Perk Conditions`) | `wbDefinitionsFO4.pas:7580` | `SK([0])`: `PRKC` (`Run On Tab Index`, `s8`) | `IAPerkEffectGetter.Conditions` (`IReadOnlyList<IPerkConditionGetter>`) | Inner `CTDA` conditions inside each `IPerkConditionGetter.Conditions` are UNSORTED. |
| 47 | `BPTD` | `BPTN`/`BPNN`/… (`Body Parts`) | `wbDefinitionsFO4.pas:7633` | `SK([1])`: `BPNN` (`Part Node`, CI `wbString`) | `IBodyPartDataGetter.Parts` (`IReadOnlyList<IBodyPartGetter>`) | Sorted by `PartNode` (CI). |
| 48 | `IPDS` | `PNAM` (`Data`) | `wbDefinitionsFO4.pas:7953` | `SK([0])`: `Material` (`FormID`) | `IImpactDataSetGetter.Impacts` (`IReadOnlyList<IImpactDataGetter>`) | Sorted by `Material` FormKey. |
| 49–67 | `LCTN` (19 arrays!) | `ACPR` (`L7982`), `LCPR` (`L7990`), `RCPR` (`L7998`), `ACUN` (`L8001`), `LCUN` (`L8008`), `RCUN` (`L8015`), `ACSR` (`L8018`), `LCSR` (`L8027`), `RCSR` (`L8036`), `ACEC` (`L8039`) + inner `Cells` (`L8042`), `LCEC` (`L8050`) + inner `Cells` (`L8053`), `RCEC` (`L8061`) + inner `Cells` (`L8064`), `ACID` (`L8072`), `LCID` (`L8075`), `ACEP` (`L8078`), `LCEP` (`L8091`) | `wbDefinitionsFO4.pas:7982-8103` | `ACPR/LCPR`: `SK([0])` `Ref`; `RCPR/RCUN/RCSR/ACID/LCID`: `FormID`; `ACUN/LCUN`: `SK([1])` `Actor Ref`; `ACSR/LCSR`: `SK([1])` `Ref`; `ACEC/LCEC/RCEC`: `SK([0])` `World` + inner `SK([0,1])` `(Grid Y, Grid X)`; `ACEP/LCEP`: full struct (note `wbUnused(3)` in Flags!) | `ILocationGetter`: `ActorCellPersistentReferenceAdded`/`Static`/`Removed`, `ActorCellUniqueAdded`/`Static`/`Removed`, `LocationRefTypeReferencesAdded`/`Static`/`Removed`, `WorldLocationAdded`/`Static`/`Removed` (each `.Coordinates`), `InitiallyDisabledReferencesAdded`/`Static`, `EnableParentReferencesAdded`/`Static` | ALL 19 are **`cpBenign`** (yield `ctConflictBenign`, NOT ITM, if differing; match when multiset-equal!). Also `ACPR/LCPR/ACSR/LCSR` `Grid` has `SetDontShow(wbLCTNCellDontShow)` (ignored if `World/Cell` is `CELL`). `ACEP/LCEP.Grid` in Mutagen is mis-modeled `P2Int16` (`swapCoords="true"` = 1 byte Flags + `wbUnused(3)`!). |
| 68 | `DOBJ` | `DNAM` (`Objects`) | `wbDefinitionsFO4.pas:8557` | `SK([0])`: `Use` (`u32`) | `IDefaultObjectManagerGetter.Objects` (`IReadOnlyList<IObjectDefaultGetter>`) | Also `cpNormalIgnoreEmpty` + `.SetAfterLoad(wbDOBJObjectsAfterLoad)` drops entries with `Use == 0`. |
| 69 | `OTFT` | `INAM` (`Items`) | `wbDefinitionsFO4.pas:9296` | Primitive `FormID` (`Item`) | `IOutfitGetter.Items` (`IReadOnlyList<IFormLinkGetter<IOutfitTargetGetter>>?`) | Sorted by FormKey. |
| 70 | `SNDR` | `ITMS`/`INTV`/`FNAM`/`ITME` (`Rates of Fire`) | `wbDefinitionsFO4.pas:9379` | `SK([1])`: `INTV` (`RoF (RPM)`, `u32`) | `ISoundDescriptorGetter.RatesOfFire` (`IReadOnlyList<ISoundRateOfFireGetter>?`) | Count `ITMC` is `cpBenign`. |
| 71 | `COLL` | `CNAM` (`Collides With`) | `wbDefinitionsFO4.pas:9496` | Primitive `FormID` (`Collision Layer`) | `ICollisionLayerGetter.CollidesWith` (`IReadOnlyList<IFormLinkGetter<ICollisionLayerGetter>>?`) | Sorted by FormKey. |
| 72 | `LVLI`, `LVLN` (2) | `LLKC` (`Filter Keyword Chances`) | `wbDefinitionsFO4.pas:9917` | `SK([0])`: `Keyword` (`FormID`) | `ILeveledItemGetter.FilterKeywordChances`, `ILeveledNpcGetter.FilterKeywordChances` (`IReadOnlyList<IFilterKeywordChanceGetter>?`) | Sorted by `Keyword` FormKey. |
| 73 | `LVLN` | `LVLO`/`COED` (`Leveled List Entries`) | `wbDefinitionsFO4.pas:9935` | `ExSK([0], [1])`: `LVLO` (`Level`, `NPC`, then `Count`), `COED` | `ILeveledNpcGetter.Entries` (`IReadOnlyList<ILeveledNpcEntryGetter>?`) | Also `wbLLEAfterLoad` zeroes `LVLO.ChanceNone` if `FormVersion < 69`! |
| 74 | `LVLI` | `LVLO`/`COED` (`Leveled List Entries`) | `wbDefinitionsFO4.pas:9958` | `ExSK([0], [1])`: `LVLO` (`Level`, `Item`, then `Count`), `COED` | `ILeveledItemGetter.Entries` (`IReadOnlyList<ILeveledItemEntryGetter>?`) | Also `wbLLEAfterLoad` zeroes `LVLO.ChanceNone` if `FormVersion < 69`! |
| 75 | `LVSP` | `LVLO` (`Leveled List Entries`) | `wbDefinitionsFO4.pas:9981` | `SK([0])`: `LVLO` | **WHOLE RECORD MISSING IN MUTAGEN** (`LVSP`) | — |
| 76 | `MGEF` | `ESCE` (`Counter Effects`) | `wbDefinitionsFO4.pas:10141` | Primitive `FormID` (`Effect`) | `IMagicEffectGetter.CounterEffects` (`IReadOnlyList<IFormLinkGetter<IMagicEffectGetter>>`) | Sorted by FormKey. |
| 77 | `MISC` | `CVPA` (`Components`) | `wbDefinitionsFO4.pas:10172` | `SK([0])`: `Component` (`FormID`) | `IMiscItemGetter.Components` (`IReadOnlyList<IMiscItemComponentGetter>?`) | Sorted by `Component` FormKey. |
| 78 | `COBJ` | `FVPA` (`wbComponents`) | `wbDefinitionsFO4.pas:10201` | `SK([0])`: `Component` (`FormID`) | `IConstructibleObjectGetter.Components` (`IReadOnlyList<IConstructibleObjectComponentGetter>?`) | Sorted by `Component` FormKey. |
| 79 | `COBJ` | `FNAM` (`Category`) | `wbDefinitionsFO4.pas:10216` | Primitive `FormID` (`Keyword`) | `IConstructibleObjectGetter.Categories` (`IReadOnlyList<IFormLinkGetter<IKeywordGetter>>?`) | Sorted by FormKey. |
| 80 | `NPC_` | `SNAM` (`Factions`, `wbFaction`) | `wbDefinitionsFO4.pas:10284` | `wbFaction` `SK([0])`: `Faction` (`FormID`) | `INpcGetter.Factions` (`IReadOnlyList<IRankPlacementGetter>`) | Sorted by `Faction` FormKey. |
| 81 | `NPC_` | `ATKD`/`ATKE`/`ATKW`/`ATKT` (`Attacks`) | `wbDefinitionsFO4.pas:10314` | `wbAttackData` `SK([1])`: `ATKE` (`Attack Event`, CI `wbString`) | `INpcGetter.Attacks` (`IReadOnlyList<IAttackGetter>`) | Sorted by `AttackEvent` (CI). |
| 82 | `NPC_` | `PRKR` (`Perks`) | `wbDefinitionsFO4.pas:10322` | `SK([0])`: `Perk` (`FormID`) | `INpcGetter.Perks` (`IReadOnlyList<IPerkPlacementGetter>?`) | Count `PRKZ` is `cpBenign`. |
| 83 | `NPC_` | `PNAM` (`Head Parts`) | `wbDefinitionsFO4.pas:10354` | Primitive `FormID` (`Head Part`) | `INpcGetter.HeadParts` (`IReadOnlyList<IFormLinkGetter<IHeadPartGetter>>`) | Sorted by FormKey. |
| 84 | `NPC_` | `TETI`/`TEND` (`Face Tinting Layers`) | `wbDefinitionsFO4.pas:10385` | `SK([0])` -> `TETI` `SK([1])`: `Index` (`u16`) | `INpcGetter.FaceTintingLayers` (`IReadOnlyList<INpcFaceTintingLayerGetter>`) | Note `TEND.Color` is `wbByteColors` (ignore Alpha!). |
| 85 | `NPC_` | `FMRI`/`FMRS` (`Face Morphs`) | `wbDefinitionsFO4.pas:10408` | `SK([0])`: `FMRI` (`Index`, `u32`) | `INpcGetter.FaceMorphs` (`IReadOnlyList<INpcFaceMorphGetter>`) | Sorted by `Index`. |
| 86 | `NPC_` | `CS2K`/`CS2D` (`wbActorSounds`) | `wbDefinitionsCommon.pas:8725` | `SK([0])`: `CS2K` (`Keyword` FormID) | `INpcGetter.Sounds` (`IReadOnlyList<INpcSoundGetter>?`) | Count `CS2H` is `cpBenign`. |
| 87 | `QUST` | `INDX`/`QSDT`/… (`Stages`) | `wbDefinitionsFO4.pas:10677` | `SK([0])` -> `INDX` `SK([0])`: `Stage Index` (`u16`) | `IQuestGetter.Stages` (`IReadOnlyList<IQuestStageGetter>`) | Inner `LogEntries` (`QSDT`/`CNAM`) are UNSORTED. |
| 88 | `QUST` | `ALSP` (`Alias Spells`) | `wbDefinitionsFO4.pas:10822` | Primitive `FormID` (`Spell`) | `IQuestReferenceAliasGetter.Spells` (`IReadOnlyList<IFormLinkGetter<ISpellGetter>>?`) | Sorted by FormKey. |
| 89 | `QUST` | `ALFC` (`Alias Factions`) | `wbDefinitionsFO4.pas:10823` | Primitive `FormID` (`Faction`) | `IQuestReferenceAliasGetter.Factions` (`IReadOnlyList<IFormLinkGetter<IFactionGetter>>?`) | Sorted by FormKey. |
| 90 | `RACE` | `INDX`+Model (`Parts` — Male/Female Body Data) | `wbDefinitionsFO4.pas:10978` | `SK([0])`: `INDX` (`wbUnused(INDX, 0)`) | `IRaceGetter.BodyData` (`IGenderedItemGetter<IBodyDataGetter?>?`) | **GAP**: Mutagen models `BodyData` as single `IBodyDataGetter?` per gender (`Race.xml`), not a list of parts! |
| 91 | `RACE` | `MTNM` (`Movement Type Names`) | `wbDefinitionsFO4.pas:11139` | Primitive 4-byte CI `wbString` | `IRaceGetter.MovementTypeNames` (`IReadOnlyList<String>`) | Case-insensitive sort key. |
| 92 | `RACE` | `ATKD`/`ATKE`/… (`Attacks`) | `wbDefinitionsFO4.pas:11148` | `wbAttackData` `SK([1])`: `ATKE` (CI) | `IRaceGetter.Attacks` (`IReadOnlyList<IAttackGetter>`) | Same as `NPC_.Attacks`. |
| 93 | `RACE` | `MTYP`/`SPED` (`Movement Data Overrides`) | `wbDefinitionsFO4.pas:11187` | `SK([0])`: `MTYP` (`Movement Type` FormID) | `IRaceGetter.MovementDataOverrides` (`IReadOnlyList<IMovementDataOverrideGetter>`) | Sorted by `MovementType` FormKey. |
| 94 | `RACE` | `INDX`/`HEAD` (`Male Head Parts`) | `wbDefinitionsFO4.pas:11211` | `wbHeadPart` `SK([0])`: `INDX` (`u32`) | `IRaceGetter.HeadData.Male.HeadParts` (`IReadOnlyList<IHeadPartReferenceGetter>`) | Sorted by `Number`. |
| 95 | `RACE` | `FTSM` (`Male Face Details`) | `wbDefinitionsFO4.pas:11214` | Primitive `FormID` (`Texture Set`) | `IRaceGetter.HeadData.Male.FaceDetails` (`IReadOnlyList<IFormLinkGetter<ITextureSetGetter>>`) | Sorted by FormKey. |
| 96 | `RACE` | `INDX`/`HEAD` (`Female Head Parts`) | `wbDefinitionsFO4.pas:11229` | `wbHeadPart` `SK([0])`: `INDX` (`u32`) | `IRaceGetter.HeadData.Female.HeadParts` (`IReadOnlyList<IHeadPartReferenceGetter>`) | Sorted by `Number`. |
| 97 | `RACE` | `FTSF` (`Female Face Details`) | `wbDefinitionsFO4.pas:11232` | Primitive `FormID` (`Texture Set`) | `IRaceGetter.HeadData.Female.FaceDetails` (`IReadOnlyList<IFormLinkGetter<ITextureSetGetter>>`) | Sorted by FormKey. |
| 98 | `REFR` | `XLRM` (`Linked Rooms`) | `wbDefinitionsFO4.pas:11448` | Primitive `FormID` (`Linked Room`) | `IPlacedObjectGetter.LinkedRooms` (`IReadOnlyList<IFormLinkGetter<IPlacedObjectGetter>>?`) | Sorted by FormKey. |
| 99 | `REFR` | `XLTW` (`Lit Water`) | `wbDefinitionsFO4.pas:11470` | Primitive `FormID` (`Water`) | `IPlacedObjectGetter.LitWater` (`IReadOnlyList<IFormLinkGetter<IPlacedObjectGetter>>?`) | Sorted by FormKey. |
| 100 | `REFR` | `XPWR` (`Reflected/Refracted By`) | `wbDefinitionsFO4.pas:11473` | `SK([0])`: `Reference` (`FormID`) | **MISSING IN MUTAGEN** (`PlacedObject.xml` omits `XPWR`) | See Section 8 gap. |
| 101 | `REFR` | `XAPR` (`Activate Parent Refs`) | `wbDefinitionsFO4.pas:11557` | `SK([0])`: `Reference` (`FormID`) | `IPlacedObjectGetter.ActivateParents.Parents` (`IReadOnlyList<IActivateParentGetter>`) | Note `REFR.XLKR` (`L11631`) is **UNSORTED**! |
| 102 | `REGN` | `RDAT`/… (`Region Data Entries`) | `wbDefinitionsFO4.pas:11815` | `SK([0])` -> `RDAT` `SK([0])`: `Type` (`u32`) | `IRegionGetter`: `Objects`, `Weather`, `Map`, `Land`, `Grasses`, `Sounds` (6 split nullable properties!) | Mutagen splits `RDAT` entries by Type into 6 distinct properties — inherently order-independent! |
| 103 | `REGN` | `RDGS` (`Grasses`) | `wbDefinitionsFO4.pas:11881` | `SK([0])`: `Grass` (`FormID`) | `IRegionGrassesGetter.Grasses` (`IReadOnlyList<IRegionGrassGetter>?`) | Also `.SetDontShow(wbREGNGrassDontShow)`! |
| 104 | `REGN` | `RDWT` (`Weather Types`) | `wbDefinitionsFO4.pas:11887` | `SK([0])`: `Weather` (`FormID`) | `IRegionWeatherGetter.WeatherTypes` (`IReadOnlyList<IWeatherTypeGetter>?`) | Also `.SetDontShow(wbREGNWeatherDontShow)`! |
| 105 | `REGN` | `RDSA` (`wbRegionSounds`) | `wbDefinitionsCommon.pas:9502` | `SK([0])`: `Sound` (`FormID`) | `IRegionSoundsGetter.Sounds` (`IReadOnlyList<IRegionSoundGetter>?`) | Also `.SetDontShow(wbREGNSoundDontShow)`! |
| 106 | `KSSM` | `RNAM` (`Sounds`) | `wbDefinitionsFO4.pas:12331` | `SK([0])`: `Reverb Class` (`u32`) | `ISoundKeywordMappingGetter.Sounds` (`IReadOnlyList<ISoundMappingGetter>`) | Note `KSSM.KNAM` (`Keywords`) is **UNSORTED** (`L12330`)! |
| 107 | `LENS` | `DNAM`/`FNAM`/`LFSD` (`Lens Flare Sprites`) | `wbDefinitionsFO4.pas:12347` | `SK([0])`: `DNAM` (`Lens Flare Sprite ID`, CI) | `ILensFlareGetter.Sprites` (`IReadOnlyList<ILensFlareSpriteGetter>`) | Count `LFSP` is `cpBenign`. |
| 108 | `MSWP` | `BNAM`/`SNAM`/`FNAM`/`CNAM` (`Material Substitutions`) | `wbDefinitionsFO4.pas:12380` | `SK([0])`: `BNAM` (`Original Material`, CI) | `IMaterialSwapGetter.Substitutions` (`IReadOnlyList<IMaterialSubstitutionGetter>`) | Sorted by `OriginalMaterial` (CI). |
| 109 | `SCOL` | `ONAM`/`DATA` (`Parts`, `wbStaticPart`) | `wbDefinitionsFO4.pas:12584` | `wbStaticPart` `SK([0])`: `ONAM` (`Static` FormID) | `IStaticCollectionGetter.Parts` (`IReadOnlyList<IStaticPartGetter>?`) | Doubly sorted with `Placements` (#110)! |
| 110 | `SCOL` | `DATA` (`wbStaticPartPlacements`) | `wbDefinitionsCommon.pas:9557` | Full `Placement` struct (`Pos`, `Rot`, `Scale`) | `IStaticPartGetter.Placements` (`IReadOnlyList<IStaticPlacementGetter>`) | `Rotation` is `wbVec3Rot` (angle floats!). |
| 111 | `WTHR` | `TNAM` (`Sky Statics`) | `wbDefinitionsFO4.pas:13027` | Primitive `FormID` (`Static`) | `IWeatherGetter.SkyStatics` (`IReadOnlyList<IFormLinkGetter<IStaticGetter>>?`) | Sorted by FormKey. |
| 112 | `ARMO`, `WEAP` (2) | `DAMA` (`wbDamageTypeArray`) | `wbDefinitionsCommon.pas:8779` | `SK([0])`: `Type` (`FormID`) | `IArmorGetter.Resistances`, `IWeaponGetter.DamageTypes` (`IReadOnlyList<IDamageTypeValueGetter>?`) | Sorted by `DamageType` FormKey. |
| 113 | `FACT` | `XNAM` (`wbFactionRelations`) | `wbDefinitionsCommon.pas:8866` | `SK([0])`: `Faction` (`FormID`) | `IFactionGetter.Relations` (`IReadOnlyList<IRelationGetter>`) | Sorted by `Target` FormKey. |
| 114 | `LAND` | `BTXT`/`ATXT`/`VTXT` (`wbLandLayers`) | `wbDefinitionsCommon.pas:9046` | `BTXT`/`ATXT` `SK([1, 3])`: `Quadrant` (`u8`), `Layer` (`s16`) | `ILandscapeGetter.Layers` (`IReadOnlyList<IBaseLayerGetter>`) | Inner `VTXT` is ALSO sorted (#115)! |
| 115 | `LAND` | `VTXT` (`wbLandLayers` Alpha Layer Data) | `wbDefinitionsCommon.pas:9077` | `SK([0])`: `Position` (`u16` via `wbVTXTPosition`: `(pos/17, pos%17)`) | `IAlphaLayerGetter.AlphaLayerData` (`ReadOnlyMemorySlice<Byte>?`) | **CRITICAL GAP**: Raw unparsed `ByteArray` in Mutagen! Must parse as 8-byte structs `(u16 Position, u16 wbUnused(2), f32 Opacity)`, ignore `wbUnused(2)`, normalize `Opacity` float, and multiset-sort by `Position`! |
| 116 | `MGEF` | `SNDD` (`wbMagicEffectSounds`) | `wbDefinitionsCommon.pas:9230` | `SK([0])`: `Type` (`u32`) | `IMagicEffectGetter.Sounds` (`IReadOnlyList<IMagicEffectSoundGetter>`) | Sorted by `Type`. |
| — | `FLST` *(NOT sorted)* | `LNAM` (`FormIDs`) | `wbDefinitionsFO4.pas:7514-7516, 1377-1395` | `SetIsSorted(wbFLSTLNAMIsSorted)` -> **returns `False`!** | `IFormListGetter.Items` (`IReadOnlyList<IFormLinkGetter<IFallout4MajorRecordGetter>>`) | **UNSORTED** in `gmFO4`! Order matters. |
| — | `NPC_` *(AfterLoad)* | `MSDK`/`MSDV` (`Morph Keys`/`Values`) | `wbDefinitionsFO4.pas:1943-2020, 10383-10384, 10426` | `wbCheckMorphKeyOrder` aligns `(MSDK, MSDV)` to master's `MSDK` order | `INpcGetter.Morphs` (`IReadOnlyList<INpcMorphGetter>`) | When `override.Count >= master.Count` and key sets align, order differences are normalized away on load! |

*(Count reconciliation: the table covers all **118** active `wbArrayS`/`wbRArrayS` declarations in `wbDefinitionsCommon.pas` + `wbDefinitionsFO4.pas` — 132 raw matches minus 12 non-sorted `wbEmpty(..., True)` false positives, 1 duplicate `SetIsSorted` match, and 1 `FLST.LNAM` overridden to unsorted by `wbFLSTLNAMIsSorted` — with shared multi-record `XAPR`/`XPWR`/`XLKR` and `RACE` nested `Bone Weight Scales`/`Bone Range Modifiers` grouped into 116 consolidated rows.)*

---

### B.2 Angle Floats (`wbFloatAngle`) & Non-Default Float Normalization/Rounding

#### 2.1 xEdit Float & Angle `ToSortKey` Mechanics (`TES5Edit/Core/wbInterface.pas`)
- Default `wbFloat` (`TwbFloatDef.ToSortKey`, `wbInterface.pas:20769-20806`):
  1. Applies `fdNormalizer` (if set, e.g., `wbNormalizeToRange(0, 255)` or angle wrap `[0, 360)`).
  2. Multiplies raw `Single` by `fdScale` (default `1.0`; for `wbFloatAngle`, `180 / Pi`).
  3. Formats to `fdDigits` decimal places (`wbFloatDigits = 6` default, `wbInterface.pas:75, 20641`; `wbFloatAngle` uses `4` decimal places, `wbInterface.pas:12994-13004`).
  4. Normalizes `-0.0` to `+0.0`; NaN/Inf handled deterministically.
- **`wbFloatAngle` (`wbInterface.pas:12994-13004, 20700-20750`)**:
  - Converts raw radians -> degrees (`* 180 / Pi`), wraps modulo `360` into `[0, 360)` (handling negative angles and `360.0 -> 0.0`), and rounds to **4 decimal places** (`0.0001°`).
- **CRITICAL MUTAGEN PRE-CONVERSION TRAP (`isRotation="true"`)**:
  - In `Mutagen.Bethesda.Fallout4`, Loqui codegen for `<Float ... isRotation="true" />` **PRE-MULTIPLIES** raw radians on read:
    - `BinaryCreateTranslation`: `* 57.295799255371094f` (`FloatBinaryTranslation.Parse(..., multiplier: 57.295799255371094f)`).
    - `BinaryOverlay`: `* 57.2958f` (`_recordData.Slice(...).Float() * 57.2958f`).
  - Therefore, those **17** Mutagen properties are **ALREADY in degrees** (NOT raw radians!), BUT:
    1. Mutagen does **NOT** wrap them to `[0, 360)` (so `-90°` vs `+270°` or `360°` vs `0°` will falsely mismatch without angle normalization!).
    2. Mutagen does **NOT** round them to 4 decimal places.
    3. Minor constant drift (`57.2958f` vs `180.0 / Math.PI = 57.295779513...`, ~`0.000035%`) exists; to match xEdit's exact `wbFloatAngle` value, divide back by `57.2958f` (or `57.295799255371094f`) -> raw radians -> `* (180.0 / Math.PI)` -> wrap `[0, 360)` -> round 4 digits (or wrap `[0, 360)` directly in degrees + round 4 digits when comparing two overlays from the same Mutagen reader).

#### 2.2 Exhaustive Table of ALL `wbFloatAngle` Fields Active in `gmFO4`

| # | Record Sig(s) | xEdit Subrecord / Field | xEdit Source (`file:line`) | Mutagen `I*Getter` Property Path | Mutagen Raw Storage | Required Comparator Transform |
| ---: | --- | --- | --- | --- | --- | --- |
| 1 | `PARW`, `PBAR`, `PBEA`, `PCON`, `PFLA`, `PGRE`, `PHZD`, `PMIS` (8) | `DATA\Rotation` (`wbVec3PosRot`) | `wbDefinitionsFO4.pas:3196`, `wbDefinitionsCommon.pas:6830-6832, 6869` | `IAPlacedTrapGetter.Placement.Rotation` (`P3Float`) | **Raw radians** (`X, Y, Z`) | Rad -> Deg (`* 180/Pi`), wrap `[0, 360)`, round 4 digits. |
| 2 | `ACHR` | `DATA\Rotation` (`wbVec3PosRot`) | `wbDefinitionsFO4.pas:4558`, `wbDefinitionsCommon.pas:6830-6832` | `IPlacedNpcGetter.Placement.Rotation` (`P3Float`) | **Raw radians** (`X, Y, Z`) | Rad -> Deg, wrap `[0, 360)`, round 4 digits. |
| 3 | `REFR` | `DATA\Rotation` (`wbVec3PosRot`) | `wbDefinitionsFO4.pas:11801`, `wbDefinitionsCommon.pas:6830-6832` | `IPlacedObjectGetter.Placement.Rotation` (`P3Float`) | **Raw radians** (`X, Y, Z`) | Rad -> Deg, wrap `[0, 360)`, round 4 digits. |
| 4 | `TRNS` | `DATA\Rotation` (`wbVec3PosRot`) | `wbDefinitionsFO4.pas:12716`, `wbDefinitionsCommon.pas:6830-6832` | `ITransformGetter.Rotation` (`P3Float`) | **Raw radians** (`X, Y, Z`) | Rad -> Deg, wrap `[0, 360)`, round 4 digits. |
| 5 | `REFR` | `XTEL\Rotation` (`wbVec3Rot`) | `wbDefinitionsFO4.pas:11487`, `wbDefinitionsCommon.pas:6830-6832` | `ITeleportDestinationGetter.Rotation` (`P3Float`) | **Raw radians** (`X, Y, Z`) | Rad -> Deg, wrap `[0, 360)`, round 4 digits. |
| 6 | `REFR`, `ACHR` | `XRGD[*]\Rotation` (`wbRagdoll` -> `wbVec3Rot`) | `wbDefinitionsCommon.pas:9473, 6830-6832` | `IRagdollDataGetter.Rotation` (`P3Float`) | **Raw radians** (`X, Y, Z`) | Rad -> Deg, wrap `[0, 360)`, round 4 digits. |
| 7 | `SCOL` | `Parts[*]\Placements[*]\Rotation` (`wbStaticPartPlacements` -> `wbVec3Rot`) | `wbDefinitionsCommon.pas:9559, 6830-6832` | `IStaticPlacementGetter.Rotation` (`P3Float`) | **Raw radians** (`X, Y, Z`) | Rad -> Deg, wrap `[0, 360)`, round 4 digits. |
| 8 | `REFR` | `XPTL\Rotation` & `XOCP\Rotation` (`wbSizePosRot`) | `wbDefinitionsFO4.pas:11419, 11429`, `wbDefinitionsCommon.pas:6925-6937` | `IPlacedObjectGetter.PortalBounds` / `OcclusionPlane` -> `IBoundingGetter.Rotation` (`P3Float`) | **WAIT — CHECK**: `wbSizePosRot` uses `wbFloat('Rotation Q1..Q4')` (Quaternion, `wbDefinitionsCommon.pas:6938-6941`, NOT `wbFloatAngle`!). Verified in `Bounding.xml`: `P4Float Rotation` (`Q1..Q4`, standard 6-digit float, NOT angle!). | Standard 6-digit float (NOT angle!). Listed here to prevent false angle conversion! |
| 9 | `FURN`, `TERM` | `SNAM[*]\Rotation Z` (`wbSNAMMarkerParams`) | `wbDefinitionsFO4.pas:5255` | `IFurnitureMarkerParametersGetter.RotationZ` (`Single`) | **Pre-degreed** (`isRotation="true"`) | Already degrees (`*57.2958f`); wrap `[0, 360)` + round 4 digits. |
| 10 | `BPTD` | `BPND\Gore Effects - Local Rotate X`, `Y` | `wbDefinitionsFO4.pas:7649-7650` | `IBodyPartGetter.GoreEffectsLocalRotateX`, `.GoreEffectsLocalRotateY` (`Single`) | **Pre-degreed** (`isRotation="true"`) | Already degrees; wrap `[0, 360)` + round 4 digits. |
| 11 | `MOVT` | `SPED\{Pitch,Roll,Yaw}\{Standing,Walk,Run,Sprint}` (`wbSPED`, 12 fields in v>=104) | `wbDefinitionsFO4.pas:9268-9285` (and older union branches `L9113-9236`) | `IMovementTypeGetter.{Pitch,Roll,Yaw}{Standing,Walk,Run,Sprint}` (12 `Single` props) | **Pre-degreed** (`isRotation="true"`) | Already degrees; wrap `[0, 360)` + round 4 digits. (For `FormVersion < 104`, `Standing`/`Sprint` are `wbUnused(4)` in xEdit — see Section 3!). |
| 12 | `RACE` | `MovementDataOverrides[*]\SPED\{Pitch,Roll,Yaw}\{Walk,Run}` (`wbSPED`) | `wbDefinitionsFO4.pas:9113-9285` | `IMovementDataGetter.{Pitch,Roll,Yaw}` -> `IMovementRotationDataGetter.{Walk,Run}` (2 props × 3 axes = 6) | **Pre-degreed** (`isRotation="true"`) | Already degrees; wrap `[0, 360)` + round 4 digits. |
| 13 | `RACE` | `MovementDataOverrides[*]\SPED\{Pitch,Roll,Yaw}\{Standing,Sprint}` (`FormVersion >= 104`) | `wbDefinitionsFO4.pas:9268, 9271, 9275, 9278, 9282, 9285` | `IMovementRotationDataGetter.{Unused1,Unused2}` (`Int32`!) | **CRITICAL GAP**: Raw IEEE-754 float radians stored as `Int32`! | For `FormVersion >= 104`, `BitConverter.Int32BitsToSingle(val)` -> Rad -> Deg -> wrap `[0, 360)` -> round 4 digits! For `FormVersion < 104`, `wbUnused(4)` -> IGNORE! |
| 14 | `RACE` *(v<104)* | `SPED` trailing 3 `wbFloatAngle('Unknown')` (`L9234-9236`, 44-byte `SPED` branch) | `wbDefinitionsFO4.pas:9234-9236` | `IMovementDataGetter.Unused` (`ReadOnlyMemorySlice<Byte>`, 12 bytes) | **Raw bytes** (`3 × f32` radians!) | For `FormVersion` matching 44-byte branch (`L9234-9236`), 3 raw radian `wbFloatAngle`s; for `FormVersion >= 104` (`L9288-9290`), 3× `wbUnused(4)` -> IGNORE! |

*(Note: `NPC_.FMRS.Rotation` (`wbDefinitionsFO4.pas:10414-10416`, `INpcFaceMorphGetter.Rotation`) and `CAMS.DATA.RotationOffset` (`wbDefinitionsFO4.pas:7861`) and `REGN.RDOT.AngleVariance` (`P3UInt16`) are plain `wbFloat` / `u16`, NOT `wbFloatAngle`!)*

#### 2.3 Non-Default Scaled, Rounded & Normalized Floats Active in `gmFO4`

| # | Record Sig(s) | xEdit Subrecord / Field | xEdit Source (`file:line`) | xEdit Transform (`scale`, `digits`, `normalizer`) | Mutagen `I*Getter` Property Path | Mutagen Pre-Scaling? | Required Comparator Action |
| ---: | --- | --- | --- | --- | --- | --- | --- |
| 1 | `ACHR` | `XRDS` (`Radius`) | `wbDefinitionsFO4.pas:4486` | `scale=1`, **`digits=2`** | `IPlacedNpcGetter.Radius` (`Single?`) | No | Round to **2 decimal places**. |
| 2 | `REFR` | `XRDS` (`Radius`) | `wbDefinitionsFO4.pas:11457` | `scale=1`, **`digits=2`** (`wbREFRRadiusToStr` does NOT touch `ctToSortKey`) | `IPlacedObjectGetter.Radius` (`Single?`) | No | Round to **2 decimal places**. |
| 3 | `REFR` | `XPRM\Bounds` (`X, Y, Z`) | `wbDefinitionsFO4.pas:11396-11398` | **`scale=2`**, **`digits=4`** | `IPlacedPrimitiveGetter.Bounds` (`P3Float`) | **YES** (`PlacedPrimitive.cs` pre-multiplies by `2f`) | Round each component to **4 decimal places** (do NOT multiply by 2 again!). |
| 4 | `REFR` | `XPTL` & `XOCP` `Width`, `Height` (`wbSizePosRot`) | `wbDefinitionsCommon.pas:6933-6934` | **`scale=2`**, `digits=6` | `IBoundingGetter.Width`, `.Height` (`Single`) | **No** | Multiply by `2.0` then round to **6 decimal places**. |
| 5 | `MOVT` | `INAM\Directional`, `Rotation Speed` | `wbDefinitionsFO4.pas:9335, 9337` | **`scale=180/Pi`**, `digits=6` (**NO `[0,360)` wrap!**) | `IAnimationChangeThresholdsGetter.Directional`, `.RotationSpeed` (`Single`) | **No** (`MovementType.xml` has no `isRotation`) | Multiply by `180.0 / Math.PI` then round to **6 decimal places** (do NOT wrap mod 360!). |
| 6 | `SMQN` | `RNAM` (`Hours until reset`) | `wbDefinitionsFO4.pas:8694` | **`scale=1/24`**, `digits=6` | `IStoryManagerQuestNodeGetter.HoursUntilReset` (`Single?`) | **YES** (`StoryManagerNodes.xml:34` `divisor="24"`) | Already `/ 24`; standard 6-digit float compare. |
| 7 | `WRLD` | `ONAM\Cell {X,Y,Z} Offset` (`wbWorldMapOffset`) | `wbDefinitionsCommon.pas:10178, 10181, 10186` | **`scale=0.01`**, `digits=6` | `IWorldspaceGetter.WorldMapOffsetScale`? Check: `IWorldspaceMapGetter.CellOffset` (`P3Float`, `Worldspace.xml`) | **No** | Multiply by `0.01` then round to **6 decimal places**. |
| 8 | `WRLD` | `NAM0`, `NAM9` (`wbWorldObjectBounds`) | `wbDefinitionsCommon.pas:10254, 10257, 10268, 10271` | **`scale=1/4096`**, `digits=6` (for FO4 `IsSF1=False`) | `IWorldspaceGetter.ObjectBoundsMin`, `.ObjectBoundsMax` (`P2Float`) | **YES** (`Worldspace.cs:39-48, 169-179` pre-divides by `4096f`) | Already `/ 4096`; standard 6-digit float compare. |
| 9 | `BNDS`, `GDRY`, `IMGS`, `LENS`, `MATO`, `MATT` (6) | `wbFloatColors` (3 floats R,G,B) | `wbDefinitionsFO4.pas:7349, 7370, 7899, 9325, 12224, 12262, 12263, 12269, 12352`; `wbDefinitionsCommon.pas:7133-7172` | `scale=255`, `digits=0`, `wbNormalizeToRange(0, 255)` | `IBendableSplineGetter.DefaultColor` (*BUG: 16B AlphaFloat!*), `IGodRaysGetter.{BackColor,ForwardColor,AirColor}`, `IImageSpaceGetter.TintColor`, `ILensFlareSpriteDataGetter.Tint`, `IMaterialObjectGetter.SinglePassColor`, `IMaterialTypeGetter.HavokDisplayColor` (`Color`) | **YES** (`IBinaryStreamExt.cs:80-94` `(byte)Math.Round(255 * f)`) | Matches xEdit for `[0, 1]` floats (note Mutagen overflows `(byte)` if `1 < f < 255` instead of clamping to `255`). Also `IMGS.Cinematic`/`Tint` has 2nd `wbFloatColors` at `FO4:7349` — verify `ImageSpace.xml`. |
| 10 | `NPC_`, `IMAD`, `REFR` (3) | `wbFloatRGBA` (4 floats R,G,B,A) | `wbDefinitionsFO4.pas:10382, 11399`; `wbDefinitionsCommon.pas:7197-7244, 8527` | `scale=255`, `digits=0`, `wbNormalizeToRange(0, 255)` | `INpcGetter.TextureLighting` (`Color`), `IColorFrameGetter.Color` (`Color`), `IPlacedPrimitiveGetter.Color` (`NoAlphaFloat`) + **`IPlacedPrimitiveGetter.Unknown` (`Single` = Alpha!)** | Partial (`Unknown` is raw `Single`!) | **`IPlacedPrimitiveGetter.Unknown`** MUST be normalized via `Math.Round(Math.Clamp(v * 255.0, 0.0, 255.0))` (0 digits)! |

---

### B.3 Unused / Padding / Zero-Sort-Key Fields & Mutagen 209-Property Reverse Audit

#### 3.1 `dfZeroSortKey` Definitions Active in `gmFO4` (2 Total)
1. `wbDefinitionsFO4.pas:5062` — `CTDA` Parameter Union branch `{0}` (`wbByteArray('Unknown', 4).IncludeFlag(dfZeroSortKey)`): unknown condition parameter slot -> zero sort key (ignored when comparing conditions!).
2. `wbDefinitionsFO4.pas:5063` — `CTDA` Parameter Union branch `{1}` (`wbByteArray('None', 4, cpIgnore).IncludeFlag(dfZeroSortKey)`): unused condition parameter slot (`ptNone`) -> `cpIgnore` + zero sort key.
- **Mutagen mapping**: `IFunctionConditionDataGetter.ParameterOneNumber` / `ParameterTwoNumber` (and `ParameterOneRecord` / `ParameterTwoRecord`): when the `Condition.Function`'s xEdit `ParamType1` or `ParamType2` (`wbConditionFunctions[0..478]`, `wbDefinitionsFO4.pas:291-770`) is `ptNone`, `ptString` (`{4}`, `cpIgnore` + `ctToSortKey='0'`), or unmapped `{0}`, the 4-byte numeric/record parameter slot MUST be ignored! (Actual string parameters live in `ParameterOneString` / `ParameterTwoString` -> `CIS1`/`CIS2`, which ARE `cpNormal`!).

#### 3.2 `wbByteColors` Alpha Padding Trap (43 `Color` + 4 `ByteArray` = 47 Fields!)
In xEdit (`wbDefinitionsCommon.pas:7014, 7029`), `wbByteColors` defines `[Red(u8), Green(u8), Blue(u8), wbUnused(1)]`, so the 4th byte (Alpha) is `cpIgnore` / zero-sort-key. In `Mutagen.Bethesda.Fallout4`, **43 of 48** `<Color binaryType="Alpha" />` properties map to `wbByteColors` and **MUST compare RGB only (ignoring `.A`)**:
- `IAmbientColorsGetter` (7): `DirectionalXPlus`, `DirectionalXMinus`, `DirectionalYPlus`, `DirectionalYMinus`, `DirectionalZPlus`, `DirectionalZMinus`, `Specular` (`AmbientColors.xml:5-11`)
- `IDecalGetter.Color` (1) (`Decal.xml:15`, `wbDODT` `FO4:3354`)
- `IActivatorGetter.MarkerColor` (1) (`Activator.xml:18`, `FO4:5583`)
- `ICellLightingGetter` (6): `AmbientColor`, `DirectionalColor`, `FogNearColor`, `FogFarColor`, `ForColorHighNear` *(typo!)*, `ForColorHighFar` *(typo!)* (`Cell.xml:91-93, 102, 110-111`)
- `ICollisionLayerGetter.DebugColor` (1) (`CollisionLayer.xml:7`, `FO4:9488`)
- `IEffectShaderGetter` (4): `FillColorKey1`, `EdgeEffectColor`, `FillColorKey2`, `FillColorKey3` (`EffectShader.xml:19, 29, 52-53`)
- `ILightGetter.Color` (1) (`Light.xml:20`)
- `ILightingTemplateGetter` (6): `AmbientColor`, `DirectionalColor`, `FogNearColor`, `FogFarColor`, `FogColorHighNear`, `FogColorHighFar` (`LightingTemplate.xml:7-9, 18, 26-27`)
- `INpcFaceTintingLayerGetter.Color` (1) (`Npc.xml:196`, `FO4:10394`)
- `IRegionGetter.MapColor` (1) (`Region.xml:5`, `FO4:11812`)
- `IWaterGetter` (6): `FogShallowColor`, `FogDeepColor`, `FogUnderwaterColor`, `PhysicalReflectionColor`, `SiltLightColor`, `SiltDarkColor` (`Water.xml:17-18, 25, 40, 51-52`)
- `IWeatherColorGetter` (8): `Sunrise`, `Day`, `Sunset`, `Night`, `EarlySunrise`, `LateSunrise`, `EarlySunset`, `LateSunset` (`Weather.xml:131-139`)
- **PLUS 4 raw `ByteArray` properties containing `wbByteColors` padding**:
  - `IFloraGetter.PNAM` (`Flora.xml:15`, `FO4:12114`): ignore byte `[3]`.
  - `IFurnitureGetter.PNAM` (`Furniture.xml:17`, `FO4:6808`): ignore byte `[3]`.
  - `ITerminalGetter.PNAM` (`Terminal.xml:16`, `FO4:12625`): ignore byte `[3]`.
  - `ILightingTemplateGetter.Unused` (`LightingTemplate.xml:17`, `Byte[32]` = `wbAmbientColors('Unused')`, `FO4:8579`): **LIVE RGB + Fresnel**, ignore ONLY the 7 alpha padding bytes at indices `{3, 7, 11, 15, 19, 23, 27}` (and bytes `28..31` are `f32 Fresnel Power`!).
- **The ONLY 5 `<Color binaryType="Alpha" />` properties with LIVE Alpha (DO NOT ignore `.A`)**:
  1. `IKeywordGetter.Color` (`KYWD.CNAM`, `wbByteRGBA`, `FO4:6888`)
  2. `ILocationReferenceTypeGetter.Color` (`LCRT.CNAM`, `wbByteRGBA`, `FO4:6900`)
  3. `IActionRecordGetter.Color` (`AACT.CNAM`, `wbByteRGBA`, `FO4:6911`)
  4. `ILocationGetter.Color` (`LCTN.CNAM`, `wbByteRGBA`, `FO4:8113`)
  5. `IColorDataGetter.Color` (`CLFM.CNAM`, `wbInteger(..., wbCLFMColorToStr)` -> `ctToSortKey: IntToHex(aInt, 8)`, `FO4:9517, 1504`)

#### 3.3 Hidden `wbUnused` Bytes Embedded Inside Wider Mutagen Properties (Not Named `Unknown`/`Unused`!)

| Mutagen `I*Getter` Property | CLR Type | xEdit Layout (`file:line`) | Required Comparator Rule |
| --- | --- | --- | --- |
| `ILockDataGetter.Level` (`XLOC`) | `LockLevel` (4-byte enum) | `u8 Level` + `wbUnused(3)` (`FO4:4439-4452, 11591-11604`) | Mask `((uint)Level) & 0xFF` (plus `wbREFRAfterLoad` maps `0 -> 1` on `REFR`!). |
| `ILockDataGetter.Flags` (`XLOC`) | `LockData.Flag` (4-byte enum) | `u8 Flags` + `wbUnused(3)` (`FO4:4454-4455, 11606-11607`) | Mask `((uint)Flags) & 0xFF`. |
| `IAmmunitionGetter.Flags` (`AMMO.DNAM`) | `Ammunition.Flag` (4-byte enum) | `u8 Flags` + `wbUnused(3)` (`FO4:5703-5704`) | Mask `((uint)Flags) & 0xFF`. |
| `IQuestDataGetter.Type` (`QUST.DNAM`) | `Quest.TypeEnum` (4-byte enum) | `u8 Type` + `wbUnused(3)` (`FO4:10666-10667`) | Mask `((uint)Type) & 0xFF`. |
| `ICellGridGetter.Flags` (`CELL.XCLC`) | `CellGrid.Flag` (4-byte enum) | `u8 LandFlags` + `wbUnused(3)` (`wbDefinitionsCommon.pas:8745-8746`) | Mask `((uint)Flags) & 0xFF` (and `wbLandFlags` uses `aUnknownIsUnused=True` -> mask `0xFF`). |
| `IImageSpaceAdapterGetter.DepthOfFieldFlags` (`IMAD.DNAM`) | `UInt32` / enum (4 bytes) | `u16 Flags` + `wbUnused(2)` (`FO4:7454-7455`) | Mask `((uint)DepthOfFieldFlags) & 0xFFFF`. |
| `IEnableParentReferenceGetter.Grid` (`LCTN.ACEP/LCEP`) | `P2Int16` (`swapCoords="true"`) | `u8 Flags` + `wbUnused(3)` (`FO4:8082-8088, 8095-8101`) | Low byte of `Grid.Y` (first byte on disk due to `swapCoords`) is `Flags`; upper 3 bytes are `wbUnused(3)`! (Whole subrecord is `cpBenign`). |
| `IFurnitureGetter.UsesSkill` (`FURN.WBDT`) | `Byte` / enum | `wbUnused(1)` (`FO4:6834`) | **IGNORE unconditionally!** |
| `IBookTeachesNothingGetter.RawContent` (`BOOK.DNAM`) | `UInt32` | `wbUnused(4)` (`FO4:5855`) | **IGNORE unconditionally!** |
| `IConstructibleObjectGetter.NAM1`, `NAM2`, `NAM3` | `ReadOnlyMemorySlice<Byte>?` | `wbUnused(NAM1/2/3)` (`FO4:10212-10214`) | **IGNORE unconditionally!** |
| `IDialogViewGetter.ENAM`, `DNAM` | `ReadOnlyMemorySlice<Byte>?` | `wbUnused(ENAM/DNAM)` (`FO4:8760-8761`) | **IGNORE unconditionally!** |
| `IHolotapeTerminalGetter` / `NOTE` (`DATA`) | `wbUnused(4)` on `NOTE` (`FO4:12430`) | `NOTE.DNAM`/`PNAM` union branch 0 = `wbUnused(4)` | Verify `HolotapeData` subclasses; Mutagen omits `wbUnused(4)` on empty branches (`HolotapeSound`/`Program`/etc.). |
| `IMagicEffectGetter` (`DATA` offset +4 `wbUnused(4)`) | Omitted by Mutagen (`MagicEffect.xml` skips/zeroes) | `FO4:10045` (`wbUnused(4)`), `FO4:10048` (`wbUnused(2)` -> exposed as `Unknown1`!) | `Unknown1` MUST be ignored; offset +4 omitted by Mutagen. |
| `IExtraDataGetter` (`COED`, `wbUnused(4)` at `FO4:3228`) | Omitted/covered by `ExtraData.cs` union (`Owner`) | `wbUnused(4)` when no owner (`FO4:3228`) | Ignored when `Owner` is null/empty. |
| `IOwnershipGetter.NoCrime` (`XOWN`, `Ownership.xml:11`) | `Bool` (`byteLength="4" importantByteLength="1"`) | `u8 NoCrime` + `wbUnused(3)` (`wbDefinitionsCommon.pas:9432-9433`) | Mutagen `importantByteLength="1"` already ignores upper 3 bytes! `IOwnershipGetter.Unknown` (`Int32`) is `wbUnused(4)` (`Common:9431`) -> IGNORE! |

#### 3.4 `wbUnused` Fields Completely Omitted by Mutagen (No Comparator Rule Needed)
- `wbNull := wbUnused(-255)` (`FO4:3212`, VMAD type 0), `wbObjectModProperties` `wbUnused(3)` (`L5405`), `wbUnused(3)` (`L5412`), `wbUnused(2)` (`L5414`) — skipped in `ObjectTemplate.cs:58-60`; `wbOBTSReq` `wbUnused(1)` x2 (`L5439, L5441`) — skipped via `frame.Position += 1` (`ObjectTemplate.cs:24, 26`); `REGN.RDAT` `wbUnused(2)` (`L11830`) — skipped in `Region.xml`; `RACE.BodyData` `wbUnused(INDX, 0)` (`L10980`) — omitted; `wbFaction` `IsFO4Plus(nil, wbUnused(3))` (`Common:8856`) — inactive in FO4; `wbIdleAnimation` `wbBelowVersion(14, wbUnused(3))` (`Common:8966`) — skipped in `PackageIdles`; `wbFromSize` `wbUnused()` (`Common:6689, 6706`, `PERK` union branches); `wbPLDT`/`wbPLVD` `{7} wbUnused(4)` — exposed as `ILocationFallbackGetter.Data` when `Type == AtPackageLocation (7)` (see Section 4!).

#### 3.5 Exhaustive Reverse Audit of ALL 209 Mutagen `Unknown*`/`Unused*`/`Versioning`/`DataTypeState`/`Version2`/`Break*` Properties

Every single one of the **209** matching properties across all 580 `I*Getter` interfaces in `Mutagen.Bethesda.Fallout4` has been cross-referenced against `wbDefinitionsFO4.pas` and `wbDefinitionsCommon.pas`:

##### Category A — Genuine xEdit `wbUnused` / `cpIgnore` (MUST IGNORE in `Fallout4SemanticRules`: **54 properties**)
1. `IConditionGetter.Unknown1` (`Byte[3]`) -> `wbUnused(3)` (`FO4:5124`)
2. `IFunctionConditionDataGetter.Unknown2` (`UInt16`) -> `wbUnused(2)` (`FO4:5130`)
3. `IEnableParentGetter.Unknown` (`Byte[3]`) -> `wbUnused(3)` (`FO4:4272`)
4. `IObjectModEnumPropertyGetter.Unused` (`UInt32`) -> `wbUnused(4)` (`FO4:5427`, `wbOMODDataPropertyValue2Decider` branch 0)
5. `IObjectModStringPropertyGetter.Unused` (`UInt32`) -> `wbUnused(4)` (`FO4:5427`)
6. `IOwnershipGetter.Unknown` (`Int32`) -> `wbUnused(4)` (`Common:9431`)
7. `IRagdollDataGetter.Unused` (`Byte[3]`) -> `wbUnused(3)` (`Common:9471`)
8. `IScriptObjectPropertyGetter.Unused` (`UInt16`) -> `wbUnused(2)` (`FO4:3665, 3682`)
9. `IEdgeLinkGetter.Unknown` (`Int32`) -> `cpIgnore` (`wbNAVMEdgeLinksGetCP`, `FO4:4342`, `Common:2452`)
10. `IEdgeLinkGetter.Unknown2` (`SByte`) -> `cpIgnore` (`wbNAVMEdgeLinksGetCP`, `FO4:4345`, `Common:2452`)
11. `IArmorGetter.Unused` (`Byte[3]`) -> `wbUnused(3)` (`FO4:5773`)
12. `IAttractionRuleGetter.Unused` (`UInt16`) -> `wbUnused(2)` (`FO4:12213`)
13. `IGrassGetter.Unknown` (`Byte`) -> `wbUnused(1)` (`FO4:9557`)
14. `IGrassGetter.Unknown2` (`UInt16`) -> `wbUnused(2)` (`FO4:9559`)
15. `IGrassGetter.Unknown3` (`Byte[3]`) -> `wbUnused(3)` (`FO4:9579`)
16. `IImageSpaceGetter.DepthOfFieldUnused` (`Int16`) -> `wbUnused(2)` (`FO4:7376`)
17. `ILandscapeVertexHeightMapGetter.Unknown` (`P3UInt8`) -> `wbUnused(3)` (`Common:9039`)
18. `ILayerHeaderGetter.Unused` (`Byte`) -> `wbUnused(1)` (`Common:9052, 9066`)
19. `ILeveledItemEntryDataGetter.Unused` (`Int16`) -> `wbUnused(2)` (`Common:9122`)
20. `ILeveledItemEntryDataGetter.Unused2` (`SByte`) -> `wbUnused(1)` (`Common:9129`)
21. `ILeveledNpcEntryDataGetter.Unused` (`Int16`) -> `wbUnused(2)` (`Common:9122`)
22. `ILeveledNpcEntryDataGetter.Unused2` (`SByte`) -> `wbUnused(1)` (`Common:9129`)
23. `ILightingTemplateGetter.Unknown` (`Int32`) -> `wbUnused(4)` (`FO4:8584`) *(INVERTED TRAP: `.Unused` is LIVE, `.Unknown` is `wbUnused`!)*
24. `IMagicEffectGetter.Unknown1` (`UInt16`) -> `wbUnused(2)` (`FO4:10048`)
25. `INavigationDoorLinkGetter.Unused` (`Int16`) -> `wbUnused(2)` (`FO4:11617`)
26. `INpcGetter.Unknown` (`Int16`, `ACBS`) -> `wbUnused(2)` (`FO4:10282`)
27. `INpcGetter.Unused` (`Byte`, `DNAM`) -> `wbUnused(1)` (`FO4:10352`)
28. `IPackageGetter.Unknown3` (`Byte[3]`, `PSDT`) -> `wbUnused(3)` (`FO4:10505`)
29. `IPackageBranchGetter.Unknown` (`IReadOnlyList<ReadOnlyMemorySlice<Byte>>`, `PFOR`) -> `cpIgnore` (`FO4:10571`)
30. `IPlacedObjectMapMarkerGetter.Unknown` (`Byte`, `TNAM`) -> `wbUnused(1)` (`FO4:11766`)
31. `IPlacedObjectSplineGetter.Unknown` (`Byte[]`, `XBSD` tail) -> `wbUnused(0)` (`FO4:11536`)
32. `IProjectileGetter.Unused` (`Byte[]?`, `PROJ.DATA`) -> `cpIgnore` (`FO4:7057`)
33. `IQuestDataGetter.Unused` (`Byte`, `QUST.DNAM`) -> `wbUnused(1)` (`FO4:10648`)
34. `IShaderParticleGeometryGetter.Unknown1`..`Unknown12` (**12** `Single` props!) -> 12× `wbUnused(4)` (`FO4:6068-6093`)
35. `IWeatherGetter.Unknown` (`UInt16`, `WTHR.DATA`) -> `wbUnused(2)` (`FO4:12996`)
36. `IWeatherMagicGetter.Unknown` (`UInt64`, `WTHR.UNAM`) -> `wbFromVersion(130, wbUnused(8))` (`Common:9966`)
37. `IFallout4MajorRecordGetter.FormVersion` (`UInt16`) -> `cpIgnore` (`Common:8625`)
38. `IFallout4MajorRecordGetter.Version2` (`UInt16`) -> `cpIgnore` (`Common:8626`, `Version Control Info 2`)
39. `IFallout4ModHeaderGetter.FormVersion` (`UInt16`) -> `cpIgnore` (`Common:8625`)
40. `IFallout4ModHeaderGetter.Version2` (`UInt16`) -> `cpIgnore` (`Common:8626`)
41. `ICellNavmeshParentGetter.UnusedWorldspaceParent` (`IFormLinkGetter<IWorldspaceGetter>`) -> always `FormKey.Null` by construction (`NavmeshGeometry.cs:30-33`)
42. `ISceneGetter.Unused`, `ISceneGetter.Unused2`, `ISceneActionGetter.Unused` (`IScenePhaseUnusedDataGetter?`) -> **3 props**: legacy Oblivion/Skyrim `SCHR/SCDA/SCTX/QNAM/SCRO` NOT present in `wbDefinitionsFO4.pas` `SCEN`!

##### Category B — Conditional `wbUnused` / `SetDontShow` (MUST use predicate: **7 properties**)
1. `IMovementDirectionDataGetter.Unused1`, `Unused2` (`Int32`, `RACE.SPED`) -> `wbUnused(4)` (`FO4:9087-9210`) when `FormVersion < 104`, **LIVE `wbFloat` (`Standing`/`Sprint`)** when `FormVersion >= 104` (`FO4:9238-9265`)!
2. `IMovementRotationDataGetter.Unused1`, `Unused2` (`Int32`, `RACE.SPED`) -> `wbUnused(4)` when `FormVersion < 104`, **LIVE `wbFloatAngle` (`Standing`/`Sprint`)** when `FormVersion >= 104` (`FO4:9268-9285`)!
3. `IMovementDataGetter.Unused` (`Byte[12]`, `RACE.SPED` tail) -> `3 × wbUnused(4)` when `FormVersion >= 104` (`FO4:9288-9290`), **LIVE `3 × wbFloatAngle`** in the 44-byte `FormVersion < 104` branch (`FO4:9234-9236`)!
4. `IIdleMarkerGetter.Unknown` (`IDLM.QNAM`) -> **LIVE `cpNormal`** normally, **IGNORED** when `wbIdleMarkerQNAMDontShow` is true (see Section 4.2)!
5. **Literal `'Unused'` (`ndUnused = True` -> `cpIgnore` + `DontShow = True` via `wbInterface.pas:13680-13696`)**:
   - `IImageSpaceAdapterGetter.Unknown08/48` .. `Unknown10/50`, `Unknown14/54` (**20** `IReadOnlyList<IKeyFrameGetter>?` props, `FO4:7493-7507`, `Common:9613-9632`): `wbTimeInterpolatorsMultAdd(..., 'Unused')` literally names both struct and children `'Unused'` -> **Category A UNCONDITIONAL IGNORE**!
   - `ILightingTemplateGetter.Unused` (`FO4:8579`, `Common:6984`): `wbAmbientColors('Unused')` literally names the struct `'Unused'` -> **Category A UNCONDITIONAL IGNORE**!
   - `IWeaponGetter.Unknown` (`Weapon.xml:54`, `FO4:12856`): `wbFloat('Unused')` -> **Category A UNCONDITIONAL IGNORE**!
   - Non-suspect-named literal `'Unused'` fields ALSO unconditionally ignored via `ndUnused = True`: **`INpcGetter.NAM7`** (`FO4:10361`, `wbFloat(NAM7, 'Unused', cpNormal, True)` -> `cpIgnore` + `DontShow`!), **`IWaterGetter.DATA`** (`FO4:12739`), **`IWaterGetter.GNAM`** (`FO4:12806`), and **`IMagicEffectGetter.AssociativeItem`** union branch `{0}` (`FO4:10034`).

##### Category C — Mutagen Structural / GRUP / Versioning Metadata (IGNORE in record-field diff; handle via `esOptionalAndMissing`: **39 properties**)
- **13 `Versioning` (`*VersioningBreaks`) props**: `IEnableParentGetter.Versioning`, `ILinkedReferencesGetter.Versioning`, `ILocationTargetRadiusGetter.Versioning`, `ISplineConnectionGetter.Versioning`, `IWaterReflectionGetter.Versioning`, `ICellLightingGetter.Versioning`, `IConstructibleCreatedObjectCountGetter.Versioning`, `ICrimeValuesGetter.Versioning`, `IFurnitureMarkerParametersGetter.Versioning`, `IMovementDataGetter.Versioning`, `IPlacedObjectLightingGetter.Versioning`, `IPlacedObjectSplineGetter.Versioning`, `IQuestAdapterGetter.Versioning`, `IRadioReceiverGetter.Versioning`, `ISoundRepeatGetter.Versioning`, `ISplineLinkGetter.Versioning`, `IWeatherColorGetter.Versioning`, `IWeatherMagicGetter.Versioning` (**18** `Versioning` props total!).
- **16 `*DataTypeState` props**: `IBendableSplineGetter.DNAMDataTypeState`, `ICameraShotGetter.DATADataTypeState`, `ICombatStyleGetter.CSMEDataTypeState`, `ICombatStyleGetter.CSLRDataTypeState`, `IDebrisModelGetter.DATADataTypeState`, `IFurnitureGetter.WBDTDataTypeState`, `IImageSpaceGetter.DNAMDataTypeState`, `IImageSpaceAdapterGetter.DNAMDataTypeState`, `ILightGetter.DATADataTypeState`, `ILightingTemplateGetter.DATADataTypeState`, `IMaterialObjectGetter.DATADataTypeState`, `IMovementTypeGetter.SPEDDataTypeState`, `INpcFaceTintingLayerGetter.TENDDataTypeState`, `IObjectEffectGetter.ENITDataTypeState`, `IQuestObjectiveTargetGetter.QSTADataTypeState`, `IStaticGetter.DNAMDataTypeState`, `ITransformGetter.DATADataTypeState`, `IWaterGetter.DNAMDataTypeState`, `IWeatherGetter.NAM0DataTypeState`, `IWeatherGetter.FNAMDataTypeState`, `IWeatherGetter.DATADataTypeState`, `IWeatherGetter.IMSPDataTypeState` (**22** `*DataTypeState` props total!).
- **10 GRUP Header Unknown props** (not MajorRecord subrecord data!): `IFallout4GroupGetter.Unknown`, `IFallout4ListGroupGetter.Unknown`, `ICellGetter.UnknownGroupData`, `ICellGetter.PersistentUnknownGroupData`, `ICellGetter.TemporaryUnknownGroupData`, `ICellBlockGetter.Unknown`, `ICellSubBlockGetter.Unknown`, `IDialogTopicGetter.Unknown`, `IQuestGetter.Unknown`, `IWorldspaceGetter.SubCellsUnknown`, `IWorldspaceBlockGetter.Unknown`, `IWorldspaceSubBlockGetter.Unknown` (**12** GRUP header props!).
- *(Total Category C = `18 + 22 + 12 = 52` properties!)*

##### Category D — LIVE `cpNormal` xEdit Fields Named `Unknown*`/`Unused*`/`Break*` (MUST NOT BE IGNORED: **97 properties!**)
Every single one of these was verified to be **`cpNormal`** (NOT `wbUnused` and NOT `cpIgnore`) in `wbDefinitionsFO4.pas` / `wbDefinitionsCommon.pas`:
- `IConditionDataGetter.Unknown3` (`Parameter #3`, `FO4:5159`)
- `IDestructableDataGetter.Unknown` (`DEST\Unknown`, `wbByteArray('Unknown', 2)`, `FO4:4219`)
- `IDoorTriangleGetter.Unknown` (`NVNM\Door Links\CRC Hash`, `FO4:4351`)
- `INavmeshTriangleGetter.Unknown` (`NVNM\Triangles\Unknown`, `FO4:4332`)
- `INavmeshWaypointGetter.Unknown` (`NVNM\Waypoints\Flags`, `FO4:4388`)
- `IScriptFragmentIndexedGetter.Unknown`, `Unknown2` (`TERM` VMAD high u16 of `Fragment Index` + `wbUnknown(1)`, `FO4:3896-3897`)
- `ISplineConnectionGetter.Unknown` & `ISplineLinkGetter.Unknown` (`XPLK\wbUnknown`, `FO4:11775`)
- `IAObjectModificationGetter.Unknown` (`OMOD.DATA\Unknown`, `FO4:12450`)
- `IAPlacedTrapGetter.UnknownReference` (`XASP` Acoustic Parent, `FO4:3173`)
- `IArmorAddonGetter.Unknown`, `Unknown2` (`ARMA.DNAM\Unknown`, `FO4:5805-5807`)
- `ICellWaterVelocityGetter.Unknown`, `Unknown2` (`CELL.XWCU`, `FO4:5990-5994`)
- `IClassGetter.Unknown` (`CLAS.DATA\wbUnknown(4)`, `FO4:6045`)
- `ICrimeValuesGetter.Unknown`, `WerewolfUnused` (`FACT.CRVA`, `FO4:6759, 6763`)
- `IDialogResponseGetter.Unknown` (`INFO.TRDA\Unknown`, `FO4:9671`)
- `IEffectShaderGetter.Unknown`, `Unknown2`, `Unknown3`, `Unknown4`, `Unknown5`, `Unknown6` (`EFSH.DNAM` `wbByteArray`/versioned fields, `FO4:6457-6635`)
- `IFaceFxPhonemesGetter.Unknowns` (`RACE.PHWT` extra phonemes, `FO4:10902`)
- `IFurnitureMarkerParametersGetter.Unknown` (`FURN.SNAM\wbFromVersion(125, wbByteArray('Unknown', 3))`, `FO4:5267`)
- `IImageSpaceAdapterGetter.Unknown` (`UInt64` = Vignette Radius+Strength counts, `FO4:7456-7457`) *(note: `Unknown08/48..Unknown14/54` are Category A UNCONDITIONAL IGNORE via `ndUnused = True`!)*
- `IImpactGetter.Unknown` (`IPCT.DATA\Unknown`, `FO4:7935`)
- `ILinkedDoorGetter.Unknown` (`NAVI.NVMI\Door Links\CRC Hash`, `FO4:7193`)
- `ILockDataGetter.Unused` (`XLOC\wbUnknown`, `FO4:4456, 11608`)
- `IMaterialTypeGetter.BreakableFX` (`MATT.ANAM`, `FO4:7911` — regex matched `Break*`, obviously LIVE!)
- `IMorphGroupGetter.UnknownMPPK`, `UnknownMPGS` (`RACE` `MPPK`/`MPGS`, `FO4:3075-3076`)
- `IMorphPresetGetter.UnknownMPPM`, `UnknownMPPF` (`RACE` `MPPM`/`MPPF`, `FO4:3074, 3076`)
- `INavigationMapInfoGetter.Unknown` (`Flags`), `UnknownFloat` (`Preferred Merge`), `Unknown2` (`Unknown`, `FO4:7181-7206`)
- `INeckFatAdjustmentsScaleGetter.Unknown` (`RACE.NPOS\Unknown`, `FO4:11200`)
- `INpcFaceMorphGetter.Unknown1`, `Unknown2` (`NPC_.FMRS`, `FO4:10418-10419`)
- `IPackageGetter.Unknown`, `Unknown2` (`PACK.PKDT\wbUnknown(1)`, `wbUnknown(2)`, `FO4:10489, 10491`)
- `IPackageBranchGetter.FlagsOverrideUnused` (`PACK.PFO2` 2nd override, `FO4:10566`)
- `IPackageFlagsOverrideGetter.Unknown` (`PACK.PFO2\Unknown`, `FO4:10562`)
- `IPerkScriptFragmentGetter.Unknown`, `Unknown2` (`PERK` VMAD high u16 of `Fragment Index` + `wbUnknown(1)`, `FO4:3896-3897`)
- `IPlacedObjectGetter.Unknown` (`REFR.XRMR\Unknown`, `FO4:11444`)
- `IPlacedPrimitiveGetter.Unknown` (`REFR.XPRM\Color.Alpha`, `FO4:11399` — LIVE float RGBA Alpha!)
- `IQuestGetter.UnusedConditions` (`QUST` Story Manager Conditions after `NEXT`, `FO4:10676` — LIVE!)
- `IQuestScriptFragmentGetter.Unknown`, `Unknown2` (`QUST` VMAD high u16 of `Quest Stage` + `wbUnknown(1)`, `FO4:3930, 3932`)
- `IQuestStageGetter.Unknown` (`QUST.INDX\Unknown`, `FO4:10682`)
- `IRaceGetter.Unknown`, `Unknown2` (`RACE.DATA`, `FO4:11037-11110`)
- `IRegionAreaGetter.Unknown` (`REGN.ANAM`, `FO4:11894`)
- `IRegionGrassGetter.Unknown` (`REGN.RDGS\Unknown`, `FO4:11883`)
- `IRegionObjectGetter.Unknown`, `Unknown2` (`REGN.RDOT\Unknown`, `FO4:11849-11876`)
- `IRelationshipGetter.Unknown` (`RELA.DATA\Unknown`, `FO4:9527`)
- `IReverbParametersGetter.Unknown` (`REVB.DATA\Unknown`, `FO4:9544`)
- `IScenePhaseFragmentGetter.Unknown` (`SCEN` VMAD `Phase Index` / `Unknown` — width-swapped in Mutagen!, `FO4:3992-3993`)
- `ISoundLoopAndRumbleGetter.Unknown` (`SNDR.LNAM\Unknown`, `FO4:9361`)
- `ISoundOutputDataGetter.Unknown` (`SOPM.NAM1\Unknown`, `FO4:9435`)
- `IVendorValuesGetter.Unknown`, `Unknown2` (`FACT.VENV\Unknown`, `FO4:6775, 6779`)
- `IWaterVelocityGetter.Unknown`, `Unknown2`, `Unknown3` (`REFR.XWCU`, `FO4:11507-11511`)
- `IWeaponGetter.Unknown2`, `Unknown3` (`WEAP.DNAM`, `FO4:12872-12912`) *(note: `IWeaponGetter.Unknown` at `Weapon.xml:54` is `wbFloat('Unused')` at `FO4:12856` -> Category A UNCONDITIONAL IGNORE via `ndUnused = True`!)*
- `IWeatherGetter.UnknownColor` (`WTHR.NAM0` color slot #3, `FO4:12987`)

*(Exact sum check: 54 Cat A + 6 Cat B [counting `MovementDirectionData.Unused1/2`, `MovementRotationData.Unused1/2`, `MovementData.Unused`, `IdleMarker.Unknown`] + 52 Cat C + 97 Cat D = **209 properties accounted for with zero omissions**!)*


---

### B.4 Unconditional & Conditional `cpIgnore`, `cpNormalIgnoreEmpty`, `SetDontShow`, `wbNeverShow`, `SetGetCP`, `PartialForm`, & Flag Masks

In xEdit's conflict engine (`TES5Edit/Core/wbConflict.pas:445-560`), an element is excluded from ITM comparison if its effective conflict priority is `cpIgnore` (static or returned by `SetGetCP`) **OR** its `SetDontShow` callback returns `True` (including `wbNeverShow`). In `gmFO4` (`wbDefinitionsCommon.pas` + `wbDefinitionsFO4.pas`), there are **136** priority/visibility annotations, **5** `PartialForm`-eligible record signatures, **10** record-header `aFlagsToIgnore` masks, **5** `SetFlagHasDontShow` record types, and **9** `wbFlags(..., aUnknownIsUnused := True)` bitmasks.

#### 4.1 Unconditional `cpIgnore` Subrecords & Fields (Non-`wbUnused`)

*(Every `wbUnused` field is already cataloged in Section 3. Below are all non-`wbUnused` fields unconditionally marked `cpIgnore` in `gmFO4`.)*

| Record Sig(s) | xEdit Subrecord / Field | xEdit Source (`file:line`) | Mutagen `I*Getter` Property Path | Comparator Rule |
| --- | --- | --- | --- | --- |
| All MajorRecords | Record Header: `Data Size`, `Version Control Info 1` (`wbVCI1ToStrAfterFO4`), `Form Version`, `Version Control Info 2` | `wbDefinitionsCommon.pas:8618-8626` | `IFallout4MajorRecordGetter.{FormVersion, VersionControl, Version2}` (and `IFallout4ModHeaderGetter.{FormVersion, Version2}`) | Ignore unconditionally (`DataSize` is not exposed). |
| All `IScriptedGetter` | `VMAD`: `Version` (`itS16`), `Object Format` (`itS16`) | `wbDefinitionsFO4.pas:3809, 3814` | `IAVirtualMachineAdapterGetter.{Version, ObjectFormat}`; `IQuestFragmentAliasGetter.{Version, ObjectFormat}` (`FO4:3948-3949`) | Ignore unconditionally. |
| `PACK`, `FACT` | `PLDT` / `PLVD` Location union `{2}` (`Near Package Start Location`), `{3}` (`Near Editor Location`), `{12}` (`Unknown`) (plus `{7}` `wbUnused(4)`) | `wbDefinitionsFO4.pas:4118-4119, 4123, 4128, 4141-4142, 4146, 4151` | `ILocationFallbackGetter.Data` (`LocationTargetRadius.cs:13-71`) | Ignore `ILocationFallbackGetter.Data` when `Type is LocationType.NearPackageStart or LocationType.NearEditorLocation or LocationType.AtPackageLocation or LocationType.NearSelf` (`2, 3, 7, 12`). |
| `PACK` | `PTDA` Target Data union `{6}` (`Self`), `{8}` (`Unknown`) | `wbDefinitionsFO4.pas:4179, 4181` | `IPackageTargetSelfGetter.Data`, `IPackageTargetUnknownGetter.Data` (`APackageTarget.cs:51-62`) | Ignore unconditionally. |
| `ACTI`, `FURN`, `NAVM`, `STAT` (4) | `NVNM\Edge Links` (array + all 4 struct fields) | `wbDefinitionsFO4.pas:4340-4347`; `wbDefinitionsCommon.pas:2447-2453` | `INavmeshGeometryGetter.EdgeLinks` (`NavmeshGeometry.xml:44`) | Ignore under QAC (`wbSimpleRecords = False`, `wbNAVMEdgeLinksGetCP`); edges are compared via `Triangles[i]` (`wbEdgeToStr`, Section 7.1). |
| All 23 `wbConditions` owners | `CTDA\Parameter #1/#2` `{1}` (`ptNone`, `cpIgnore` + `dfZeroSortKey`) & `{4}` (`ptString`, `cpIgnore`, `ctToSortKey = '0'`); `CTDA\Reference` `{0}` (`Unused`, `cpIgnore`) | `wbDefinitionsFO4.pas:5063, 5066, 5147-5150`; `wbDefinitionsCommon.pas:6093-6109` | `IConditionDataGetter.Reference` (when `RunOnType != Condition.RunOnType.Reference`); `IFunctionConditionDataGetter.{ParameterOneNumber, ParameterTwoNumber}` when param type is `ptNone` or `ptString` | **CRITICAL**: `wbConditionReferenceDecider` (`Common:6108`) returns `{1}` ONLY when `Run On = 2` (`Reference`); for all other `RunOnType` values (`0, 1, 3..10`), `Reference` is `cpIgnore`! String condition params compare `CIS1`/`CIS2` (`ParameterOneString`/`ParameterTwoString`), ignoring the raw `CTDA` int slot. |
| `TACT` | `PNAM` (`wbUnknown(PNAM, cpIgnore, True)`), `FNAM` (`wbUnknown(FNAM, cpIgnore, True)`) | `wbDefinitionsFO4.pas:5621, 5623` | `ITalkingActivatorGetter.PNAM` (`Int32?`), `ITalkingActivatorGetter.FNAM` (`Int16?`) (`TalkingActivator.xml:13, 15`) | Ignore both unconditionally. |
| `CSTY` | `CSMD` (`wbUnknown(CSMD, cpIgnore)`) | `wbDefinitionsFO4.pas:6188` | `ICombatStyleGetter.CSMD` (`ReadOnlyMemorySlice<Byte>?`) (`CombatStyle.xml:21`) | Ignore unconditionally. |
| `DIAL` | `TIFC` (`Info Count`, `itU32`, `cpIgnore`) | `wbDefinitionsFO4.pas:6408` | Omitted (`DialogTopic.xml:18` custom logic only) | No getter property (computed dynamically). |
| `PROJ` | `DATA` (`Unused`, `wbByteArray(..., cpIgnore)`) | `wbDefinitionsFO4.pas:7057` | `IProjectileGetter.Unused` (`ReadOnlyMemorySlice<Byte>?`) (`Projectile.xml:9`) | Ignore unconditionally. |
| `PERK` | `PRKE\Perk Condition Tab Count` (`itU8`, `cpIgnore`); `PRKF` (`End Marker`, `cpIgnore`) | `wbDefinitionsFO4.pas:7577, 7626` | Omitted (computed/marker in `Perk.cs`) | No getter property. |
| `MESG` | `INAM` (`Icon (unused)`, `cpIgnore`) | `wbDefinitionsFO4.pas:8120` | `IMessageGetter.INAM` (`Int32`, `Message.xml:7`) | Ignore unconditionally. |
| `MATO` | `DNAM` (`Data`, `cpIgnore` + `SetDontShow(wbNeverShow)`) | `wbDefinitionsFO4.pas:9316-9317` | `IMaterialObjectGetter.DNAMs` (`IReadOnlyList<ReadOnlyMemorySlice<Byte>>`, `MaterialObject.xml:6-8`) | Ignore unconditionally. |
| `PACK` | `PFOR` (`Unknown`, `wbRArray('Unknown', wbUnknown(PFOR), cpIgnore)`) | `wbDefinitionsFO4.pas:10571` | `IPackageBranchGetter.Unknown` (`IReadOnlyList<ReadOnlyMemorySlice<Byte>>`, `Package.xml:184-186`) | Ignore unconditionally. |
| `REFR` | `XMBP` (`MultiBound Primitive Marker`, `wbEmpty(..., cpIgnore)`) | `wbDefinitionsFO4.pas:11452` | `IPlacedObjectGetter.IsMultiBoundPrimitive` (`Boolean`, `PlacedObject.xml:15`) | Ignore unconditionally. |
| `TES4` | `OFST` (`Unknown`), `DELE` (`Unknown`), `MAST\DATA` (`Unknown`, 8 bytes) | `wbDefinitionsFO4.pas:12037-12038, 12044` | `IFallout4ModHeaderGetter.{TypeOffsets, Deleted}`; `IMasterReferenceGetter.FileSize` | Ignore (header record is not ITM-cleaned anyway). |
| `WRLD` | `NNAM` (`Canopy Shadow (unused)`, `cpIgnore`); `OFST` (`cpIgnore` + `wbNeverShow`); `CLSZ` (`cpIgnore` + `wbNeverShow`); `RNAM` (`wbWorldLargeRefs`, all fields `cpIgnore` + `wbNeverShow`) | `wbDefinitionsFO4.pas:13107`; `wbDefinitionsCommon.pas:10017-10034, 10079-10097, 10292-10309` | `IWorldspaceGetter.{CanopyShadow, OffsetData, CellSizeData, LargeReferences}` (`Worldspace.xml:5, 40, 45, 46`) | Ignore all 4 unconditionally. |
| `IMAD` | `DNAM` counts for unused curves (`wbIMADMultAddCount('Unused')`) | `wbDefinitionsCommon.pas:8535` | Omitted (Mutagen computes curve counts on write) | No getter property. |
| `EXPL`, `FURN`, `IMAD`, `MATO`, `NPC_`, `QUST`, `RACE`, `TERM`, `WTHR` (9) | `wbFromVersion` / `wbBelowVersion` inactive union branch (`wbEmpty(..., cpIgnore)`) | `wbDefinitionsCommon.pas:6724-6750` | Version-gated fields (e.g., `MOVT` `Unused1/2` for `<104`, `EXPL`, `FURN`, `MATO`, etc.) | Inactive version branch is `cpIgnore`; check `FormVersion` when comparing version-gated fields. |

#### 4.2 `cpNormalIgnoreEmpty` Definitions (2 Total)

Under `wbConflict.pas:503-520`, a `cpNormalIgnoreEmpty` field/element does not create a conflict if it is absent on one side and empty/zero on the other.

1. **`DOBJ.DNAM`** (`wbDefinitionsFO4.pas:8559-8561`): `Use` (`itU32`), `Object ID` (`FormID`), and the `DNAM` array itself are `cpNormalIgnoreEmpty` -> `IDefaultObjectManagerGetter.Objects` (combined with `wbDOBJObjectsAfterLoad` at `FO4:8562`, which strips `Use == 0` entries; empty list == `null` list).
2. **`NPC_.TPLT` Template Actor Entries** (`wbDefinitionsCommon.pas:8600`, `wbNPCTemplateActorEntry`): each slot FormID is `cpNormalIgnoreEmpty` AND `.SetDontShow(wbTemplateActorDontShow)` -> `INpcGetter.TemplateActors` (see #7 in Section 4.3).

#### 4.3 Conditional `SetDontShow` & `SetGetCP` Callbacks (All 13 Verified with Exact Pascal Bodies)

| # | Record(s) & Subrecord | Callback & Exact Primary Source | Exact xEdit Condition | Mutagen `I*Getter` Property Path | C# Comparator Predicate |
| ---: | --- | --- | --- | --- | --- |
| 1 | `CELL.XCLW` (`Water Height`) | `wbCELLXCLWGetConflictPriority` (`wbDefinitionsFO4.pas:2076-2108, 5981`) | Reads `CELL.DATA` bit 0 (`IsInteriorCell`): if `(DATA & 1) = 1` -> `cpIgnore` (else `cpNormal`). | `ICellGetter.WaterHeight` (`Single?`) | Ignore if `cell.Flags.HasFlag(Cell.Flag.IsInteriorCell)`. |
| 2 | `CELL.XCLL` (`Lighting`) | `wbCellExteriorDontShow` (`wbDefinitionsCommon.pas:2126-2129`, `FO4:5971`) | `Result := (DATA & 1) = 0` (exterior cell -> `DontShow = True`). | `ICellGetter.Lighting` (`ICellLightingGetter?`) | Ignore if `!cell.Flags.HasFlag(Cell.Flag.IsInteriorCell)`. |
| 3 | `CELL.XCLC` (`Grid`) & `CELL.XCLR` (`Regions`) | `wbCellInteriorDontShow` (`wbDefinitionsCommon.pas:2121-2124, 8753`, `FO4:5986`) | `Result := (DATA & 1) <> 0` (interior cell -> `DontShow = True`). | `ICellGetter.Grid` (`ICellGridGetter?`), `ICellGetter.Regions` (`IReadOnlyList<...>`) | Ignore both if `cell.Flags.HasFlag(Cell.Flag.IsInteriorCell)`. |
| 4 | `IDLM.PNAM` (`Anim Archtype`) | `wbIdleMarkerPNAMDontShow` (`wbDefinitionsCommon.pas:2131-2134`, `FO4:7045`) | `Result := Assigned(RecordBySignature[QNAM])` (`PNAM` hidden when `QNAM` exists). | **MISSING IN MUTAGEN** (`IdleMarker.xml` omits `PNAM`!) | See Section 8 gap (Mutagen only exposes `QNAM` as `IIdleMarkerGetter.Unknown`). |
| 5 | `IDLM.QNAM` (`Flavor Anim`) | `wbIdleMarkerQNAMDontShow` (`wbDefinitionsCommon.pas:2136-2139`, `FO4:7048`) | `Result := Assigned(RecordBySignature[PNAM])` (`QNAM` hidden when `PNAM` exists). | `IIdleMarkerGetter.Unknown` (`IFormLinkNullableGetter<IKeywordGetter>`) | Cannot evaluate `PNAM` presence from Mutagen getter alone because `IdleMarker.xml` drops `PNAM`! |
| 6 | `MESG.TNAM` (`Display Time`) | `wbMESGTNAMDontShow` (`wbDefinitionsCommon.pas:2241-2250`, `FO4:8132`) + `wbMESGAfterLoad` (`Common:1053-1069`, `FO4:8141`) | `Result := (DNAM & 1) <> 0` (`Message Box` flag set -> `DontShow = True`, and `AfterLoad` deletes `TNAM`). | `IMessageGetter.DisplayTime` (`UInt32?`) | Ignore if `msg.Flags.HasFlag(Message.Flag.MessageBox)`. |
| 7 | `NPC_.TPLT` (`Template Actors` container + 12 slots) | `wbTemplateActorsDontShow` (`Common:2373-2382`, `FO4:10306`) & `wbTemplateActorDontShow` (`Common:2340-2371, 8600`) | Container hidden when `ACBS.TemplateFlags = 0`. Individual slot `i` (`0..11`: Traits, Stats, Factions, SpellList, AIData, AIPackages, ModelOrAnimation, BaseData, Inventory, Script, DefPackList, AttackData) hidden when `(TemplateFlags & (1 << i)) = 0`. | `INpcGetter.TemplateActors` (`INpcTemplateActorsGetter?`) | Ignore slot `i` unless `(npc.Configuration.TemplateFlags & (1 << i)) != 0`; ignore entire `TemplateActors` when `TemplateFlags == 0`. |
| 8 | `REGN` Data subrecords (`RDOT`, `RDWT`, `RDMP`, `RDGS`, `RDMO`/`RDSA`) | `wbREGNObjectsDontShow` (`Type <> 2`), `wbREGNWeatherDontShow` (`Type <> 3`), `wbREGNMapDontShow` (`Type <> 4`), `wbREGNGrassDontShow` (`Type <> 6`), `wbREGNSoundDontShow` (`Type <> 7`) (`Common:2305-2338, 9516`, `FO4:11837-11891`) | Each subrecord is hidden unless its parent `RDAT.Type` matches that category. | `IRegionGetter.{Objects, Weather, Map, Land, Grasses, Sounds}` (`Region.xml`) | **Naturally handled by Mutagen**: `Region.cs` dispatches each `RDAT` block into its strongly-typed property (`Objects`, `Weather`, `Map`, `Grasses`, `Sounds`). |
| 9 | `LCTN` `ACPR`/`LCPR`/`ACSR`/`LCSR` `Grid Y`/`Grid X` | `wbLCTNCellDontShow` (`Common:2270-2289`, `FO4:7986-7987, 7994-7995, 8023-8024, 8032-8033`) | `Result := WorldOrCell.LinksTo.Signature = 'CELL'` (Grid X/Y ignored when ref is inside an interior `CELL` rather than `WRLD`). | `ILocationCellUniqueGetter` / `ILocationCellStaticReferenceGetter` / `ILocationCellGetter` `.Grid` | Note: ALL 17 `LCTN` generated ref arrays are also `cpBenign` (Section 5); if comparing `LCTN` fields for `ctConflictBenign`, ignore `Grid` when `Location` resolves to a `CELL`. |
| 10 | `wbModelInfo` (`MODT`/`MO2T`..`MO5T`/`DMDT`/`NAM2`/`NAM5` on 22+ record types) | `wbModelInfoDontShow` (`Common:2252-2268, 9368`), `wbModelInfoGetCP` (`Common:2428-2445, 9369`), `wbModelInfoDecider` (`Common:6246-6269`) | Since `gcModelTextureFileHashList` is **FALSE** in `gmFO4` (`wbInterface.pas:6861-6862`): `FormVersion < 38` -> `DontShow = True` & `cpIgnore`; `38 <= FormVersion < 40` -> `cpNormal`; `FormVersion >= 40` -> `cpBenign`. | `ISimpleModelGetter.Data`, `IAmmunitionGetter.ModelInfo`, `IBodyPartGetter.TextureFilesHashes`, `IDebrisModelGetter.TextureFileHashes`, `IMaterialTypeGetter.ModelData`, `IProjectileGetter.TextureFilesHashes` | Ignore if `record.FormVersion < 38`; `cpNormal` if `38 <= FormVersion < 40`; `cpBenign` (preserves non-ITM on non-NAVM) if `FormVersion >= 40`. (In shipped FO4 plugins, `FormVersion` is almost universally `131`, i.e., `>= 40` -> `cpBenign`.) |
| 11 | `LAND.VNML` (`Vertex Normals`) | `wbLandNormalsGetCP` (`Common:2406-2426, 9097-9103`) | Returns `cpBenign` if master and override have equal `VHGT` (`VertexHeightMap`) (or both lack `VHGT`); upgrades to `cpNormal` if `VHGT` differs from master. | `ILandscapeGetter.VertexNormals` (`ILandscapeVertexNormalsGetter?`) | Always evaluate `VertexHeightMap` first: if `VHGT` differs, `LAND` is already non-ITM; if `VHGT` matches, `VertexNormals` is `cpBenign` (yields `ctConflictBenign`, preserved by QAC on non-`NAVM`). |
| 12 | `wbNVNM` `Edge Links` | `wbNAVMEdgeLinksGetCP` (`Common:2447-2453`, `FO4:4342-4345`) | `if SimpleRecords then cpNormal else cpIgnore`. | `INavmeshGeometryGetter.EdgeLinks` | Under QAC (`wbSimpleRecords = False`), always `cpIgnore`. |
| 13 | `WRLD` inherited parent subrecords (`DNAM`, `ICON`, `MNAM`, `NAM2`, `CNAM`, `LOD Data`) | `wbWorldAfterLoad` -> `wbWorldAfterSet` (`Common:1312-1343, 1681-1756`, `FO4:13114`) | When `WNAM` (`Parent.Worldspace`) is assigned: `PNAM` bit 0 (`UseLandData`) deletes `DNAM`; bit 1 (`UseLodData`) deletes LOD data; bit 2 (`UseMapData`) deletes `ICON` & `MNAM`; bit 3 (`UseWaterData`) deletes `NAM2`; bit 4 (`UseClimateData`) deletes `CNAM`. When bit is 0, xEdit ensures default subrecord exists. | `IWorldspaceGetter.{LandDefaults, MapImage, MapData, Water, Climate}` gated by `world.Parent?.Worldspace` & `world.Parent.Flags` | When `Parent != null && !Parent.Worldspace.IsNull`, ignore each subrecord whose corresponding `WorldspaceParent.Flag` bit (`0..4`) is set. |

#### 4.4 `PartialForm` (`0x4000`) Eligibility & `dfKeepInPartialForm` in `gmFO4`

1. **Eligible Record Types (5)**:
   - `CELL` (`wbDefinitionsFO4.pas:5893`), `DIAL` (`L6247`), `LCTN` (`L7979`), `QUST` (`L10623`), `WRLD` (`L13049`).
   - All 5 ALSO ignore bit 14 (`0x4000`, `Partial Form`) in `MajorRecordFlagsRaw` via `aFlagsToIgnore` (Section 4.5).
2. **FO4-Only Capability `gcPartialCellsFromGameMasterOnly` (`wbInterface.pas:6837-6838`, `wbImplementation.pas:18359-18371`)**:
   - Enabled in `gmFO4` (NOT `gmFO4VR`, NOT Skyrim SE).
   - `TwbMainRecord.GetCanBePartial` enforces: temporary exterior `CELL`s can NEVER be PartialForm; interior `CELL`s can ONLY be PartialForm when their originating master file is `Fallout4.esm` (`fsIsGameMaster`).
3. **`dfKeepInPartialForm` Fields in `gmFO4`** (retained even on a PartialForm override; all other subrecords on a PartialForm record are absent/deferred to master):
   - `EDID` on all 143 `wbEDID` records (`FO4:3626`), plus `GMST.EDID` (`L6873`) & `FLST.EDID` (`L7512`).
   - `QUST.VMAD` (`wbVMADFragmentedQUST`, `FO4:3958`).
   - `LCTN` delta/add-remove arrays: `ACPR`, `RCPR`, `ACUN`, `RCUN`, `ACSR`, `RCSR`, `ACEC`, `RCEC`, `ACID`, `ACEP` (`FO4:7989, 8000, 8007, 8017, 8026, 8038, 8049, 8071, 8074, 8090`).
   - `WRLD`: `CLSZ` (`Common:10020, 10034`), `NAM0`/`NAM9` (`wbWorldObjectBounds`, `Common:10285`), `OFST` (`Common:10295, 10309`).
4. **Mutagen 0.54.4 Gap**:
   - Only `Location.xml:3` (`LCTN`) and `Quest.xml:3` (`QUST`) declare `partialForm="true"` in Mutagen! `Cell.xml`, `DialogTopic.xml`, and `Worldspace.xml` do **NOT** declare `partialForm="true"` (`sec8_clean.txt:1-3`).
   - **Comparator rule**: Check `(record.MajorRecordFlagsRaw & 0x4000) != 0` directly for all 5 eligible signatures (`CELL`, `DIAL`, `LCTN`, `QUST`, `WRLD`). On a PartialForm override, only compare `dfKeepInPartialForm` subrecords (plus flags minus ignored bits) — absent non-`dfKeepInPartialForm` subrecords inherit from master and are NOT deletions!

#### 4.5 Record Header Flags (`aFlagsToIgnore`, `SetFlagHasDontShow`) & Subrecord `wbFlags(..., aUnknownIsUnused = True)` Masks

##### A. Record Header `MajorRecordFlagsRaw` Ignored Bits (`aFlagsToIgnore`, 10 Record Types)

*(Plus `wbRecordFlags` default: bit 18 `0x0004_0000` Compressed is ignored on records declaring `[18]`; note `TES4` is header-only.)*

| Record Sig | xEdit Source | Ignored Bit Indices | Ignored Bitmask (`~mask` to keep) | Notes |
| --- | --- | --- | --- | --- |
| `TACT` | `wbDefinitionsFO4.pas:5613` | `[17]` (`Radio Station`) | `0x0002_0000` | Bit 17 ignored |
| `ANIO` | `wbDefinitionsFO4.pas:5716` | `[9]` (`Unknown 9`) | `0x0000_0200` | Bit 9 ignored |
| `CELL` | `wbDefinitionsFO4.pas:5897` | `[14, 18]` (`Partial Form`, `Compressed`) | `0x0004_4000` | Bit 14 also has `wbFlagPartialFormDontShow` (`L5898`) |
| `DIAL` | `wbDefinitionsFO4.pas:6248` | `[14]` (`Partial Form`) | `0x0000_4000` | Bit 14 ignored |
| `NAVM` | `wbDefinitionsFO4.pas:7154` | `[18]` (`Compressed`) | `0x0004_0000` | Bit 18 ignored |
| `LCTN` | `wbDefinitionsFO4.pas:7980` | `[14]` (`Partial Form`) | `0x0000_4000` | Bit 14 ignored |
| `LAND` | `wbDefinitionsFO4.pas:9786` | `[18]` (`Compressed`) | `0x0004_0000` | Bit 18 ignored |
| `NPC_` | `wbDefinitionsFO4.pas:10229` | `[18]` (`Compressed`) | `0x0004_0000` | Bit 18 ignored |
| `QUST` | `wbDefinitionsFO4.pas:10624` | `[14]` (`Partial Form`) | `0x0000_4000` | Bit 14 ignored |
| `WRLD` | `wbDefinitionsFO4.pas:13050` | `[14]` (`Partial Form`) | `0x0000_4000` | Bit 14 ignored |

*(Primary-source verification of **bit 18 `Compressed` (`0x0004_0000`)** via `TES5Edit/Core/wbInterface.pas:9210-9230`: `wbFlagsList` automatically names ONLY bit 12 `'Ignored'` and bit 5 `'Deleted'`, NOT bit 18. Bit 18 is named (and explicitly ignored via `aFlagsToIgnore: [18]`) ONLY on records listed in the table above (`CELL`, `LAND`, `NAVM`, `NPC_`, etc.); on all other record types bit 18 is unnamed, triggering `TwbFlagsDef`'s two-path trap (skipped whenever either side has any named flag set, compared raw only when both sides have zero named flags). Per [Design surgical binary-patch writer and hybrid semantic ITM comparator](https://github.com/evildarkarchon/AutoQACNative/issues/13) and [ADR-0005](https://github.com/evildarkarchon/AutoQACNative/blob/main/docs/adr/0005-compiled-semantic-itm-comparator.md), AutoQACNative intentionally ignores `Compressed` (`0x0004_0000`) universally in its dedicated header-flag comparator rather than reproducing xEdit's zero-named-flag raw-64-bit quirk.)*

##### B. Conditional Record Header Flag Visibility (`SetFlagHasDontShow`, 5 + 1 Record Types)

- **`ACTI`, `CONT`, `MSTT`, `STAT`, `SCOL`** (`wbDefinitionsFO4.pas:5568-5570, 6120-6122, 7016-7018, 12001-12003, 12575-12577`; `wbDefinitionsCommon.pas:1996-2072`):
  - Bit 26 (`0x0400_0000`, `Navmesh - Filter`): hidden (`DontShow = True`) if bit 27 OR bit 30 is set (`wbFlagNavmeshFilterDontShow`).
  - Bit 27 (`0x0800_0000`, `Navmesh - Bounding Box`): hidden if bit 26 OR bit 30 is set (`wbFlagNavmeshBoundingBoxDontShow`).
  - Bit 30 (`0x4000_0000`, `Navmesh - Ground`): hidden if bit 26 OR bit 27 is set (`wbFlagNavmeshGroundDontShow`).
  - *(Note: if two of `{26, 27, 30}` are simultaneously set on one record, xEdit hides the conflicting bits; if both records have a single clean bit set, they compare normally.)*
- **`CELL`** (`wbDefinitionsFO4.pas:5898`; `wbDefinitionsCommon.pas:2074-2085`): bit 14 (`wbFlagPartialFormDontShow`), already unconditionally ignored via `aFlagsToIgnore = [14, 18]`.

##### C. Subrecord `wbFlags(..., aUnknownIsUnused := True)` Bitmasks (9 Definitions)

In `TES5Edit/Core/wbInterface.pas:19389-19399`, `TwbFlagsDef.ToSortKey` clears all bits in `flgUnusedMask` before comparing. A bit is added to `flgUnusedMask` ONLY if its name is literally `'Unused'` OR `aUnknownIsUnused = True` and the bit is unnamed (`''`). All 9 `aUnknownIsUnused := True` definitions active in `gmFO4`:

| # | Record(s) & Subrecord | xEdit Source | Live Bitmask (AND before compare) | Mutagen `I*Getter` Property |
| ---: | --- | --- | --- | --- |
| 1 | `ARMO`, `ARMA` `BOD2` (`wbBipedObjectFlags`) | `wbDefinitionsFO4.pas:3291` | `0xFFFF_FFFF` (all 32 bits named `30..61`) | `IBodyTemplateGetter.FirstPersonFlags` |
| 2 | `wbDODT` (`ALCH`, `AMMO`, `EXPL`, `IPCT`, `PROJ`, `TXST`, `WEAP` Decal) | `wbDefinitionsFO4.pas:3346` | `0x1F` (bits `0..4`) | `IDecalGetter.Flags` (`Decal.Flag`, 1 byte -> mask `& 0x1F`) |
| 3 | `RACE.VNAM` (`wbEquipType`) | `wbDefinitionsFO4.pas:3528, 11191` | `0x7FFF` (bits `0..14`) | `IRaceGetter.EquipmentFlags` (`UInt32` -> mask `& 0x7FFF`) |
| 4 | `IDLE.DATA\Flags` | `wbDefinitionsFO4.pas:9597` | `0x0F` (bits `0..3`) | `IIdleAnimationGetter.Flags` (`IdleAnimation.Flag`, 1 byte -> mask `& 0x0F`) |
| 5 | `TES4.HEDR\Flags` | `wbDefinitionsFO4.pas:12029` | `0x0010_0291` (bits `0, 4, 7, 9, 20`) | `IFallout4ModHeaderGetter.Flags` (header only) |
| 6 | `WRLD.PNAM` (`ParentFlags`) | `wbDefinitionsFO4.pas:13064` | `0x5F` (bits `0, 1, 2, 3, 4, 6`; bit 5 & `7..15` masked!) | `IWorldspaceParentGetter.Flags` (`UInt16` -> mask `& 0x5F`) |
| 7 | `WRLD.DATA` (`Flags`) | `wbDefinitionsFO4.pas:13093` | `0xFB` (bits `0, 1, 3, 4, 5, 6, 7`; bit 2 masked!) | `IWorldspaceGetter.Flags` (`Byte` -> mask `& 0xFB`) |
| 8 | `CELL.XCLC\Flags` & `LAND.DATA` (`wbLandFlags`) | `wbDefinitionsCommon.pas:8325`; `FO4:9787` | `0xFF` (bits `0..7`: Hide Quad 1–4, No Collision Quad 1–4) | `ICellGridGetter.Flags` (`UInt32` -> mask `& 0xFF`); `ILandscapeGetter.DATA` (`ByteArray` -> `u32 & 0xFF`) |
| 9 | `PACK.PKDT\Flags` (`wbPackageFlags`) | `wbDefinitionsCommon.pas:8401` | `0x28B6_37DD` (named FO4 bits only; bits `1, 5, 11, 14, 15, 16, 19, 22, 24, 25, 26, 28, 30, 31` masked!) | `IPackageGetter.Flags` (`UInt32` -> mask `& 0x28B6_37DD`) |

---

### B.5 `cpBenign`, `cpBenignIfAdded`, `cpOverride`, `cpTranslate`, `cpCritical`, `cpFormID`

#### 5.1 Crucial QAC ITM Distinction in `TES5Edit/Core/wbConflict.pas`

1. **`cpBenignIfAdded` DOES directly trigger QAC ITM removal** (`wbConflict.pas:579-590`): if the master lacks the subrecord and the override adds it, xEdit treats it as identical to master (`ctIdenticalToMaster`). If the master ALREADY has the subrecord and the override alters or deletes it, it is `cpNormal` (`ctConflictWins`, preserved).
2. **`cpBenign` does NOT trigger QAC ITM removal on non-`NAVM` records** (`wbConflict.pas:1728-1748`): a record whose ONLY differences are in `cpBenign` fields gets `ConflictAll = ctConflictBenign`, which QAC **PRESERVES** on every record type EXCEPT `NAVM`.
3. **CRITICAL FO4 SURPRISE — `NAVM` has ZERO `cpBenign` fields in `gmFO4`!**
   - Verified directly in `wbDefinitionsFO4.pas:7148-7174` and `wbNVNM` (`L4295-4374`):
     - `NAVM.MNAM` (`PreCut Map Entries`, `L7165`) is **`cpNormal`** (sorted `wbArrayS`).
     - `NAVM.NVNM\Edge Links` (`L4340-4347`) is **`cpIgnore`** (under `wbSimpleRecords = False`).
     - `NAVM.ONAM`, `PNAM`, `NNAM`, and all other `NVNM` subfields are **`cpNormal`**.
   - Consequently, in Fallout 4 QAC, `cpBenign` NEVER causes a differing field to be discarded as ITM on ANY record type — **all `cpBenign` fields must still be compared (NOT ignored!)** so that records differing only in `cpBenign` fields are preserved just as xEdit QAC preserves them (unless the caller specifically wants to classify `ctConflictBenign` separately from `ctConflictWins`).

#### 5.2 Complete `cpBenignIfAdded` Inventory (10 Placed Reference Types — ALL `XLRL`)

Every single `cpBenignIfAdded` in `gmFO4` is `XLRL` (`Location Reference`):

| Record Sig(s) | xEdit Source | Mutagen `I*Getter` Property Path | ITM Rule |
| --- | --- | --- | --- |
| `REFR` | `wbDefinitionsFO4.pas:11620` | `IPlacedObjectGetter.LocationReference` (`IFormLinkNullableGetter<ILocationRecordGetter>`) | **Ignore iff** `master.LocationReference.IsNull && !overrideRec.LocationReference.IsNull`. Compare normally if master has a non-null `LocationReference`. |
| `ACHR` | `wbDefinitionsFO4.pas:4516` | `IPlacedNpcGetter.LocationReference` (`IFormLinkNullableGetter<ILocationRecordGetter>`) | Same predicate as `REFR`. |
| `PARW`, `PBAR`, `PBEA`, `PCON`, `PFLA`, `PGRE`, `PHZD`, `PMIS` (8 via `ReferenceRecord`) | `wbDefinitionsFO4.pas:3193` | `IAPlacedTrapGetter.LocationReference` (`IFormLinkNullableGetter<ILocationRecordGetter>`) | Same predicate as `REFR`. |

#### 5.3 Complete `cpBenign` Inventory in `gmFO4`

*(Remember: these yield `ctConflictBenign` -> preserved by QAC, NOT ignored for ITM! Explicit subrecord counts are only exposed by Mutagen where noted.)*

1. **Object Bounds (`OBND`, 41 record types)**: `wbObjectBounds` (`wbDefinitionsCommon.pas:9410-9417`) -> `IObjectBoundedGetter.ObjectBounds` (`First`, `Second`).
2. **Model Texture/Material Info (`wbModelInfo`, 22+ record types, `FormVersion >= 40`)**: `MODT`/`MO2T`..`MO5T`/`DMDT`/`NAM2`/`NAM5` (`wbDefinitionsCommon.pas:9256-9343, 9369`). *(Ignore if `FormVersion < 38`; `cpNormal` if `38..39`.)*
3. **Armature/Armor Textured Model Bound Radius**: `wbTexturedModel` `Bound Radius` on `ARMA`, `ARMO` (`wbDefinitionsCommon.pas:9584`) -> `IFirstPersonModelGetter` / `Model` bound radius where present.
4. **Landscape Vertex Normals (`LAND.VNML`)**: `wbLandNormals` (`wbDefinitionsCommon.pas:2406-2426, 9097-9103`) -> `ILandscapeGetter.VertexNormals` (conditional: `cpBenign` iff `VHGT` matches master; `cpNormal` if `VHGT` differs).
5. **Worldspace Max Height (`WRLD.MHDT`)**: `wbWorldMaxHeight` (`wbDefinitionsCommon.pas:10197-10225`) -> `IWorldspaceGetter.MaxHeight`.
6. **Location (`LCTN`) Generated Reference Arrays (17 subrecords)**: `ACPR`, `LCPR`, `RCPR`, `ACUN`, `LCUN`, `RCUN`, `ACSR`, `LCSR`, `RCSR`, `ACEC`, `LCEC`, `RCEC`, `ACID`, `LCID`, `ACEP`, `LCEP` (`wbDefinitionsFO4.pas:7982-8103`) -> `ILocationGetter.{ActorCellPersistentRef, LocationCellPersistentRef, ...}` (`Location.xml`).
7. **Linked-List `Previous`/`Parent` Pointers & `DIAL` `INFO` Order**:
   - `INFO.PNAM` (`Previous INFO`, `FO4:9663`) -> `IDialogResponsesGetter.PreviousDialog`
   - `CPTH.ANAM` (`Parent`, `Previous`, `FO4:7871-7872`) -> `ICameraPathGetter.RelatedPaths`
   - `IDLE.ANAM` (`Parent`, `Previous`, `FO4:9589-9590`) -> `IIdleAnimationGetter.RelatedIdles`
   - `SMBN`/`SMQN`/`SMEN` `SNAM` (`Previous Node`, `FO4:8660, 8675, 8702`) -> `IAStoryManagerNodeGetter.PreviousNode`
   - `DIAL` `INOA` / `INOM` (`wbDefinitionsCommon.pas:8931, 8942`) -> `IDialogTopicGetter` (not exposed directly; child INFO ordering).
8. **`FLST.EDID`** (`wbDefinitionsFO4.pas:7512`): `cpBenign` AND plain case-insensitive `wbString` -> `IFormListGetter.EditorID`.
9. **Explicit Count Subrecords/Fields (20 definitions — almost all computed dynamically by Mutagen and NOT exposed as separate getter properties)**:
   - Computed/unexposed in Mutagen: `KSIZ` (`Common:8991`), `LLCT` (`FO4:3213`), `CITC` (`FO4:3214-3215`), `SPCT` (`FO4:3218`), `COCT` (`FO4:3250`), `MPPC` (`FO4:3069`), `QUST.VMAD.FragmentCount` (`FO4:3918`), `OBTE` (`FO4:5457`), `OBTS.{IncludeCount, PropertyCount}` (`FO4:5436-5437`), `OMOD.{IncludeCount, PropertyCount}` (`FO4:12448-12449`), `SMQN.QNAM` (`FO4:8690`), `SNDR.ITMC` (`FO4:9378`), `NPC_.PRKZ` (`FO4:10321`), `NPC_.CS2H` (`FO4:10370`), `INNR.VNAM` (`FO4:12285`), `LENS.LFSP` (`FO4:12346`), `TERM.BSIZ` (`FO4:12651`), `TERM.ISIZ` (`FO4:12663`), `IDLM`/`PACK` `IDLC` (`Common:8965-8970`), `ACHR.XWCN` (`FO4:4520`).
   - **EXPOSED as raw `<ByteArray>` in Mutagen (special case!)**:
     - `ICellGetter.XWCN` (`Cell.xml:40`, `FO4:5989` — `Velocity Count`, `cpBenign`, paired with `XWCU`)
     - `IPlacedObjectGetter.XWCN` (`PlacedObject.xml:39`, `FO4:11506` — `Velocity Count`, `cpBenign`, paired with `XWCU`).
     - *(Note: if `XWCU` matches, a stale `XWCN` byte mismatch is `cpBenign`, NOT `cpIgnore`; in practice CK keeps `XWCN == XWCU.Count`.)*

#### 5.4 `cpOverride`, `cpTranslate`, `cpCritical`, `cpFormID`

- **`cpOverride`**: `wbEDID` across 143 record types (`wbDefinitionsFO4.pas:3626`). For ITM detection, any difference in `EditorID` breaks ITM identically to `cpNormal`.
- **`cpTranslate`**: All localized text fields (`wbFULL`, `wbFULLReq`, `wbDESC`, `wbDESCReq`, `wbATTX`, and record-specific `wbLString`/`wbLStringKC` fields) PLUS 4 plain `wbString` fields (`PERK.EPFD` branch 6 `FO4:7618`, `QUST.NNAM` `FO4:10880`, `TES4.CNAM`/`SNAM` `FO4:12039-12040`). Behaves identically to `cpNormal` for ITM detection.
- **`cpCritical`**: Record Header `Signature` (`Common:8617`), `GMST.EDID` (`FO4:6873`), `wbModelInfo` invalid-version ERROR branch (`Common:9360`). Any difference breaks ITM.
- **`cpFormID`**: Record Header `FormID` (`Common:8620`). Note `GMST` and `DFOB` can match across plugins by `EditorID` even if FormID differs in xEdit's special master resolution, whereas standard records match by `FormKey`.

---

### B.6 String Casing, Trimming & Special String Exceptions

#### 6.1 xEdit String `ToSortKey` Semantics (`TES5Edit/Core/wbInterface.pas`)

| xEdit String Type | Primary Source | Casing in `ToSortKey` | Null-Termination & Trimming |
| --- | --- | --- | --- |
| `wbString` | `wbInterface.pas:20375, 20414` | **Case-INSENSITIVE** (`UpperCase`) | Strips trailing `#0` bytes (`ValueLength`). |
| `wbStringForward` | `wbInterface.pas:20405-20412` | **Case-INSENSITIVE** (`UpperCase`) | Stops at **FIRST `#0`** (`sdForward = True`), ignoring any garbage bytes after the first NUL! |
| `wbStringKC` | `wbInterface.pas:26583` | **Case-SENSITIVE** (preserves case) | Strips trailing `#0`. |
| `wbLString` (non-KC!) | `wbInterface.pas:25583` | **Case-INSENSITIVE** (inherits `TwbStringDef.ToSortKey` -> `UpperCase`) | Strips trailing `#0`. |
| `wbLStringKC` | `wbInterface.pas:26592` | **Case-SENSITIVE** (preserves case) | Strips trailing `#0`. |
| `wbLenString` | `wbInterface.pas:25454, 23851` | **Case-INSENSITIVE** (inherits `TwbValueDef.ToSortKey` -> `UpperCase`) | Length-prefixed (`u16` or `u32`). Used on all 23 `VMAD` strings (`FO4:3693-3995`) + `wbAlternateTexture` (`3D Name`, `Common:8510`). |
| `dfStringTrim` | `wbInterface.pas:20545-20551` | Applied **before** case behavior | `Result := Trim(Result); if Result = '' then Result := ' ';` (empty/whitespace-only normalizes to single space `' '`; note `""` == `"   "`). |
| `wbStringLC` / `wbStringScript` / `dfNoZeroTerminator` | — | **0 active usages in `gmFO4`** | Mechanically verified across `wbDefinitionsFO4.pas` and active `wbDefinitionsCommon.pas`. |

#### 6.2 Complete Exception Catalog Against ADR-0005 Defaults

ADR-0005 sets defaults by CLR type: `ITranslatedStringGetter` -> case-sensitive (`Ordinal`), plain `string` -> case-insensitive (`OrdinalIgnoreCase`), `EditorID` -> case-sensitive (`Ordinal`). Cross-referencing ALL **101** `ITranslatedStringGetter` properties and ALL **139** plain `string` properties in `Mutagen.Bethesda.Fallout4` yields the **exact, complete** set of exceptions below.

##### A. Plain `string` Properties That MUST Be CASE-SENSITIVE (1 Exception Beyond `EditorID`)

| Record Sig | xEdit Def & Source | Mutagen Property & CLR Type | Why / Critical Bug Note |
| --- | --- | --- | --- |
| `AACT` | `wbFULL` (`wbLStringKC`, `wbDefinitionsFO4.pas:3627, 5617`) | `IActionRecordGetter.Name` (`String?`, `ActionRecord.xml:9`) | **MUTAGEN SCHEMA BUG**: `ActionRecord.xml:9` omitted `translated="Normal"`! Exposed as plain `string?` instead of `ITranslatedStringGetter?`. MUST be compared **CASE-SENSITIVE** (`StringComparison.Ordinal`), and note Mutagen cannot read localized `.STRINGS` IDs for `AACT.FULL`. |
| All 143 `wbEDID` records | `wbEDID` (`wbStringKC`, `wbDefinitionsFO4.pas:3626`) | `IFallout4MajorRecordGetter.EditorID` (`String?`) | Case-sensitive **EXCEPT** `GMST` and `FLST` (see Table B below). |

*(All other **138** plain `string` properties — including `VMAD` `wbLenString`s, `IMasterReferenceGetter.FileName`, `STAT.MNAM` `IDistantLodGetter.Mesh`, `PERK.EPFD` `{6}` `IPerkEntryPointSelectTextGetter.Text`, and all `AssetLink`/path strings — are **CASE-INSENSITIVE**.)*

##### B. `EditorID` Properties That MUST Be CASE-INSENSITIVE (2 Exceptions)

| Record Sig | xEdit Def & Source | Mutagen Property | Comparator Rule |
| --- | --- | --- | --- |
| `GMST` | `wbString(EDID, 'Editor ID', 0, cpCritical, True)` (`wbDefinitionsFO4.pas:6873`) | `IGameSettingGetter.EditorID` | **CASE-INSENSITIVE** (`StringComparison.OrdinalIgnoreCase`). |
| `FLST` | `wbString(EDID, 'Editor ID', 0, cpBenign, True)` (`wbDefinitionsFO4.pas:7512`) | `IFormListGetter.EditorID` | **CASE-INSENSITIVE** (`StringComparison.OrdinalIgnoreCase`; also `cpBenign`). |

##### C. `ITranslatedStringGetter` Properties That MUST Be CASE-INSENSITIVE (12 Exceptions!)

All **11** non-KC `wbLString` fields in `gmFO4` PLUS **1** Mutagen schema bug (`QUST.NNAM`) break ADR-0005's default case-sensitive `ITranslatedStringGetter` rule:

| # | Record Sig | xEdit Subrecord & Def | xEdit Source | Mutagen `I*Getter` Property | Mutagen XML Source | Rule |
| ---: | --- | --- | --- | --- | --- | --- |
| 1 | `RACE` | `TTGP` `wbLString('Name')` | `wbDefinitionsFO4.pas:3035` | `ITintTemplateOptionGetter.Name` | `Race.xml:366` | **Case-INSENSITIVE** |
| 2 | `RACE` | `TTGP` `wbLString('Group Name')` | `wbDefinitionsFO4.pas:3055` | `ITintGroupGetter.Name` | `Race.xml:353` | **Case-INSENSITIVE** |
| 3 | `RACE` | `MPPN` `wbLString('Name')` | `wbDefinitionsFO4.pas:3073` | `IMorphPresetGetter.Name` | `Race.xml:396` | **Case-INSENSITIVE** |
| 4 | `RACE` | `FMRN` `wbLString('Name')` | `wbDefinitionsFO4.pas:3109` | `IFaceMorphGetter.Name` | `Race.xml:405` | **Case-INSENSITIVE** |
| 5 | `FACT` | `MNAM`/`FNAM` `wbLString('Male/Female Title')` | `wbDefinitionsFO4.pas:6710-6711` | `IRankGetter.Title` (`IGenderedItemGetter<ITranslatedStringGetter?>?`, both `.Male` & `.Female`) | `Faction.xml:60` | **Case-INSENSITIVE** |
| 6 | `GMST` | `DATA` `wbLString('Name')` | `wbDefinitionsFO4.pas:6875` | `IGameSettingStringGetter.Data` | `GameSetting.xml:19` | **Case-INSENSITIVE** |
| 7 | `PERK` | `EPF2` `wbLString('Button Label')` | `wbDefinitionsFO4.pas:7599` | `IAPerkEffectGetter.ButtonLabel` | `Perk.xml:58` | **Case-INSENSITIVE** |
| 8 | `PERK` | `EPFD` `{7}` `wbLString('Text')` | `wbDefinitionsFO4.pas:7619` | `IPerkEntryPointSetTextGetter.Text` | `Perk.xml:132` | **Case-INSENSITIVE** |
| 9 | `BPTD` | `BPTN` `wbLString('Part Name')` | `wbDefinitionsFO4.pas:7635` | `IBodyPartGetter.Name` | `BodyPartData.xml:11` | **Case-INSENSITIVE** |
| 10 | `AVIF` | `ANAM` `wbLString('Abbreviation')` | `wbDefinitionsFO4.pas:7767` | `IActorValueInformationGetter.Abbreviation` | `ActorValueInformation.xml:7` | **Case-INSENSITIVE** |
| 11 | `REGN` | `RDMP` `wbLString('Map Name')` | `wbDefinitionsFO4.pas:11841` | `IRegionMapGetter.Name` | `Region.xml:52` | **Case-INSENSITIVE** |
| 12 | `QUST` | `NNAM` **`wbString`** `('Description', 0, cpTranslate, False)` | `wbDefinitionsFO4.pas:10880` | `IQuestGetter.Description` (`ITranslatedStringGetter?`) | `Quest.xml:28` | **MUTAGEN SCHEMA BUG**: marked `translated="Normal"` despite xEdit plain `wbString`! MUST be **Case-INSENSITIVE** (and note Mutagen mis-reads localized plugins for `QUST.NNAM`). |

*(All remaining **89** of the 101 `ITranslatedStringGetter` properties map to `wbLStringKC` -> **CASE-SENSITIVE**.)*

##### D. `dfStringTrim` Fields (3 Total — All `wbLStringKC`, Case-Sensitive AFTER Trim)

| # | Record Sig | xEdit Subrecord & Source | Mutagen `I*Getter` Property | Normalization |
| ---: | --- | --- | --- | --- |
| 1 | `DIAL` | `FULL` (`wbFULL.IncludeFlagOnValue(dfStringTrim)`, `wbDefinitionsFO4.pas:6250`) | `IDialogTopicGetter.Name` (`DialogTopic.xml:5`) | Trim leading/trailing ASCII whitespace (`<= 0x20`, Delphi `SysUtils.Trim`); if empty -> `" "`; compare **case-SENSITIVE**. |
| 2 | `INFO` | `NAM1` (`wbLStringKC(NAM1, ...).IncludeFlagOnValue(dfStringTrim)`, `wbDefinitionsFO4.pas:9678-9679`) | `IDialogResponseGetter.Text` (`DialogResponses.xml:52`) | Same trim-then-Ordinal rule. |
| 3 | `INFO` | `RNAM` (`wbLStringKC(RNAM, ...).IncludeFlagOnValue(dfStringTrim)`, `wbDefinitionsFO4.pas:9692`) | `IDialogResponsesGetter.Prompt` (`DialogResponses.xml:14`) | Same trim-then-Ordinal rule. |

##### E. `wbStringForward` Verification & Missing `FLOR.RNAM`

- **`wbStringForward` (2 sites in `gmFO4`)**:
  1. `STAT.MNAM` (`Level 0..3`, 260 bytes each, `wbDefinitionsFO4.pas:12021-12024`) -> `IStaticGetter.DistantLod` (`IDistantLodGetter.Mesh`). Verified in `Mutagen.Bethesda.Fallout4/Records/Major Records/Static.cs:99-103` & `Mutagen.Bethesda.Core/Plugins/Binary/Streams/BinaryStringUtility.cs:28-36`: `ProcessNullTermination` **already slices at the first `\0` byte**, matching `wbStringForward` exactly!
  2. `TES4.MAST` (`wbDefinitionsFO4.pas:12042`) -> `IMasterReferenceGetter.Master` (`ModKey`, null-terminated on first `#0`).
- **Missing string subrecord**: `FLOR.RNAM` (`wbLStringKC(RNAM, 'Activate Text Override')`, `wbDefinitionsFO4.pas:12116`) is **MISSING** from `Flora.xml` (only `ATTX` is modeled at `Flora.xml:16`; see Section 8).


---

### B.7 Custom `ctToSortKey` Callbacks, `AddOverlay`, `wbDiv`/`wbDivF`, `SetAfterLoad`, & `SetOptionalFrom` (`esOptionalAndMissing`)

#### 7.1 `ctToSortKey` Callbacks & `AddOverlay` Hooks (29 Callbacks + 1 Overlay Audited)

Out of **29** `ctToSortKey` handlers across `wbDefinitionsFO4.pas` and `wbDefinitionsCommon.pas` plus **1** `.AddOverlay` callback, **8** produce non-trivial semantic sort-key transformations; the remaining **21** emit canonical fixed-width hex/int/enum strings equivalent to direct primitive comparison.

##### A. Semantic-Altering Callbacks Requiring Explicit Comparator Rules (8)

| # | Record(s) & Subrecord | Callback & Primary Source | Exact Pascal Behavior in `ctToSortKey` | Mutagen `I*Getter` Property & Comparator Strategy |
| ---: | --- | --- | --- | --- |
| 1 | All `wbConditions` owners (`QUST`, `SCEN`, `PACK`, `INFO`) | **`wbConditionQuestOverlay`** (`wbDefinitionsFO4.pas:1007-1042, 5109`, `.AddOverlay` on `CTDA` `ptQuest` `{43}`) | When `aInt = 0` (`FormKey.Null`) and `aType in [ctCheck, ctLinksTo, ctToSortKey, ctToStr, ctToSummary]`: resolves owning Quest FormID (`QUST` self; `SCEN.PNAM`; `PACK.QNAM`; `INFO`'s parent `DIAL.QNAM`) and overlays `aInt` with that Quest's FormID! | On `IConditionDataGetter` Quest parameter links (all `*ConditionData` with `IFormLinkGetter<IQuestGetter>` params and `IFunctionConditionDataGetter` for `ptQuest` functions): if `FormKey.IsNull` and parent record is `QUST` (self), `SCEN` (`scene.Quest`), `PACK` (`package.OwnerQuest`), or `INFO` (parent `DIAL.Quest`), substitute that owning `Quest` `FormKey` before comparing! |
| 2 | `ACTI`, `FURN`, `NAVM`, `STAT` (`NVNM\Triangles`) | **`wbEdgeToStr`** (`wbDefinitionsCommon.pas:3708-3808`; `FO4:4328-4330`) | For triangle edge `e` (`0`=0-1, `1`=1-2, `2`=2-0): checks `Triangle.Flags` bit `e` (`1 << e`). If set (external edge link), indexes `NVNM.EdgeLinks[edgeVal]` and emits `(EdgeLink.Navmesh.FormKey, EdgeLink.Triangle)` as `SortKey`; if clear (internal edge), emits `(OwnNavmeshFormKey, edgeVal)`. | `INavmeshGeometryGetter.Triangles[i].{EdgeLink_0_1, EdgeLink_1_2, EdgeLink_2_0}` + `Triangles[i].Flags`: dereference `EdgeLinks[val]` when `(Flags & (1 << e)) != 0` and compare `(Navmesh.FormKey, Triangle)`; otherwise compare `(ownFormKey, val)`. (This is why `EdgeLinks` array itself is `cpIgnore` under QAC!) |
| 3 | `ACTI`, `FURN`, `NAVM`, `STAT` (`NVNM\Triangles`) | **`wbVertexToStr`** (`wbDefinitionsCommon.pas:4490-4563`; `FO4:4325-4327`) | Looks up `NVNM.Vertices[aInt]` and emits the vertex's XYZ `SortKey` instead of the raw vertex index! | `INavmeshGeometryGetter.Triangles[i].Vertices`: Mutagen stores `P3Int16` (signed — cast each component via `(ushort)`!) indexing `INavmeshGeometryGetter.Vertices` (`P3Float`). Compare resolved `(X, Y, Z)` vertex coordinates rather than raw index, so re-indexed identical triangles compare equal! |
| 4 | `PACK.PSDT\Month` | **`wbPackagePSDTMonthValueToStr`** (`wbDefinitionsCommon.pas:4609-4626`; `FO4:10495-10498`) | `if FormVersion >= 122 then aInt := Pred(aInt);` before emitting `IntToHex(aInt, 16)` in `ctToSortKey`! (So `FormVersion < 122` month `m` equals `FormVersion >= 122` month `m + 1`.) | `IPackageGetter.ScheduleMonth` (`SByte`): normalize to `record.FormVersion >= 122 ? (sbyte)(val - 1) : val` before comparing! |
| 5 | `CLMT.TNAM` (`Sunrise/Sunset Begin/End`) | **`wbClmtTime`** (`wbDefinitionsCommon.pas:3546-3556`; `FO4:6061`) | `while aInt > 143 do aInt := aInt - 143;` before `ctToSortKey` (`IntToHex(aInt, 2)`). | `IClimateGetter.{SunriseBegin, SunriseEnd, SunsetBegin, SunsetEnd}` (`TimeOnly`): **MUTAGEN BUG** (`Climate.cs:36-55`) maps raw byte `144` to `00:00` (whereas xEdit maps `144 -> 144 - 143 = 1 = 00:10`) and throws `ArgumentOutOfRangeException` for `> 144`. Compare raw byte modulo-143 fold (`while b > 143 b -= 143`) when reading overlay bytes, or guard `TimeOnly`! |
| 6 | `CTDA` `ptString` `{4}` | **`wbConditionStringToStr`** (`wbDefinitionsCommon.pas:3596-3615`; `FO4:5066`) | Returns `'0'` in `ctToSortKey` (and field is `cpIgnore`). | `IFunctionConditionDataGetter.{ParameterOneNumber, ParameterTwoNumber}` when param type is `ptString`: ignore raw `u32` (compare `CIS1`/`CIS2` string instead). |
| 7 | `LAND.VTXT` (`Position`) | **`wbVTXTPosition`** (`wbDefinitionsCommon.pas:4580-4598, 9079`) | Emits `Hex(pos div 17, 2) + Hex(pos mod 17, 2)`. Monotone bijection with `u16 pos` for valid `0..288`. | `IAlphaLayerGetter.AlphaLayerData` (`ReadOnlyMemorySlice<Byte>?`): parse 8-byte entries (`u16 Position`, `wbUnused(2)`, `f32 Opacity`), ignore the 2 unused bytes, and sort by `Position` (`wbArrayS`, Section 1 #104 & Section 8.4). |
| 8 | `wbModelInfo` hashes | **`wbFileHashCallback` / `wbFolderHashCallback`** (`wbDefinitionsCommon.pas:3825-3869`) | Emits lowercase hex/path hash for `wbModelInfo` (`MODT`/`NAM2`/`NAM5`). | Already `cpBenign` for `FormVersion >= 40` and `cpIgnore` for `FormVersion < 38` (Section 4.3 #10). |

##### B. Verified No-Op / Pure-Primitive `ctToSortKey` & Display-Only `SetToStr` Callbacks (21)

Every other callback with `ctToSortKey` or `SetToStr` in `gmFO4` was verified by reading its Pascal implementation and adds **NO** extra semantic equivalence beyond primitive value comparison:
- **Raw `IntToHex`/`ToString` `ctToSortKey`**: `wbConditionFunctionToStr` (`FO4:784`), `ConditionEventToStr` (`FO4:881`), `wbConditionQuestStageToStr` (`FO4:938`), `wbPerkDATAQuestStageToStr` (`FO4:1080`), `wbCLFMColorToStr` (`FO4:1504` — all 4 bytes live!), `ObjectModPropertyToStr` (`FO4:2317, 2324`), `wbIntToHexStr` (`FO4:2552`), `GetCached` ×3 (`FO4:2602, 2750, 2869` — `OMOD`/`PKIN`/navmesh cache), `wbAliasToStr` (`Common:3403`), `wbClmtMoonsPhaseLength` (`Common:3523`), `wbConditionAliasToStr` (`Common:3590`), `wbConditionTypeToStr` (`Common:3673`), `wbHideFFFF` (`Common:3874`), `wbPackageLocationAliasToStr` (`Common:4328`), `wbQuestAliasToStr` (`Common:4359`), `wbQuestExternalAliasToStr` (`Common:4378`), `wbREFRNavmeshTriangleToStr` (`Common:4394`), `wbScaledInt4ToStr` (`Common:4440`), `wbSceneAliasToStr` (`Common:4464`), `wbScriptObjectAliasToStr` (`Common:4485`).
- **Display-only `SetToStr` (`aType <> ctToSortKey`)**: `wbREFRRadiusToStr` (`Common:5469-5519`), `wbPERKRankIntToStr` (`Common:4333-4342`), `wbPERKRankToStr` (`Common:5139-5163`), `wbCombinedMeshIDToStr` (`FO4:2451-2473`), `wbTimeStampToString` (`wbInterface.pas:28981`, used on `CELL.VISI`/`PCMB`), `wbRGBAToStr`, `wbVec3ToStr`, `wbConditionOwnerToStr`, `wbConditionToStr`, `wbObjectPropertyToStr`, `wbCELLRegionToStr`, `wbDIALQuestToStr`, `wbNPCPackageToStr`, `wbQUSTEventToStr`, `wbQUSTAliasToStr`, `wbREFRPersistLocToStr`, `wbREFRTeleportToStr`, `wbFactionRelationToStr`, `wbLANDTextureToStr`, `wbToStringFromLinksToMainRecordName`, `wbShortXYtoStr`, `wbOBTEAddonIndexToStr`.

#### 7.2 `wbDiv` & `wbDivF` Formatters (11 Active; `wbMul` = 0)

In `TES5Edit/Core/wbInterface.pas:75, 6076-6082, 23348-23414`, `TwbDivDef.ToSortKey` and `TwbDivFDef.ToSortKey` round `raw / divisor` to `ddPrecision` decimal places (default `wbFloatDigits = 6`), then convert back. **2** of the 11 active `gmFO4` usages have precision `2` that is **LOSSY** (multiple distinct raw integer values produce identical `SortKey`s); the other **9** are **bijective** (exact 1:1 with the raw integer):

| # | Record & Field | xEdit Def & Source | Mutagen Property & Conversion | Bijective or Lossy? | Comparator Rule |
| ---: | --- | --- | --- | --- | --- |
| 1 | `INFO.ENAM\Reset Hours` | `itU16`, `wbDivF(2730.625, 2)` (`FO4:9660`) | `IDialogResponseFlagsGetter.ResetHours` (`Single`, `raw / 65535f * 24f` — `DialogResponses.cs:62`) | **LOSSY** (2 decimals! `65535` steps collapse into `2401` values) | Compare `MathF.Round(val, 2, MidpointRounding.ToEven)` (or exact xEdit `Round(val, 2)`). |
| 2 | `NPC_.ACBS\Level Mult` | `itU16`, `wbDiv(1000, 2)` + `wbACBSLevelMultAfterLoad` (`FO4:10273-10274`) | `IPcLevelMultGetter.LevelMult` (`Single`, `raw / 1000f` — `PcLevelMult.cs:13`) | **LOSSY** (2 decimals + `[0.10, 10.00]` clamp!) | Clamp `[0.10f, 10.00f]` AND round to 2 decimal places (`MathF.Round(Math.Clamp(val, 0.10f, 10.00f), 2, MidpointRounding.ToEven)`). |
| 3 | `ASPC.WNAM` | `itU16`, `wbDiv(100)` (`FO4:7000`) | `IAcousticSpaceGetter.WeatherAttenuation` (`Single`, `raw / 100f`) | Bijective (2 decimals exact in precision 6) | Compare directly (or raw `u16`). |
| 4 | `MUSC.PNAM\Ducking` | `itU16`, `wbDiv(100)` (`FO4:8616`) | `IMusicTypeGetter.DuckingDecibel` (`Single`, `raw / 100f`) | Bijective | Compare directly. |
| 5 | `SNDR.BNAM\Static Attenuation` | `itU16`, `wbDiv(100)` (`FO4:9373`) | `ISoundDescriptorGetter.StaticAttenuation` (`Single`, `raw / 100f`) | Bijective | Compare directly. |
| 6 | `SNCT.VNAM` | `itU16`, `wbDiv(65535)` (`FO4:9420`) | `ISoundCategoryGetter.StaticVolumeMultiplier` (`Single`, `raw / 65535f`) | Bijective (`1/65535 ≈ 1.5e-5 > 1e-6`, injective at 6 decimals) | Compare directly. |
| 7 | `SNCT.UNAM` | `itU16`, `wbDiv(65535)` (`FO4:9421`) | `ISoundCategoryGetter.DefaultMenuValue` (`Single`, `raw / 65535f`) | Bijective | Compare directly. |
| 8 | `SOPM.VNAM` | `itS16`, `wbDiv(100)` (`FO4:9446`) | `ISoundOutputModelGetter.StaticAttenuation` (`UInt16?`, `SoundOutputModel.xml:7`) | Bijective (**Note**: Mutagen uses `UInt16` instead of `Int16` — bit-identical for equality) | Compare directly. |
| 9 | `REVB.DATA\Decay HF Ratio` | `itU8`, `wbDiv(100)` (`FO4:9539`) | `IReverbParametersGetter.DecayHfRatio` (`Single`, `raw / 100f`) | Bijective | Compare directly. |
| 10 | `NPC_.TEND\Value` | `itU8`, `wbDiv(100)` (`FO4:10393`) | `INpcTintGetter.Value` (`Single`, `raw / 100f`) | Bijective | Compare directly. |
| 11 | `PACK.PSDT\Duration` | `itU32`, `wbDiv(60, 4)` (`FO4:10506`) | `IPackageGetter.ScheduleDurationInMinutes` (`Int32`, raw minutes!) | Bijective (`1/60 ≈ 0.01667`, injective at 4 decimals) | Compare raw `Int32` directly. |

#### 7.3 Active `SetAfterLoad` Hooks in `gmFO4` (14 Sites -> 12 Distinct Active Normalizations + 2 Verified No-Ops)

xEdit executes `SetAfterLoad` hooks immediately upon loading records, **before** conflict comparison runs. A Mutagen-based comparator MUST replicate every active normalization below to match xEdit ITM decisions:

| # | Record(s) | Callback & Primary Source | Exact Pascal Normalization | Mutagen Property & Comparator Action |
| ---: | --- | --- | --- | --- |
| 1 | `NPC_` | **`wbNPCAfterLoad` -> `wbCheckMorphKeyOrder`** (`wbDefinitionsFO4.pas:1943-2020, 10426`) | Compares override `MSDK` (`MorphKeys`) against master `MSDK`. When `override.Count >= master.Count` and every master key exists in override, reorders override's `MSDK` + `MSDV` arrays in lockstep to match master's key order! | `INpcGetter.Morphs` (`IReadOnlyList<IMorphGetter>`): when `override.Morphs.Count == master.Morphs.Count` and both have the exact same multiset of `Key` (`UInt32`) values, compare as an unordered `(Key -> Value)` map (i.e., sort both by `Key` before comparing)! |
| 2 | `REFR` (NOT `ACHR`!) | **`wbREFRAfterLoad`** (`wbDefinitionsFO4.pas:2022-2039, 11805`) | If `XLOC.Level = 0`, rewrites `XLOC.Level := 1` (`Novice 1`). | `IPlacedObjectGetter.Lock?.Level`: normalize `LockLevel.Unlocked` (`0`) -> `LockLevel.Novice` (`1`) on `REFR` only (NOT `ACHR`!). |
| 3 | `LVLN`, `LVLI` | **`wbLLEAfterLoad`** (`wbDefinitionsFO4.pas:2201-2236, 9944, 9968`) | If `FormVersion < 69`, zeroes `LVLO.ChanceNone` on every leveled list entry (`LVLO`). | `ILeveledNpcEntryDataGetter.ChanceNone`, `ILeveledItemEntryDataGetter.ChanceNone`: treat as `0` when owning record has `FormVersion < 69`. |
| 4 | `SCEN` | **`wbSCENBehaviorEnumAfterLoad`** (`wbDefinitionsFO4.pas:2987-2995, 9054, 9056`) | On `SCEN.VNAM` (`Actor Behavior Settings`), clamps `Player Dialogue` (`u32` at offset `+8`) and `Observe Combat` (`u32` at offset `+12`) `> 3` down to `3`. | `ISceneGetter.VNAM` (`ReadOnlyMemorySlice<Byte>?` — raw `ByteArray`!): parse 16+ byte buffer; clamp `u32` at `+8` and `+12` via `Math.Min(v, 3u)` before comparing! |
| 5 | `NPC_` | **`wbACBSLevelMultAfterLoad`** (`wbDefinitionsCommon.pas:897-910`; `FO4:10274`) | Clamps raw `u16 Level Mult` to `[100, 10000]` (`[0.10, 10.00]`). | `IPcLevelMultGetter.LevelMult`: clamp `[0.10f, 10.00f]` (combined with 2-decimal `wbDiv(1000, 2)` rounding in Section 7.2). |
| 6 | `PACK` | **`wbPACKDateAfterLoad`** (`wbDefinitionsCommon.pas:1109-1138`; `FO4:10501`) | Clamps `PSDT.Date` to `[0, maxDayForMonth]` (28 for Feb, 30 for Apr/Jun/Sep/Nov, 31 otherwise, accounting for `FormVersion < 122` month shift). | `IPackageGetter.ScheduleDate`: clamp to `[0, maxDayForNormalizedMonth]` before comparing. |
| 7 | `PACK` | **`wbPACKDataBoolAfterLoad`** (`wbDefinitionsCommon.pas:1140-1151`; `FO4:10526`) | Clamps bool byte `> 1` -> `1`. | `IPackageDataBoolGetter.Data` (`Boolean`): Mutagen `bool` already normalizes non-zero to `true`. |
| 8 | `PERK` | **`wbPERKNumRanksAfterLoad`** (`wbDefinitionsCommon.pas:1153-1165`; `FO4:7533`) | If `PERK.DATA.NumRanks = 0`, rewrites to `1`. | `IPerkGetter.NumRanks` (`Byte`): normalize `0 -> 1` before comparing. |
| 9 | `MESG` | **`wbMESGAfterLoad`** (`wbDefinitionsCommon.pas:1053-1069`; `FO4:8141`) | Deletes `TNAM` (`Display Time`) when `(DNAM & 1) <> 0` (`Message Box`). | `IMessageGetter.DisplayTime`: ignore when `Flags.HasFlag(Message.Flag.MessageBox)` (same as Section 4.3 #6). |
| 10 | `DOBJ` | **`wbDOBJObjectsAfterLoad`** (`wbDefinitionsCommon.pas:925-948`; `FO4:8562`) | Deletes `DOBJ.DNAM` entries with `Use = 0`. | `IDefaultObjectManagerGetter.Objects`: filter out entries with `Use == 0` (also `cpNormalIgnoreEmpty`, Section 4.2). |
| 11 | `NAVI` | **`wbNAVINavmeshInfosAfterLoad`** (`wbDefinitionsCommon.pas:1071-1107`; `FO4:7253`) | Removes `NVMI` entries whose `Navmesh` FormID does not resolve to an existing `NAVM` record in the load order. | `INavigationMeshInfoMapGetter.MapInfos`: filter out entries whose `NavMesh` fails `LinkCache.TryResolve<INavigationMeshGetter>(...)`. |
| 12 | `REGN` | **`wbRPLDAfterLoad`** (`wbDefinitionsCommon.pas:1225-1255, 9492`) | On `REGN.RPLD` (`Region Point List Data`), if `Points.Count >= 2` and `(first.X > last.X || (first.X == last.X && first.Y > last.Y))`, reverses the point array in place! | `IRegionAreaGetter.RegionPointListData` (`IReadOnlyList<P2Float>?`): canonicalize direction by reversing when `first.X > last.X || (first.X == last.X && first.Y > last.Y)` before comparing! |
| 13 | `WRLD` | **`wbWorldAfterLoad` -> `wbWorldAfterSet`** (`wbDefinitionsCommon.pas:1312-1343, 1681-1756`; `FO4:13114`) | Strips inherited parent subrecords (`DNAM`, LOD, `ICON`/`MNAM`, `NAM2`, `CNAM`) when `WNAM` + corresponding `PNAM` bit is set; populates defaults when bit is 0. | `IWorldspaceGetter`: honor `Parent.Flags` gating (Section 4.3 #13). |
| 14 | `WRLD` | **`wbLargeRefsRNAMAfterLoad` / `wbLargeRefsAfterLoad`** (`wbDefinitionsCommon.pas:950-1051, 10094-10096`) | Operates on `WRLD.RNAM`. | No comparator work needed — `WRLD.RNAM` (`LargeReferences`) is unconditionally `cpIgnore` + `wbNeverShow`! |

- **Verified NO-OP / Unattached `AfterLoad` Functions in `wbDefinitionsFO4.pas` (DO NOT IMPLEMENT)**:
  - `wbARMOAfterLoad` (`FO4:5779`) & `wbARMAAfterLoad` (`FO4:5825`) -> call `wbReplaceBODTwithBOD2` (`FO4:1901`), whose very first line is `Exit;` (dead code).
  - `wbEFITAfterLoad` (`FO4:2168-2199, 5057`) -> attempts to write `'Actor Value'` on `wbEFIT`, which has no such member in FO4 (no-op).
  - `wbWEAPAfterLoad` (`FO4:2041`) & `wbCELLAfterLoad` (`FO4:2126`) -> defined in source, NEVER attached via `.SetAfterLoad(...)`.

#### 7.4 `SetOptionalFrom` (`esOptionalAndMissing`, All 44 Active Structs in `gmFO4`)

In `TES5Edit/Core/wbConflict.pas:525-545`, trailing fields at index `>= k` in any struct calling `.SetOptionalFrom(k)` are marked `esOptionalAndMissing` when the on-disk subrecord ends early, and compare **equal to explicit zero values** (`0`, `0.0f`, `FormKey.Null`, `false`, empty). In Mutagen, these correspond directly to `<Break />` (`*DataTypeState` / `*Versioning` flags).

- **Universal Comparator Rule**:
  1. **Ignore** all 52 Mutagen `*DataTypeState` / `*Versioning` / `Break*` structural flags (Section 3.3 Category C).
  2. When comparing a struct with `<Break />`, Mutagen automatically populates omitted trailing fields with their C# `default` (`0`, `0.0f`, `FormKey.Null`, `false`), which **automatically matches xEdit's `esOptionalAndMissing` all-zero equivalence**!
  3. **Verify zero-default exceptions**: only watch for `<Break />` fields where Mutagen uses a non-zero C# default (check `VersioningBreaks` in `IMGS`, `LGTM`, `WATR`, `FACT`) or nullable wrapper vs non-nullable zero struct (`wbAmbientColors` on `CELL.XCLL`/`LGTM.DATA`, `wbCellGrid` `CELL.XCLC`, `LVLO` `ChanceNone`).
- **Complete 44 `SetOptionalFrom` Sites Verified in `gmFO4`**:
  - `wbDefinitionsFO4.pas`: `APlacedTrap.XPWR` (`L3157`, from 1), `APlacedTrap.XLKR` (`L3163`, from 1), `VMAD` fragmented `INFO`/`PACK`/`PERK`/`QUST`/`SCEN` (`L3854, 3884, 3909, 3956, 4006`, from 3), `wbPLDT` (`PACK`, `L4134`, from 3), `wbPLVD` (`FACT`, `L4157`, from 3), `ACHR.XLOC` (`L4457`, from 4), `ACHR.XPWR` (`L4470`, from 1), `ACHR.XLKR` (`L4493`, from 1), `wbSNAMMarkerParams` (`FURN`/`TERM`, `L5268`, from 4), `ACTI.RADR` (`L5602`, from 4), `AMMO.DATA` (`L5695`, from 1), `CELL.XCLL` (`L5970`, from 11), `SPGD.DATA` (`L6094`, from 10), `CSTY.CSME` (`L6200`, from 9), `CSTY.CSLR` (`L6222`, from 3), `ENCH.ENIT` (`L6683`, from 8), `FACT.DATA` (`L6745`, from 1), `FACT.CRVA` (`L6764`, from 7), `FURN.WBDT` (`L6835`, from 1), `EXPL.DATA` (`L7321`, from 13), `IMGS.DNAM` (`L7398`, from 5), `CAMS.DATA` (`L7862`, from 9), `LGTM.DATA` (`L8596`, from 15), `LIGH.DATA` (`L9872`, from 10), `COBJ.INTV` (`L10220`, from 1), `NPC_.TEND` (`L10396`, from 1), `RACE.PHWT` (`wbPhonemeTargets`, `L10903`, from 1), `REFR.XLOC` (`L11468`, from 4), `REFR.XPWR` (`L11480`, from 1), `REFR.XBSD` (`L11537`, from 3), `REFR.XLIG` (`L11609`, from 4), `REFR.XLKR` (`L11634`, from 1), `SOUN.REPT` (`L11906`, from 2), `STAT.DNAM` (`L12017`, from 2), `TRNS.DATA` (`L12721`, from 2), `WATR.DNAM` (`L12804`, from 4).
  - `wbDefinitionsCommon.pas`: `wbAmbientColors` ×2 (`L6978, 7000`, from 1), `wbCellGrid` (`CELL.XCLC`, `L8747`, from 2), `wbLeveledListEntry` (`LVLO`, `L9131`, from 3).

---

### B.8 Gaps, Mutagen 0.54.4 Bugs, Unparsed `<ByteArray>` Audit & Comparator Special-Handling Catalog

#### 8.1 Missing Whole Records & Empty Stub Records in `Mutagen.Bethesda.Fallout4`

| Record Sig | xEdit `gmFO4` Def | Mutagen 0.54.4 Status | Comparator Handling |
| --- | --- | --- | --- |
| `EYES` | `wbDefinitionsFO4.pas:6691` (Eyes) | **WHOLE RECORD MISSING** from `Mutagen.Bethesda.Fallout4` | Cannot load via typed Mutagen `IFallout4ModGetter`; raw binary fallback required if encountered in plugin. |
| `LVSP` | `wbDefinitionsFO4.pas:9970` (Leveled Spell) | **WHOLE RECORD MISSING** from `Mutagen.Bethesda.Fallout4` | Raw binary fallback required if encountered. |
| `PLYR` | `wbDefinitionsFO4.pas:10588` (Player) | **WHOLE RECORD MISSING** from `Mutagen.Bethesda.Fallout4` | Raw binary fallback required if encountered. |
| `DUAL` | `wbDefinitionsFO4.pas:9452` (`OBND`, `DATA`) | **EMPTY STUB** (`DualCastData.xml:1-6` has ZERO `<Fields>`!) | **CRITICAL**: Typed Mutagen comparison sees ALL `DUAL` overrides as empty -> false ITMs! Must compare raw record bytes (or skip ITM on `DUAL` / custom raw parse of `OBND` + `DATA`). |

#### 8.2 Missing Subrecords in Mutagen Models (8 Record Types / 12 Distinct Subrecords)

*(Note: `BOOK`/`FLOR`/`INGR`/`PROJ` `DMDL`/`DMDT`/`DMDC`/`DMDS` are NOT missing — `Destructible.xml` remaps `MODL`/`MODT`/`MODC`/`MODS` via `<Mapping>`! The 8 genuine omissions below were verified directly against each XML schema.)*

| Record Sig | Missing Subrecord(s) | xEdit Source | Mutagen XML | Impact & Strategy |
| --- | --- | --- | --- | --- |
| `DOOR` | `TNAM` (`wbRArrayS` Random Teleport Destinations) | `wbDefinitionsFO4.pas:6443` | `Door.xml` | False ITM if override only changes `DOOR.TNAM`! Read raw `TNAM` subrecords (sorted FormID list) or flag record for raw subrecord check. |
| `REFR` | `XPWR` (`wbRArrayS` Reflected/Refracted By) | `wbDefinitionsFO4.pas:11473` | `PlacedObject.xml` | False ITM if override only changes `REFR.XPWR`! |
| `ACHR` | `XPWR` (`wbRArrayS` Reflections) & `XLTW` (`wbRArrayS` Lit Water) | `wbDefinitionsFO4.pas:4460-4470` | `PlacedNpc.xml` | False ITM if override only changes `ACHR.XPWR`/`XLTW`! |
| `APlacedTrap` (`PARW`/`PBAR`/`PBEA`/`PCON`/`PFLA`/`PGRE`/`PHZD`/`PMIS`) | `XGLB` (Global), `XHLT` (Health %), `XRGD`/`XRGB` (`wbRagdoll`) | `wbDefinitionsFO4.pas:3186-3188` | `PlacedTrap.xml` | False ITM if override only edits these 4 subrecords on placed projectiles/hazards! |
| `FLOR` | `RNAM` (`wbLStringKC` Activate Text Override) | `wbDefinitionsFO4.pas:12116` | `Flora.xml` | Only `ATTX` is modeled; `RNAM` omitted. |
| `IDLM` | `PNAM` (`Anim Archtype` `[KYWD]`, mutually hidden with `QNAM`) | `wbDefinitionsFO4.pas:7043-7048` | `IdleMarker.xml` | Drops `PNAM` completely and prevents evaluating `wbIdleMarkerQNAMDontShow`! |
| `NAVM` | `PNAM` (`Preferred Connectors` `u16[]`); also `ONAM` (`Base Objects`) modeled as single `FormLink` instead of `wbArray`! | `wbDefinitionsFO4.pas:7157-7160` | `NavigationMesh.xml:8-10` | False ITM if override modifies `NAVM.PNAM` or 2nd+ `ONAM` entry! |
| `INGR` | `PTRN` (`Preview Transform` `[TRNS]`) | `wbDefinitionsFO4.pas:9735` | `Ingredient.xml` | False ITM if override only changes `INGR.PTRN`. |

#### 8.3 Confirmed Mutagen 0.54.4 Parser, Overlay & Schema Bugs Affecting Semantic Equality (15)

| # | Mutagen File & Line | Bug Description | Impact on ITM Comparison | Concrete Mitigation in `Fallout4SemanticRules` |
| ---: | --- | --- | --- | --- |
| 1 | `Records/Common Subrecords/ObjectTemplate.cs:91` | `Value = data.Slice(12, 4).ToString()` calls `Span.ToString()`, ALWAYS returning `"System.ReadOnlySpan<Byte>[4]"` on `IObjectModStringPropertyGetter<T>.Value`! | **CRITICAL**: All `OMOD`/`OBTS` string properties look identical regardless of actual string! | Re-parse `OMOD.DATA` / `OBTS` string properties from raw overlay bytes (or compare underlying string value), never trust `IObjectModStringPropertyGetter<T>.Value`! |
| 2 | `Records/Major Records/BendableSpline.xml:11`, `BendableSpline_Generated.cs:2033-2044` | `DefaultColor` uses 16-byte `AlphaFloat` vs xEdit 12-byte `wbFloatColors` (`FO4:12224`), shifting `WindSensibility` (`+24` vs `+20`) and `WindFlexibility` (`+28` vs `+24`)! | **CRITICAL**: Misreads `DNAM` bytes 16..31 on every `BNDS` record! | Compare `BNDS.DNAM` raw 28-byte payload as 7 `f32`s (`DefaultNumberOfTiles`, `DefaultNumberOfSlices`, `DefaultNumberOfTilesRelativeToLength`, `DefaultColor` RGB 3×`f32`, `WindSensibility`, `WindFlexibility`) instead of Mutagen's shifted properties. |
| 3 | `Records/Major Records/ActionRecord.xml:9` | `AACT.FULL` (`IActionRecordGetter.Name`) omitted `translated="Normal"` (plain `string?` vs xEdit `wbLStringKC` `FO4:5617`). | Wrong casing default AND fails on localized `.STRINGS` plugins. | Force **case-sensitive** (`Ordinal`) on `IActionRecordGetter.Name`; note localized `.STRINGS` mismatch limitation. |
| 4 | `Records/Major Records/Quest.xml:28` | `QUST.NNAM` (`IQuestGetter.Description`) erroneously has `translated="Normal"` (`ITranslatedStringGetter?` vs xEdit plain `wbString` `FO4:10880`). | Wrong casing default AND mis-parses as string-table ID on localized plugins. | Force **case-insensitive** (`OrdinalIgnoreCase`) on `IQuestGetter.Description`. |
| 5 | `Records/Major Records/Race.cs:211-215` | `RaceBinaryOverlay.ExtraNAM2CustomParse` is an empty method body — `ExportingExtraNam2` is always `false` on overlays! | Silently drops trailing `NAM2` marker on `RACE` binary overlays. | Note/ignore `ExportingExtraNam2` (it's a Mutagen serialization flag, not semantic data unless `NAM2` count differs). |
| 6 | `Records/Major Records/Scene.xml:41-42` | `IScenePhaseFragmentGetter` swaps field widths (`UInt8 Index` + `UInt32 Unknown` vs xEdit `UInt32 Phase Index` + `SByte Unknown`, `FO4:3992-3993`). | Wrong sort key for `PhaseFragments` (`SK([1, 0])`) and wrong field boundaries! | Reconstruct the 5 bytes `(u8 Index, u32 Unknown)` into xEdit's `(u32 PhaseIndex, s8 Unknown)` when computing sort key and equality. |
| 7 | `Records/Major Records/PackageIdles.cs:128-132` | `PackageIdlesBinaryOverlay.TimerSettingCustomParse` is empty — drops `IDLT` on overlays when `IDLC`/`IDLA` are absent. | Can miss `IDLT` edits on `PACK` overlays! | Verify via `BinaryCreateTranslation` or custom raw check if `PACK` has `IDLT` without `IDLA`. |
| 8 | `Records/Major Records/SoundOutputModel.xml:7` | `SOPM.VNAM` uses `UShort` vs xEdit `itS16` (`FO4:9446`). | Bit-identical for equality; only matters if formatting. | Compare `UInt16` directly (bijective with xEdit `wbDiv(100)`). |
| 9 | `Records/Major Records/NavmeshGeometry.xml:29, 40` | `WorldspaceNavmeshParent.Coordinates` lacks `swapCoords="true"` (X/Y swapped vs xEdit `Grid Y`/`Grid X`); `NavmeshTriangle.Vertices` uses signed `P3Int16` vs xEdit `itU16`. | Swapped coords are still bijective for equality, **BUT** signed `P3Int16` breaks vertex lookup for meshes with `>= 32768` vertices! | Cast `Triangles[i].Vertices.{X, Y, Z}` to `(ushort)` when indexing `Vertices` for `wbVertexToStr`! |
| 10 | `Records/Major Records/Location.xml:66, 85, 94, 106` | `ACEP`/`LCEP` `EnableParentReference.Grid` mismodeled as `P2Int16` (`swapCoords="true"`) instead of xEdit `u8 Flags` + `wbUnused(3)` (`FO4:8082-8088, 8095-8101`)! | **3 unused padding bytes leak into `Grid`!** (Though `ACEP`/`LCEP` are `cpBenign`.) | Compare only low byte `((ushort)Grid.Y & 0xFF)` (the `Flags` byte at offset 0), masking out the 3 `wbUnused(3)` bytes! |
| 11 | `Records/Major Records/Cell.xml:110-111` | Property naming typo: `ForColorHighNear` / `ForColorHighFar` (vs `FogColorHighNear`/`FogColorHighFar` in `LightingTemplate.xml`). | Codegen/reflection trap if matching by string name! | Always bind via strongly-typed expression trees (`ICellLightingGetter.ForColorHighNear`), never name matching. |
| 12 | `Cell.xml`, `DialogTopic.xml`, `Worldspace.xml` | Missing `partialForm="true"` (only `Location.xml` and `Quest.xml` have it). | `IsPartialForm` metadata missing on 3 of 5 FO4 PartialForm record types. | Check `(MajorRecordFlagsRaw & 0x4000) != 0` directly on `CELL`, `DIAL`, `LCTN`, `QUST`, `WRLD` (Section 4.4). |
| 13 | `Records/Major Records/Race.xml` + `Race.cs` | `BodyData` is a single `IBodyDataGetter?` per gender instead of xEdit's `wbRArrayS` of Body Parts (`FO4:11160`), and `BoneData` merges `BSMB`/`BSMS` + `BMMP` (`FO4:5473, 5494`). | Structural mismatch if a `RACE` has multiple body data entries; `BoneData` needs sorted-by-`Name` (CI) comparison. | Sort `IRaceGetter.BoneData` per gender by `Name` (CI). |
| 14 | `Records/Major Records/Climate.cs:36-55` | `Climate` time conversion maps raw byte `144` -> `00:00` (xEdit `wbClmtTime` maps `144 -> 1 = 00:10`) and throws for `> 144`. | Divergence from xEdit `wbClmtTime` on edge values `>= 144`. | Apply `wbClmtTime` modulo-143 wrap (`while b > 143 b -= 143`) on raw byte values. |
| 15 | `Mutagen.Bethesda.Core/Extensions/IBinaryStreamExt.cs:80-94` | `GetColorByte(float f)` checks `if (f <= 0) return 0; else if (f >= byte.MaxValue) return byte.MaxValue; else return (byte)Math.Round(byte.MaxValue * f);` — comparing `f >= 255` instead of `f >= 1.0f`! Any float in `(1.0f, 255.0f)` overflows `(byte)` modulo 256 instead of clamping to `255` (unlike xEdit `wbFloatColors` `wbNormalizeToRange(0, 255)`). | HDR/out-of-range float colors wrap mod 256 instead of clamping to `255`! | Compare `Color` RGB directly for normal `[0, 1]` colors; for HDR float colors (`f > 1.0f`) or `XPRM` RGBA, compare raw float channels clamped `[0, 255]` rounded to 0 decimals where available. |

*(Also note **Overlay `NotImplementedException` stubs**: in Mutagen 0.54.4 (`sec8_scan.txt:36-226`), several subrecord `*BinaryOverlay` classes contain `throw new NotImplementedException()` stubs on properties that are instead eagerly deserialized into concrete `BinaryCreateTranslation` objects by their parent record's `*BinaryOverlay` (e.g., `ScriptEntry`, `APerkEffect`, `PackageData*`, `Phoneme`, `CloudLayer`). Never instantiate subrecord `*BinaryOverlay` types directly; always traverse from the top-level `IFallout4MajorRecordGetter`!)*

#### 8.4 Exhaustive Audit of All 89 Mutagen `<ByteArray>` Properties (`ReadOnlyMemorySlice<Byte>`)

Every single `<ByteArray>` in `Mutagen.Bethesda.Fallout4` (`sec8_scan.txt:269-358`) was cross-referenced against `wbDefinitionsFO4.pas` and `wbDefinitionsCommon.pas` and classified into 7 exact comparator buckets:

##### Bucket 1 — **CRITICAL: 5 `<ByteArray>`s Containing Unremapped `FormID`s!**
*(Raw byte comparison FAILS whenever the override and master have different local master-list indices for the same FormKey! Must parse `u32` FormIDs, resolve through each plugin's `MasterReferenceCollection` to `FormKey`, and compare `FormKey`s!)*
1. **`INavigationMeshInfoMapGetter.NVSI`** (`NAVI.NVSI`, `NavigationMeshInfoMap.xml:8`, `FO4:7268`): **`wbArrayS`** of `u32` `NAVM` FormIDs -> parse `u32[]`, remap to `FormKey`, AND **sort** (multiset)!
2. **`IPlacedObjectGetter.XORD`** (`REFR.XORD`, `PlacedObject.xml:13`, `FO4:11422`): `wbArray` of 4 `u32` `REFR` FormIDs (`Linked Occlusion References`, unsorted) -> parse `u32[]`, remap to `FormKey`!
3. **`IReferenceGroupGetter.PNAM`** (`RFGP.PNAM`, `ReferenceGroup.xml:9`, `FO4:12523`): `wbFormIDCk(PNAM, 'Pack-In', [PKIN])` -> parse `u32`, remap to `FormKey`!
4. **`ISceneActionGetter.STSC`** (`SCEN.STSC`, `Scene.xml:84`, `FO4:9005`): `wbFormIDCk(STSC, 'Topic?', [DIAL, NULL])` -> parse `u32`, remap to `FormKey`!
5. **`IPackageDataTopicGetter.TPIC`** (`PACK.TPIC`, `Package.xml:114`, `FO4:10534`): `wbFormIDCK(TPIC, 'Dialogue Topic', [DIAL])` -> parse `u32`, remap to `FormKey`!

##### Bucket 2 — **1 `<ByteArray>` Containing Sorted Struct + `wbUnused(2)` + `wbFloat`**
6. **`IAlphaLayerGetter.AlphaLayerData`** (`LAND.VTXT`, `Landscape.xml:28`, `Common:9077-9085`): `wbArrayS` of 8-byte structs `[u16 Position, wbUnused(2), f32 Opacity]` -> parse 8-byte chunks, **ignore bytes `[2..3]`**, sort by `Position`, compare `Opacity` with float normalization!

##### Bucket 3 — **4 `<ByteArray>`s Containing `wbByteColors` `wbUnused(1)` Alpha Padding**
7. **`IFloraGetter.PNAM`** (`FLOR.PNAM`, `Flora.xml:15`, `FO4:12114`): 4 bytes `wbByteColors` -> ignore byte `[3]`!
8. **`IFurnitureGetter.PNAM`** (`FURN.PNAM`, `Furniture.xml:17`, `FO4:6808`): 4 bytes `wbByteColors` -> ignore byte `[3]`!
9. **`ITerminalGetter.PNAM`** (`TERM.PNAM`, `Terminal.xml:16`, `FO4:12625`): 4 bytes `wbByteColors` -> ignore byte `[3]`!
10. **`ILightingTemplateGetter.Unused`** (`LGTM.DATA` bytes 36..67, `LightingTemplate.xml:17`, `FO4:8593` `wbAmbientColors`): 32 bytes = 8× `wbByteColors` (`DirectionalAmbientColors` + `Specular`) -> **LIVE**, ignore every 4th byte (`[3, 7, 11, 15, 19, 23, 27, 31]`)!

##### Bucket 4 — **2 `<ByteArray>`s Requiring Masking or `AfterLoad` Clamping**
11. **`ILandscapeGetter.DATA`** (`LAND.DATA`, `Landscape.xml:5`, `FO4:9787`, `Common:8325` `wbLandFlags`): 4-byte `u32` flags with `aUnknownIsUnused = True` -> compare `(ReadUInt32 & 0xFF)` ONLY!
12. **`ISceneGetter.VNAM`** (`SCEN.VNAM`, `Scene.xml:14`, `FO4:9044-9057`): `wbSCENBehaviorEnumAfterLoad` -> clamp `u32` at offset `+8` and `+12` to `<= 3` before comparing!

##### Bucket 5 — **7 `<ByteArray>`s Containing IEEE-754 `wbFloat`s (Need `-0.0` / Rounding Normalization)**
13. **`IPlacedObjectGetter.XCVR`** (`REFR.XCVR`, `PlacedObject.xml:83`, `FO4:11514`): `wbVec3` (3× `f32`).
14. **`IPlacedObjectGetter.XCVL`** (`REFR.XCVL`, `PlacedObject.xml:84`, `FO4:11515`): `wbVec3` (3× `f32`).
15. **`IAPlacedTrapGetter.XCVR`** (`APlacedTrap.XCVR`, `PlacedTrap.xml:20`, `FO4:3180-3184`): 3× `f32` (`Water Current Zone Data`).
16. **`IWaterVelocityGetter.Unknown2`** (`CELL.XWCU` `Cell.xml:128` / `REFR.XWCU` `PlacedObject.xml:166`, `FO4:5990, 11507`): contains floats (`Unknown` vec/floats).
17. **`IWaterVelocityGetter.Unknown3`** (`REFR.XWCU`, `PlacedObject.xml:168`, `FO4:11511`): 4× `f32`.
18. **`IPlacedObjectSplineGetter.Unknown`** (`REFR.XBSD` trailing bytes, `PlacedObject.xml:186`, `FO4:11531-11537`): `wbStruct` of `f32` (`SetOptionalFrom(3)`).
19. **`IMorphPresetGetter.UnknownMPPF`** (`RACE.MPPF`, `Race.xml:399`, `FO4:3076`): `wbFloat` array/data.

##### Bucket 6 — **29 `<ByteArray>`s That Are `wbUnused` / `cpIgnore` / `wbModelInfo` (Ignore or Version-Gate)**
- **23 unconditionally IGNORED** (already in Sections 3 & 4): `TES4.{OFST, DELE}`, `Condition.Unknown1`, `EnableParent.Unknown`, `RagdollData.Unused`, `Armor.Unused`, `CSTY.CSMD`, `COBJ.{NAM1, NAM2, NAM3}`, `DLVW.{ENAM, DNAM}`, `Furniture.Unknown` (3B), `Grass.Unknown3` (3B), `MATO.DNAM`, `PACK.{Unknown3 (3B), PFOR, Unknown (3B)}`, `PROJ.DATA`, `RACE.Unused` (12B), `Region.Unknown2` (6B), `WRLD.{OFST, CLSZ}`.
- **6 `wbModelInfo` (`cpIgnore` if `FormVersion < 38`; `cpNormal` if `38..39`; `cpBenign` if `>= 40`)**: `ISimpleModelGetter.Data` (`MODT`), `IAmmunitionGetter.ModelInfo` (`NAM2`), `IBodyPartGetter.TextureFilesHashes` (`NAM5`), `IDebrisModelGetter.TextureFileHashes` (`MODT`), `IMaterialTypeGetter.ModelData` (`MODT`), `IProjectileGetter.TextureFilesHashes` (`NAM2`).

##### Bucket 7 — **41 Live Plain Binary / Integer `<ByteArray>`s (Direct Byte-Sequence Comparison)**
`TES4.{SCRN, INTV}`, `Bone.BMMP`, `CELL.{TVDT, XWCN [cpBenign]}`, `INFO.{INTV, NAM9}`, `DLVW.TNAM`, `EFSH.{DATA, Unknown2, Unknown3, Unknown5}`, `FLOR.FNAM`, `LAND.MPCD`, `LCRT.TNAM`, `NAVM.NNAM`, `NOCM.INTV`, `NPC_.{NAM5, CS2F}`, `PACK.XNAM`, `REFR.{XWCN [cpBenign], XCZA}`, `APlacedTrap.XATP`, `RACE.{Unknown (8B), Unknown2 (36B), MPPK, MPGS}`, `SCEN.{SCHR, SCDA, SCTX, QNAM, SCRO}`, `TERM.{FNAM, WBDT}`, `WATR.{DATA, GNAM}`, `WTHR.{LNAM, ONAM}`, `WRLD.{MHDT.CellData [cpBenign], WLEV.Data}`.

#### 8.5 GRUP Child Collections Embedded on Mutagen MajorRecords (MUST Exclude From MajorRecord ITM!)

In Mutagen, `CustomBinaryEnd` (`sec8_scan.txt:228-267`) attaches child GRUP records and GRUP header timestamps directly onto 4 parent MajorRecord interfaces. In xEdit, child records are separate records in separate GRUPs — **they MUST NEVER be included when testing whether the parent MajorRecord itself is an ITM**:
1. **`ICellGetter`** (`Cell.xml:42-53`, `Cell.cs:70-640`): EXCLUDE `Timestamp`, `UnknownGroupData`, `PersistentTimestamp`, `PersistentUnknownGroupData`, `Persistent`, `TemporaryTimestamp`, `TemporaryUnknownGroupData`, `Temporary`, `NavigationMeshes`, `Landscape`.
2. **`IWorldspaceGetter`** (`Worldspace.xml:47-50`, `Worldspace.cs:51-225`): EXCLUDE `TopCell`, `SubCellsTimestamp`, `SubCellsUnknown`, `SubCells`.
3. **`IDialogTopicGetter`** (`DialogTopic.xml:20-22`, `DialogTopic.cs:167-290`): EXCLUDE `Timestamp`, `Unknown`, `Responses`.
4. **`IQuestGetter`** (`Quest.xml:30-35`, `Quest.cs:153-485`): EXCLUDE `Timestamp`, `Unknown`, `DialogBranches`, `DialogTopics`, `Scenes`.

#### 8.6 Concrete `Fallout4SemanticRules` Implementation Checklist

1. **Global Engine Layer**:
   - Exclude GRUP child collections/timestamps on `CELL`, `WRLD`, `DIAL`, `QUST` (Section 8.5).
   - Ignore `IFallout4MajorRecordGetter.{FormVersion, VersionControl, Version2}` (and `IFallout4ModHeaderGetter`).
   - Apply `aFlagsToIgnore` per-signature masks on `MajorRecordFlagsRaw` (10 signatures, Section 4.5A) and `SetFlagHasDontShow` navmesh-flag mutual exclusion on `ACTI`/`CONT`/`MSTT`/`STAT`/`SCOL` (Section 4.5B).
   - Detect `PartialForm` via `(MajorRecordFlagsRaw & 0x4000) != 0` for `CELL`, `DIAL`, `LCTN`, `QUST`, `WRLD` (respecting `gcPartialCellsFromGameMasterOnly` on `CELL`, Section 4.4); restrict comparison to `dfKeepInPartialForm` fields.
   - Ignore all 52 Mutagen `*DataTypeState`/`*Versioning`/`Break*` metadata properties (Section 3.3C) and all 54 unconditionally ignored `wbUnused`/`cpIgnore` properties (Sections 3.3A & 4.1).
2. **Containers & Order**:
   - Register all **118** active `wbArrayS`/`wbRArrayS` paths as multiset-exact sorted collections (Section 1.3), explicitly excluding `FLST.LNAM` (`IFormListGetter.Items`), `REFR.XLKR` (`IPlacedObjectGetter.LinkedReferences`), `KSSM.KNAM` (`ISoundKeywordMappingGetter.Keywords`), and `OBTS.Keywords` (`IObjectTemplateGetter<T>.Keywords`).
   - Add `NPC_.Morphs` (`wbCheckMorphKeyOrder` unordered map when counts & keys align, Section 7.3 #1) and `REGN.RPLD` (`wbRPLDAfterLoad` canonical direction, Section 7.3 #12).
3. **Floats, Angles, Colors & Flags**:
   - Apply `[0, 360)` angle wrap + 4-digit rounding on all **46** `wbFloatAngle` paths (accounting for Mutagen's 17 pre-degreed `isRotation="true"` properties vs 7 raw-radian `P3Float` rotations, Section 2.1–2.2).
   - Apply scaling/rounding for non-default floats (`MOVT`, `XPRM.Bounds`, `XPTL`/`XOCP`, `WRLD.NAM0`/`NAM9`/`ONAM`, `REFR`/`ACHR.XRDS` 2 digits, `SMQN.RNAM`, `INFO.ENAM.ResetHours` 2 digits, `NPC_.ACBS.LevelMult` clamp `[0.10, 10.00]` + 2 digits, Sections 2.3 & 7.2).
   - Ignore Alpha on all **43** `wbByteColors` `Color` properties + **4** raw `ByteArray` colors (keep Alpha LIVE on `KYWD`, `LCRT`, `AACT`, `LCTN`, `CLFM`, Section 3.1).
   - Mask embedded `wbUnused` bytes on the **7** wider Mutagen enums (Section 3.2) and apply the **7** active `wbFlags(..., True)` masks (Section 4.5C).
4. **Strings**:
   - Plain `string` default: `OrdinalIgnoreCase`, **EXCEPT** `IActionRecordGetter.Name` (`Ordinal`) and `EditorID` (`Ordinal`, except `IGameSettingGetter.EditorID` and `IFormListGetter.EditorID` -> `OrdinalIgnoreCase`).
   - `ITranslatedStringGetter` default: `Ordinal`, **EXCEPT** the **12** case-insensitive exceptions (`11` `wbLString` + `IQuestGetter.Description`, Section 6.2C).
   - Apply `dfStringTrim` (trim ASCII whitespace, empty -> `" "`, then `Ordinal`) on `IDialogTopicGetter.Name`, `IDialogResponseGetter.Text`, and `IDialogResponsesGetter.Prompt` (Section 6.2D).
5. **Conditional Priority, Callbacks, `AfterLoad` & Binary Fallbacks**:
   - Implement `cpBenignIfAdded` on `XLRL` (`LocationReference`) for `REFR`, `ACHR`, and `APlacedTrap` (Section 5.2). Do **NOT** ignore `cpBenign` fields (FO4 `NAVM` has 0 `cpBenign` fields!).
   - Implement all **13** conditional `SetDontShow`/`SetGetCP` predicates (Section 4.3), `wbConditionReferenceDecider` (`RunOnType != Reference` -> ignore `Reference`), `wbConditionQuestOverlay`, `wbEdgeToStr` + `wbVertexToStr` (`NAVM`/`NVNM`), `wbPackagePSDTMonthValueToStr`, `wbClmtTime`, and all active `SetAfterLoad` normalizations (Section 7.3).
   - Add custom raw-byte handlers for the **5** unremapped-FormID `<ByteArray>`s (`NAVI.NVSI`, `REFR.XORD`, `RFGP.PNAM`, `SCEN.STSC`, `PACK.TPIC`), `LAND.VTXT`, `LAND.DATA`, `SCEN.VNAM`, `BNDS.DNAM`, `OMOD`/`OBTS` string properties (`ObjectTemplate.cs:91`), `SCEN` phase fragments (`Scene.xml:41-42`), `LCTN` `ACEP`/`LCEP` (`Location.xml:66`), `DUAL` stub, and the 8 missing-subrecord record types (Section 8.1–8.4).
