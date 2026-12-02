# Use a Hybrid Surgical Binary-Patch Writer Instead of Mutagen Full `WriteToBinary`

AutoQACNative uses Mutagen's read-only overlays, `LinkCache`, and `RecordLocator` for **Quick Auto Clean (QAC)** analysis, but writes cleaned **Plugins** via a surgical binary-patch writer built on Mutagen's `BinaryFileProcessor` rather than `IMod.WriteToBinary`. Untouched records, unknown subrecords, Fallout 4 orphaned `QuestChildren` groups, and localized `.STRINGS` tables are preserved byte-for-byte, while Mutagen's typed serializer is used exclusively to serialize individual **UDR**-repaired placed references and patch `TES4` header metadata (`HEDR.NumRecords`, `INCC`, `ONAM`) and stale `WRLD\OFST` subrecords.

## Considered Options

- **Full Mutagen `WriteToBinary` round-trip**: Fastest to implement, but rejected because it unconditionally renumbers localized `.STRINGS` IDs from `1` and emits loose `Strings\*` files (breaking localized Skyrim SE official masters such as `Update.esm` and DLCs, as well as translation patches), synthesizes non-`PartialForm` empty `QUST` records for Fallout 4 orphaned `QuestChildren` GRUPs (risking wiping out master quests), crashes on Fallout 4 `RACE` records (`FormVersion < 78`), silently strips unknown subrecords, and mutates untouched records (reordering subrecords/children and quantizing HDR float colors to 8-bit).
- **Hybrid surgical binary-patch writer (`RecordLocator` + `BinaryFileProcessor`)**: Chosen. Excises **ITM** byte ranges and empty parent `GRUP`s directly in the binary stream, splices newly serialized bytes only for **UDR**-repaired records, and updates structural header fields without re-serializing untouched records.

## Consequences

- **High untouched-record fidelity**: Localized `.STRINGS` tables, unknown subrecords, compression streams, float bits/colors, and Fallout 4 orphaned `QuestChildren` GRUPs remain intact by construction.
- **Explicit binary-framing responsibility**: AutoQACNative owns nested `GRUP` length propagation, cascading empty-`GRUP` removal, `TES4` header patching (`HEDR.NumRecords`, `INCC`, and xEdit-rule `ONAM` — ESM/ESL in Skyrim SE/AE and all **Plugins** in Fallout 4), and stripping stale `WRLD\OFST` subrecords on modified worldspaces.
- **Rare localized `REFR.FULL` UDR guard**: In v1, if a localized **Plugin** requires allocating a brand-new `.STRINGS` ID for a UDR-repaired `REFR` carrying a localized `FULL` subrecord, that single **UDR** is skipped with a warning rather than risking `.STRINGS` reindexing.
- **Intentional divergence from xEdit incidental fixups**: Untouched records are not rewritten with xEdit's `AfterLoad`/`PrepareSave` side effects (e.g., SSE `FillPNAM`, `WRLD\RNAM` cleanup, `NAVI` pruning, `MasterUpdateFixPersistence`, `ClampFormID`), which are codified as allowed divergences in the differential parity test harness.
