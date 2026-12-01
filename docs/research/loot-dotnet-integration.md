# LOOT Metadata Integration Options for .NET on Windows

**Ticket:** Wayfinder Research #4 — Investigate LOOT metadata integration options for .NET on Windows  
**Scope:** AutoQACNative (.NET 9/10 on Windows) — integrating LOOT metadata for **Plugin** cleaning guidance (`dirty`/`clean` status, **ITM**/**UDR**/deleted navmesh counts, cleaning messages, and CRC-32 matching) across **Target Games** (focusing on Skyrim SE/AE and Fallout 4).  
**Verification Snapshot:** All upstream repository states, release tags, source line references, and `v0.29` masterlist counts were verified directly against official primary sources on December 1, 2026.

---

## Executive Recommendation

For AutoQACNative on .NET 9/10 (Windows), **directly parsing LOOT's CC0-licensed YAML files (`masterlist.yaml`, `userlist.yaml`, and optionally `prelude.yaml`) in pure C# with `YamlDotNet` (MIT) and computing checksums with `System.IO.Hashing.Crc32` (MIT)** is strongly preferable to integrating `libloot` or `loot-condition-interpreter`.

Four primary-source findings drive this conclusion:

1. **No maintained .NET bindings and no public C API exist for `libloot`.** Upstream `loot/libloot` (latest: `v0.29.8`, rewritten in Rust in `v0.28.0`) exports only a C++17 class API via `cxx` (`cxx::bridge`), plus official Python and Node.js wrappers. The legacy `loot/loot-api-c` wrapper was archived in 2018 at `v0.10.2`. Calling `libloot` from .NET would require authoring and maintaining a custom Rust `cdylib` C-FFI shim or C++/CLI wrapper.
2. **Strong GPLv3 copyleft applies to both `libloot` and `loot-condition-interpreter`.** `loot/libloot` is licensed under `GPL-3.0-or-later`. Although `loot/loot-condition-interpreter` (`v6.0.0`, which does have a `cbindgen` C FFI) is itself MIT-licensed, it has a mandatory dependency on `Ortham/esplugin` (`v6.1.4`), which is strictly `GPL-3.0`. By contrast, the official LOOT masterlist and prelude repositories (`loot/skyrimse`, `loot/fallout4`, `loot/prelude`) are all dedicated to the public domain under **`CC0-1.0`**.
3. **Cleaning metadata in live `v0.29` masterlists does not require LOOT's sorting engine or full condition evaluator to get immediate value.** Across all 298 `dirty` / 583 `clean` entries in `loot/fallout4` and 881 `dirty` / 1,415 `clean` entries in `loot/skyrimse`, **zero** entries currently attach a `condition:` key (which was only added in syntax `v0.29`), whereas **100%** of `dirty` entries rely on YAML merge keys (`<<: *quickClean` or `<<: *reqManualFix`). Merging `prelude.yaml` is ~40 lines of string splicing before YAML parsing, and `YamlDotNet`'s `MergingParser` handles YAML 1.1 merge keys natively.
4. **AutoQACNative still needs its own Skip List and cannot infer "Do Not Clean" or "Clean" solely from missing LOOT entries.** In both `loot/fallout4` and `loot/skyrimse`, "Do Not Clean" warnings for plugins with intentional **ITM**s are recorded only as YAML comments (`# Do not clean - ...`), not structured fields. Additionally, `loot/fallout4` (`v0.29`) lists only current `v1.11.221.0` CRCs for official DLCs (omitting downgraded `v1.10.163` CRCs), so an unmatched CRC must be treated as **Unknown**, never as **Clean**.

---

## 1. Integration Approaches for Windows .NET 9/10

### 1.1 Upstream State of `loot/libloot`

| Property | Verified Upstream State | Primary Source |
| :--- | :--- | :--- |
| **Repository** | `loot/libloot` (default branch: `master`) | [github.com/loot/libloot](https://github.com/loot/libloot) |
| **Core Language** | **Rust** (Edition 2024, MSRV `1.89`); rewritten from C++ to Rust in **`v0.28.0`** (`v0.27` was skipped to align LOOT and `libloot` version numbers) | [Cargo.toml](https://github.com/loot/libloot/blob/master/Cargo.toml), [libloot API Changelog](https://loot-api.readthedocs.io/en/latest/api/changelog.html) |
| **Latest Release** | **`v0.29.8`** (published `2026-11-27T23:56:14Z`) | [libloot v0.29.8 Release](https://github.com/loot/libloot/releases/tag/0.29.8), [crates.io/crates/libloot](https://crates.io/crates/libloot) |
| **Workspace Members** | `["cpp", "ffi-errors", "nodejs", "array-parameterized-test", "python"]` | [Cargo.toml#L46-L47](https://github.com/loot/libloot/blob/master/Cargo.toml) |
| **Core Dependencies** | `crc32fast = "1"`, `esplugin = "6.1"`, `libloadorder = "18.8"`, `loot-condition-interpreter = "6"`, `petgraph`, `rayon`, `regress` (ECMAScript regex), `saphyr` (YAML 1.2), `unicase` | [Cargo.toml#L19-L30](https://github.com/loot/libloot/blob/master/Cargo.toml) |
| **Exported Native API** | **C++17 API only** (`libloot.dll`), built by compiling Rust crate `libloot-cpp` (`staticlib`) via `cxx` / `cxx-build` (`1.0.192`) and wrapping it in C++17 classes (`include/loot/api.h`, `LOOT_EXPORT`). **No public `extern "C"` C ABI is exported.** | [cpp/Cargo.toml](https://github.com/loot/libloot/blob/master/cpp/Cargo.toml), [cpp/CMakeLists.txt](https://github.com/loot/libloot/blob/master/cpp/CMakeLists.txt) |
| **Windows Binaries** | Prebuilt `libloot-0.29.8-win64.7z` (~11.17 MB); **64-bit Windows 10+ only** since `v0.29.0` (`0.28.4` was the last release with `win32`); requires MSVC 2022 x64 redistributable | [libloot Releases](https://github.com/loot/libloot/releases) |
| **Legacy C API** | `loot/loot-api-c` targeted `v0.10.2` and was **archived read-only on 2018-02-09** | [github.com/loot/loot-api-c](https://github.com/loot/loot-api-c) |
| **License** | **`GPL-3.0-or-later`** (docs: GNU FDL 1.3) | [Cargo.toml#L53](https://github.com/loot/libloot/blob/master/Cargo.toml), [LICENSE](https://github.com/loot/libloot/blob/master/LICENSE) |

#### Critical Licensing Findings (Including Transitive Copyleft)

| Component | Repository / Package | License | Copyleft Impact on AutoQACNative |
| :--- | :--- | :--- | :--- |
| **`libloot`** (Rust crate & C++ DLL) | [github.com/loot/libloot](https://github.com/loot/libloot) | **`GPL-3.0-or-later`** | **Strong copyleft.** In-process linking (via custom C-FFI DLL or C++/CLI) requires the combined distributed application to be licensed under GPLv3-compatible terms with source disclosure. |
| **`loot-condition-interpreter`** (`v6.0.0`) & `ffi` crate | [github.com/loot/loot-condition-interpreter](https://github.com/loot/loot-condition-interpreter) | **`MIT`** (own code) | **Transitive `GPL-3.0` trap!** Its non-optional dependency `esplugin = "6"` ([Cargo.toml#L13](https://github.com/loot/loot-condition-interpreter/blob/master/Cargo.toml)) pulls in `Ortham/esplugin` (`v6.1.4`), which is strictly **`GPL-3.0`** ([esplugin Cargo.toml#L42](https://github.com/Ortham/esplugin/blob/master/Cargo.toml)). Shipping a compiled `loot-condition-interpreter-ffi` DLL therefore still imposes GPL-3.0 obligations. |
| **Official Masterlists & Prelude** | [loot/skyrimse](https://github.com/loot/skyrimse), [loot/fallout4](https://github.com/loot/fallout4), [loot/prelude](https://github.com/loot/prelude) | **`CC0-1.0`** | **Public domain.** Free to download, parse, cache, or bundle in permissive or proprietary software without copyleft constraints. |
| **`YamlDotNet`** (`v18.1.0+`) | [github.com/aaubry/YamlDotNet](https://github.com/aaubry/YamlDotNet), [NuGet](https://www.nuget.org/packages/YamlDotNet) | **`MIT`** | Permissive; supports .NET 8/9/10 and Native AOT via `YamlDotNet.Analyzers.StaticGenerator`. |
| **`System.IO.Hashing`** | [NuGet](https://www.nuget.org/packages/System.IO.Hashing), [Microsoft Docs](https://learn.microsoft.com/en-us/dotnet/api/system.io.hashing.crc32) | **`MIT`** | Permissive official Microsoft package (out-of-band on NuGet for .NET 9 and .NET 10). |

> **Note on sidecar process isolation:** Invoking an external GPLv3 executable (such as a standalone CLI wrapper around `libloot` or MO2's `lootcli.exe`) over a process boundary avoids in-process linking, but still adds native binary distribution overhead, process startup/IPC latency, and legal review requirements around GPLv3 "aggregate vs. combined work" boundaries.

### 1.2 Existing .NET / C# Bindings on NuGet & GitHub

Searches across [NuGet.org](https://www.nuget.org/) and GitHub confirm:

- **No official or maintained third-party .NET/C# bindings or P/Invoke wrappers exist for `libloot` or `loot-condition-interpreter`.**
- Official language bindings in `loot/libloot` cover only **C++** (`cpp/`), **Python** (`python/`), and **Node.js** (`nodejs/`) ([libloot README](https://github.com/loot/libloot/blob/master/README.md)).
- Because `libloot.dll` exports C++17 classes/STL types (`std::string`, `std::vector`, `std::filesystem::path`, virtual interfaces, exceptions) rather than a C ABI, .NET `[LibraryImport]` / `[DllImport]` **cannot** call the prebuilt Windows `libloot.dll` directly. Any native integration would require AutoQACNative to build and maintain its own Rust `cdylib` crate exposing a flat `extern "C"` boundary over `libloot` (and ship the compiled x64 DLL + comply with GPLv3).

### 1.3 Comparison: `libloot` FFI vs. Direct C# YAML Parsing (`YamlDotNet`)

To quantify what direct C# parsing actually has to handle, both live `v0.29` masterlists were analyzed directly:

| Metric (Live `v0.29` Snapshot) | `loot/fallout4` ([masterlist.yaml](https://github.com/loot/fallout4/blob/v0.29/masterlist.yaml)) | `loot/skyrimse` ([masterlist.yaml](https://github.com/loot/skyrimse/blob/v0.29/masterlist.yaml)) |
| :--- | ---: | ---: |
| File size / lines | 315,611 bytes (9,189 lines) | 1,122,161 bytes (30,197 lines) |
| Total `plugins:` entries | 1,141 | 3,171 |
| Regex plugin entries (containing `:\*?\|`) | 179 (0 with `dirty`, 0 with `clean`) | 455 (0 with `dirty`, 4 with `clean`) |
| `dirty` entries | 298 | 881 |
| `dirty` entries using `<<:` merge key | **298 / 298 (100%)** (`*quickClean`: 246, `*reqManualFix`: 52) | **881 / 881 (100%)** (`*quickClean`: 650, `*reqManualFix`: 231) |
| `dirty` entries with `condition:` | **0 / 298 (0%)** | **0 / 881 (0%)** |
| `clean` entries | 583 (0 with `condition:`) | 1,415 (0 with `condition:`) |
| Total YAML anchors (`&`) / aliases (`*`) / merge keys (`<<:`) | 123 / 904 / 582 | 153 / 3,087 / 2,354 |
| Total `condition:` lines (all metadata types) | 292 | 1,646 |

#### Feature-by-Feature Engineering Comparison

| Capability | `libloot` (Custom Rust C-FFI Shim) | Pure C# (`YamlDotNet` + `System.IO.Hashing`) | Reimplementation Effort / Notes in C# |
| :--- | :--- | :--- | :--- |
| **Licensing** | `GPL-3.0-or-later` (copyleft) | `MIT` libraries + `CC0-1.0` masterlists | Major win if AutoQACNative is permissive or wants zero copyleft dependencies. |
| **Native binary & toolchain** | Requires Rust toolchain + custom `cdylib` FFI + x64 native DLL packaging | Pure managed .NET 9/10; Native AOT compatible via `YamlDotNet.Analyzers.StaticGenerator` | Zero native packaging or MSVC runtime dependencies. |
| **YAML anchors (`&`), aliases (`*`), merge keys (`<<:`)** | Handled internally (`saphyr` + `process_merge_keys` in [yaml/merge.rs](https://github.com/loot/libloot/blob/master/src/metadata/yaml/merge.rs)) | Handled natively by wrapping `new Parser(reader)` in **`new MergingParser(...)`** ([YamlDotNet MergingParser](https://github.com/aaubry/YamlDotNet/blob/master/YamlDotNet/Core/MergingParser.cs)) | **Low.** Note: `MergingParser` works cleanly with `Deserializer` (avoid `YamlStream` DOM, which can throw duplicate-key errors on overlaps). Add a small `IYamlTypeConverter` for `0x` hex `uint` and polymorphic `string \| List<LocalisedContent>`. |
| **`prelude.yaml` merging** | Built-in (`load_with_prelude` in [metadata_document.rs#L802-L952](https://github.com/loot/libloot/blob/master/src/metadata/metadata_document.rs)) | Must implement `replace_prelude` | **Trivial (~40 LOC).** `libloot` does not merge YAML ASTs; it literally finds the unquoted block-style root key `prelude:`, replaces lines up to the next root key with 2-space-indented `prelude.yaml`, and parses the combined text. Even better: both masterlists embed a complete English fallback `prelude:` block, so `prelude.yaml` is only needed for non-English translations (MO2's `lootcli` skips `prelude.yaml` altogether). |
| **Regex Plugin `name` matching** | Built-in (`regress` ECMAScript engine; [plugin_metadata.rs#L278-L309](https://github.com/loot/libloot/blob/master/src/metadata/plugin_metadata.rs)) | Implement detection (`name.IndexOfAny(":\\*?\|") >= 0`), `.ghost` trimming, `^...$` anchoring, `RegexOptions.IgnoreCase` | **Low (~30 LOC).** LOOT docs explicitly advise restricting masterlist regexes to the cross-engine common subset ([plugin.rst#L14-L20](https://github.com/loot/libloot/blob/master/docs/metadata/data_structures/plugin.rst)). Only 4 regex entries in `skyrimse` carry `clean:` data (`Particle Patch( for ENB)?\.esp`, `BolarsOathReplacer\.es(l\|p)`, `PDragonbane_Replacer\.es(l\|p)`, `Torches Ignite Oil.*\.esp`). |
| **Masterlist + userlist merging** | Built-in ([database/mod.rs#L265-L289](https://github.com/loot/libloot/blob/master/src/database/mod.rs)) | Merge exact + matching regex entries in list order, then merge `userlist.yaml` entries on top | **Low (~50 LOC).** Follow [plugin.rst#L97-L113](https://github.com/loot/libloot/blob/master/docs/metadata/data_structures/plugin.rst) merge rules (`userlist` `dirty`/`clean`/`msg` merged ahead of `masterlist`, deduplicating equal items). |
| **LOOT condition evaluation** | Built-in (`loot-condition-interpreter` v6.0.0) | Must implement recursive-descent parser & evaluator if evaluating `msg:` or future `dirty`/`clean` conditions | **Optional in Phase 1, Moderate (~400–600 LOC) for full grammar.** Zero `dirty`/`clean` entries use `condition:` today; if needed for `msg:` (e.g., `Dawnguard.esm`'s post-QAC wild-edits message), AutoQACNative can implement the EBNF grammar (`or`/`and`/`not`/parens + 13 functions; details in §3.3). |
| **Load-order sorting, BSA/BA2 asset & record overlap** | Built-in (`petgraph`, `libloadorder`, `esplugin`) | Not implemented | **Not needed for AutoQACNative**, which focuses on **Quick Auto Clean** rather than **Load Order** sorting. |

---

## 2. Masterlist & Userlist Discovery and Updates on Windows

### 2.1 Exact Local Windows Paths (Standalone LOOT, MO2, Vortex)

Verified directly from upstream source code (not secondary forums, which frequently misstate Vortex's `userlist.yaml` / `prelude.yaml` locations and pre-v0.18 LOOT layouts):

| Tool | Base Directory on Windows | `masterlist.yaml` | `userlist.yaml` | `prelude.yaml` | Primary Source |
| :--- | :--- | :--- | :--- | :--- | :--- |
| **Standalone LOOT** (v0.18–v0.29+) | `%LOCALAPPDATA%\LOOT\` (`Environment.SpecialFolder.LocalApplicationData`) | `%LOCALAPPDATA%\LOOT\games\<FolderName>\masterlist.yaml` | `%LOCALAPPDATA%\LOOT\games\<FolderName>\userlist.yaml` | `%LOCALAPPDATA%\LOOT\prelude\prelude.yaml` | [loot_paths.cpp#L33-L76](https://github.com/loot/loot/blob/master/src/gui/state/loot_paths.cpp), [game.cpp#L94-L97,L634-L639,L946-L948](https://github.com/loot/loot/blob/master/src/gui/state/game/game.cpp) |
| **Standalone LOOT** (legacy pre-v0.18 fallback) | `%LOCALAPPDATA%\LOOT\` | `%LOCALAPPDATA%\LOOT\<FolderName>\masterlist.yaml` (older SE installs used `SkyrimSE`) | `%LOCALAPPDATA%\LOOT\<FolderName>\userlist.yaml` | *(added in v0.17)* | [lootthread.cpp#L231-L235](https://github.com/ModOrganizer2/modorganizer-lootcli/blob/master/src/lootthread.cpp) |
| **Mod Organizer 2 (MO2)** built-in Sort (`lootcli.exe`) | Binary in `<MO2>\loot\lootcli.exe`; **metadata shared with standalone LOOT** (`%LOCALAPPDATA%\LOOT\`) | `%LOCALAPPDATA%\LOOT\games\<FolderName>\masterlist.yaml` | `%LOCALAPPDATA%\LOOT\games\<FolderName>\userlist.yaml` | **Not loaded by `lootcli`** (`LoadMasterlist` called directly without prelude) | [modorganizer-lootcli/src/lootthread.cpp#L119-L150,L807-L810](https://github.com/ModOrganizer2/modorganizer-lootcli/blob/master/src/lootthread.cpp) |
| **Vortex** (`gamebryo-plugin-management`) | `%APPDATA%\Vortex\` (`Environment.SpecialFolder.ApplicationData`) | `%APPDATA%\Vortex\<gameId>\masterlist\masterlist.yaml` | `%APPDATA%\Vortex\<gameId>\userlist.yaml` *(note: parent of `masterlist\`!)* | `%APPDATA%\Vortex\loot_prelude\prelude.yaml` | [masterlist.ts#L65-L67](https://github.com/Nexus-Mods/extension-plugin-management/blob/master/src/util/masterlist.ts), [UserlistPersistor.ts#L73-L75](https://github.com/Nexus-Mods/extension-plugin-management/blob/master/src/util/UserlistPersistor.ts), [autosort.ts#L84-L86,L688-L696](https://github.com/Nexus-Mods/extension-plugin-management/blob/master/src/autosort.ts) |

#### Exact Per-Game Folder Names & Repo IDs

| Target Game | LOOT / MO2 Default `<FolderName>` ([game_id.cpp#L190-L225](https://github.com/loot/loot/blob/master/src/gui/state/game/game_id.cpp)) | Vortex `<gameId>` ([autosort.ts#L647-L663](https://github.com/Nexus-Mods/extension-plugin-management/blob/master/src/autosort.ts)) | Official LOOT GitHub Repo ([game_settings.cpp#L69-L98](https://github.com/loot/loot/blob/master/src/gui/state/game/game_settings.cpp)) |
| :--- | :--- | :--- | :--- |
| Skyrim Special Edition / AE | `Skyrim Special Edition` | `skyrimse` | `loot/skyrimse` |
| Skyrim VR | `Skyrim VR` | `skyrimvr` | `loot/skyrimse` *(Vortex & LOOT share `skyrimse`)* |
| Fallout 4 | `Fallout4` | `fallout4` | `loot/fallout4` |
| Fallout 4 VR | `Fallout4VR` | `fallout4vr` | `loot/fallout4` *(LOOT & Vortex share `fallout4`; MO2 `lootcli` maps `fo4vr` to `fallout4vr`)* |
| Skyrim (LE) | `Skyrim` | `skyrim` | `loot/skyrim` |
| Fallout 3 | `Fallout3` | `fallout3` | `loot/fallout3` |
| Fallout: New Vegas | `FalloutNV` | `falloutnv` | `loot/falloutnv` |
| Oblivion | `Oblivion` | `oblivion` | `loot/oblivion` |
| Oblivion Remastered | `Oblivion Remastered` | `oblivionremastered` | `loot/oblivion` *(LOOT & Vortex)* |
| Starfield | `Starfield` | `starfield` | `loot/starfield` |

**Important discovery caveats:**
- **Custom LOOT folders (`settings.toml`):** Standalone LOOT and MO2's `lootcli` store custom game instances in `%LOCALAPPDATA%\LOOT\settings.toml` (`[[games]]` array with `gameId`, `folder`, `path`, `masterlistSource`, plus top-level `preludeSource`). Reading `settings.toml` allows AutoQACNative to discover non-default game folders if a user configured multiple profiles in LOOT.
- **Vortex branch lag:** As of December 2026, Vortex's `extension-plugin-management` still pins `LOOT_LIST_REVISION = 'v0.26'` ([masterlist.ts#L4](https://github.com/Nexus-Mods/extension-plugin-management/blob/master/src/util/masterlist.ts)), whereas standalone LOOT uses `v0.29`. When discovering local files, prefer standalone LOOT/MO2 (`%LOCALAPPDATA%\LOOT\games\...`) or AutoQACNative's own `v0.29` cache over Vortex's `v0.26` copy, while still respecting a user's `userlist.yaml` from their active mod manager if desired.

### 2.2 Direct GitHub Downloads, Branch Conventions & Caching

Modern LOOT ([update_masterlist_task.cpp#L58-L143](https://github.com/loot/loot/blob/master/src/gui/qt/tasks/update_masterlist_task.cpp)), MO2's `lootcli` ([lootthread.cpp#L777](https://github.com/ModOrganizer2/modorganizer-lootcli/blob/master/src/lootthread.cpp)), and Vortex ([masterlist.ts#L7-L11](https://github.com/Nexus-Mods/extension-plugin-management/blob/master/src/util/masterlist.ts)) **all fetch masterlists via plain HTTPS GET from `raw.githubusercontent.com`** — Git / `libgit2` is no longer used.

- **Branch / Version Convention:** LOOT masterlist repositories do **not** have a `master` or `main` branch (`master` returns HTTP 404). Branches correspond to **metadata syntax versions** so breaking YAML/condition syntax additions never break older parsers:
  - `loot/skyrimse` branches: `v0.10`, `v0.13`, `v0.14`, `v0.15`, `v0.17`, `v0.18`, `v0.21`, `v0.26`, **`v0.29`** (default)
  - `loot/fallout4` branches: `v0.8`, `v0.10`, `v0.13`, `v0.14`, `v0.15`, `v0.17`, `v0.18`, `v0.21`, `v0.26`, **`v0.29`** (default)
  - `loot/prelude` branches: `v0.17`, `v0.18`, `v0.21`, `v0.26`, **`v0.29`** (default)
- **Canonical Direct HTTPS URLs (`v0.29`):**
  - Skyrim SE / AE / VR: `https://raw.githubusercontent.com/loot/skyrimse/v0.29/masterlist.yaml`
  - Fallout 4 / VR: `https://raw.githubusercontent.com/loot/fallout4/v0.29/masterlist.yaml`
  - Prelude (optional for English-only): `https://raw.githubusercontent.com/loot/prelude/v0.29/prelude.yaml`
  - Constructed identically to LOOT's `getDefaultMasterlistUrl()` ([game_settings.cpp#L102-L105](https://github.com/loot/loot/blob/master/src/gui/state/game/game_settings.cpp), [game_settings.h#L36](https://github.com/loot/loot/blob/master/src/gui/state/game/game_settings.h)) and `DEFAULT_PRELUDE_SOURCE` ([loot_settings.cpp#L767-L769](https://github.com/loot/loot/blob/master/src/gui/state/loot_settings.cpp)).
- **Recommended Offline / Cache Strategy for AutoQACNative:**
  1. **Pin the schema branch** in AutoQACNative (`v0.29`) to match the parser version; bump only when adopting a new metadata syntax revision.
  2. **Never overwrite LOOT's or Vortex's own files.** Store AutoQACNative's downloaded cache in its own local app-data folder (e.g., `%LOCALAPPDATA%\AutoQACNative\loot\v0.29\<repo>\masterlist.yaml` + sidecar metadata storing the HTTP `ETag` and `LastCheckedUtc`).
  3. **Use HTTP conditional GET (`If-None-Match`):** `raw.githubusercontent.com` serves SHA-256 `ETag` headers (e.g., `ETag: "7cc6b5e6..."`) and `Cache-Control: max-age=300`, enabling zero-body `304 Not Modified` update checks. Throttle background checks (e.g., 30 minutes to 24 hours).
  4. **Graceful offline fallback chain:**
     1. AutoQACNative cached `masterlist.yaml` (if present and fresher than local LOOT, or refreshed online)
     2. Read-only discovery of local LOOT / MO2 (`%LOCALAPPDATA%\LOOT\games\<FolderName>\masterlist.yaml`) or Vortex (`%APPDATA%\Vortex\<gameId>\masterlist\masterlist.yaml`)
     3. Optional bundled `CC0-1.0` snapshot shipped with AutoQACNative releases so first-run offline users still get baseline metadata.
  5. **Always layer local `userlist.yaml` (read-only)** if found under LOOT/MO2 or Vortex so user overrides are respected.

---

## 3. Dirty-Plugin & Cleaning Metadata Schema

All rules below are verified against `loot/libloot` `v0.29.8` documentation ([docs/metadata/](https://github.com/loot/libloot/tree/master/docs/metadata)) and Rust implementation ([src/metadata/](https://github.com/loot/libloot/tree/master/src/metadata)).

### 3.1 Cleaning Data (`dirty` and `clean`), Messages (`msg`), Localisation, and Plugin Matching

#### `dirty` and `clean` (`PluginCleaningData`)

Source: [cleaning.rst](https://github.com/loot/libloot/blob/master/docs/metadata/data_structures/cleaning.rst), [plugin_cleaning_data.rs](https://github.com/loot/libloot/blob/master/src/metadata/plugin_cleaning_data.rs), [yaml/parse.rs#L141-L150](https://github.com/loot/libloot/blob/master/src/metadata/yaml/parse.rs).

Both `dirty` and `clean` on a **Plugin** entry are YAML sequences (unordered sets) of **Cleaning Data** maps:

| Key | YAML Type | Required | Used In | Semantics & Defaults |
| :--- | :--- | :---: | :--- | :--- |
| `crc` | Unsigned 32-bit integer (`0x` hex) | **Yes** | `dirty`, `clean` | CRC-32 checksum of the **Plugin** file on disk (pre-clean CRC for `dirty`; verified clean CRC for `clean`). Spec recommends 8-digit `0x`-prefixed hex (`0x3DF62ABC`); `libloot` accepts any YAML integer fitting in `u32` and emits `0x{:08X}`. |
| `util` | String (CommonMark) | **Yes** | `dirty`, `clean` | Utility name/version/Markdown link used to check or clean the **Plugin** (e.g., `'[FO4Edit v4.1.5q](https://www.nexusmods.com/fallout4/mods/2737)'`). Case-sensitive for equality. |
| `detail` | String **or** Localised Content list | No | `dirty` *(parsed on both; spec notes only used when dirty)* | Additional CommonMark message/instructions. If a list, at least one entry must have `lang: en`. Defaults to empty. |
| `itm` | Unsigned 32-bit integer | No | `dirty` *(unused/0 in `clean`)* | Count of **ITM** records. Defaults to `0`. |
| `udr` | Unsigned 32-bit integer | No | `dirty` *(unused/0 in `clean`)* | Count of **UDR** (deleted reference) records. Defaults to `0`. |
| `nav` | Unsigned 32-bit integer | No | `dirty` *(unused/0 in `clean`)* | Count of deleted navmeshes. Defaults to `0`. |
| `condition` | Condition string | No | `dirty`, `clean` | **Added in metadata syntax `v0.29` (2026-02-04)** ([changelog.rst#L13-L15](https://github.com/loot/libloot/blob/master/docs/metadata/changelog.rst)). If present, entry is used only when the condition evaluates to `true`. |

> **Important behavioral note:** `libloot` itself does **not** filter `dirty` or `clean` entries by the installed **Plugin**'s CRC ([database/mod.rs#L265-L289](https://github.com/loot/libloot/blob/master/src/database/mod.rs)). It returns all condition-passing `PluginCleaningData` items for the **Plugin**, and the calling application compares the **Plugin**'s computed CRC-32 against each entry's `crc`.

#### Messages (`msg`) and Localised Content (`lang` / `text`)

Source: [message.rst](https://github.com/loot/libloot/blob/master/docs/metadata/data_structures/message.rst), [localised_content.rst](https://github.com/loot/libloot/blob/master/docs/metadata/data_structures/localised_content.rst).

| Key | YAML Type | Required | Semantics |
| :--- | :--- | :---: | :--- |
| `type` | Enum string | **Yes** | One of `say` (note/info), `warn` (warning), or `error` (critical error). |
| `content` | String **or** Localised Content list | **Yes** | CommonMark string (treated as `lang: en`) or list of `{ lang, text }` maps (must include `en`). Note: the historical `str` key was renamed to `text` in syntax `v0.10` (2016). |
| `condition` | Condition string | No | Message is shown only if omitted or evaluates to `true`. |
| `subs` | String list | No | CommonMark substitution arguments injected into zero-indexed placeholders `{0}`, `{1}`, ... (switched from `%1%` in syntax `v0.21`). |

**Localised Content (`lang` / `text`) and Language Fallback Rules:**
- `lang` uses POSIX/XPG locale format `ll` or `ll_CC` (ISO 639-1 + optional ISO 3166 country code, e.g., `en`, `de`, `pt_BR`, `zh_CN`). `prelude.yaml` currently provides 19 locales (`en`, `bg`, `da`, `de`, `es`, `fi`, `fr`, `it`, `ja`, `ko`, `pl`, `pt_BR`, `pt_PT`, `ru`, `sv`, `ta`, `tr_TR`, `uk_UA`, `zh_CN`).
- Lookup order ([message.rst#L47-L66](https://github.com/loot/libloot/blob/master/docs/metadata/data_structures/message.rst)):
  1. Exact match on `lang`.
  2. Close match: if requested locale is `ll_CC`, match `ll` (do **not** match another regional variant like `ll_XX`); if requested code is `ll`, match first `ll_*`.
  3. Fallback to first `en` entry.

#### Plugin `name` Matching & Merging

Source: [plugin.rst](https://github.com/loot/libloot/blob/master/docs/metadata/data_structures/plugin.rst), [file_structure.rst](https://github.com/loot/libloot/blob/master/docs/metadata/file_structure.rst), [plugin_metadata.rs#L219-L309](https://github.com/loot/libloot/blob/master/src/metadata/plugin_metadata.rs), [metadata_document.rs#L421-L442](https://github.com/loot/libloot/blob/master/src/metadata/metadata_document.rs).

- **`.ghost` stripping:** Trailing `.ghost` suffix (Wrye Bash ghosted plugins) is stripped before matching (except for OpenMW).
- **Exact vs. Regex detection:** A `name` value is treated as a regular expression **if and only if** it contains at least one character from the 5-character set **`: \ * ? |`**. Otherwise it is an exact **Plugin** filename matched case-insensitively (Unicode-aware via `unicase`).
- **Regex semantics:** Regex plugin names are wrapped in `^...$`, matched case-insensitively and Unicode-aware, using modified ECMAScript syntax (`regress` crate with `i` + `u` flags; capturing groups are rewritten to non-capturing internally).
- **Entry merging:** Non-regex plugin entries must be unique within a document, whereas multiple regex entries may match the same **Plugin** (alongside an exact entry). `libloot` starts with the exact match (if any), merges all matching regex entries in document order, and then merges `masterlist` into `userlist` (`user_metadata.merge_metadata(&masterlist_metadata)` in [database/mod.rs#L277](https://github.com/loot/libloot/blob/master/src/database/mod.rs)), deduplicating equal `dirty`/`clean` structs and appending `msg` lists.

### 3.2 Cleaning Anchors in `prelude.yaml` vs. Masterlist Embedded Fallbacks

Both `loot/fallout4` and `loot/skyrimse` define two cleaning merge anchors in their embedded `prelude:` blocks ([fallout4#L214-L220](https://github.com/loot/fallout4/blob/v0.29/masterlist.yaml), [skyrimse#L215-L221](https://github.com/loot/skyrimse/blob/v0.29/masterlist.yaml)) and in [loot/prelude/prelude.yaml#L2173-L2256](https://github.com/loot/prelude/blob/v0.29/prelude.yaml):

- **`&quickClean`**: Supplies default `util` (overridden in 100% of dirty entries by the exact xEdit version string) and a localized `detail` linking to the xEdit *Three Easy Steps to clean Mods* guide.
- **`&reqManualFix`**: Supplies default `util` and a localized `detail` warning against mods containing **deleted navmeshes** and linking to the manual navmesh deletion fix tutorial.
- **No `&doNotClean` anchor exists for Skyrim SE or Fallout 4:** Only Oblivion's `&doNotCleanOBME` exists in `prelude.yaml`. In both `loot/fallout4` (2 occurrences) and `loot/skyrimse` (12 occurrences), "Do Not Clean" notes are **YAML comments** (`# Do not clean - ITMs are intentional...`) attached to plugins that intentionally omit `dirty:` (or carry a `clean:` entry like German USSEP `0xB3AB07FD` at [skyrimse#L2088-L2092](https://github.com/loot/skyrimse/blob/v0.29/masterlist.yaml)). Consequently, **LOOT masterlists cannot serve as the source of truth for AutoQACNative's Skip List**.

### 3.3 Condition Grammar Reference (If Evaluating `msg:` or Future `dirty`/`clean` Conditions)

Source: [conditions.rst](https://github.com/loot/libloot/blob/master/docs/metadata/conditions.rst).

- **Grammar:** Boolean expressions with C-style precedence (`not` > `and` > `or`) and parentheses `(...)`; whitespace includes spaces, tabs, CR, and LF (`v0.26+`).
- **Functions (13 total):**
  - Filesystem / active state: `file(path|regex)`, `file_size(path, size)`, `readable(path)`, `active(path|regex)`, `many(regex)`, `many_active(regex)`, `is_master(path)`, `is_executable(path)`
  - Checksum: `checksum(path, hex_without_0x)`
  - Version / header inspection: `version(path, op, ver)`, `product_version(path, op, ver)`, `filename_version(regex_path, op, ver)`, `description_contains(path, regex)` (Note: `v0.29` introduced the preferred `(path, op, ver)` order and deprecated `(path, ver, op)`; both are valid in `v0.29`, and missing versions now always evaluate to `false`.)
- **Empirical frequency in `v0.29` masterlists:**
  - `loot/fallout4`: `active` (239), `version` (83), `file` (67), `checksum` (53), `many` (41), `readable` (26), `many_active` (2).
  - `loot/skyrimse`: `active` (2,101), `is_master` (383), `file` (366), `checksum` (217), `version` (123), `many` (74), `product_version` (37), `readable` (33).
- **Subtlety in regex paths:** Only the **filename** component of a `regular_expression_path` is a regex (triggered by `:\*?|`, anchored `^...$`, using `/` separators); directory prefixes are literal paths relative to the **Target Game**'s `Data` directory (e.g., `../Fallout4.exe` resolves to the game root). Condition regexes use Rust `regex` (modified Perl) syntax rather than ECMAScript.

### 3.4 Official Master & DLC Annotations: `loot/fallout4` vs. `loot/skyrimse` (`v0.29`)

Verified directly from [loot/fallout4 (`v0.29`)](https://github.com/loot/fallout4/blob/v0.29/masterlist.yaml) (lines 614–833) and [loot/skyrimse (`v0.29`)](https://github.com/loot/skyrimse/blob/v0.29/masterlist.yaml) (lines 925–1400):

#### Fallout 4 Official Masters, DLCs & Next-Gen Base-Game CC (`loot/fallout4`, `v0.29`)

| Plugin | Annotation | Anchor / Util | Build Coverage & CRCs | ITM / UDR / NAV | Notes |
| :--- | :--- | :--- | :--- | :--- | :--- |
| **`Fallout4.esm`** | **Absent** (0 entries in file) | — | — | — | Not listed under `plugins:` at all. |
| **`DLCRobot.esm`** | **`dirty`** (3 entries) | `*quickClean` (`FO4Edit v4.1.5q`) | **v1.11.221.0 only**: Steam `0x6462841A`, Gamepass `0xC91F9230`, Epic `0x8287509F` | 51 ITM (50 Epic), 38 UDR, **1 NAV** | Uses `*quickClean` despite `nav: 1`. |
| **`DLCworkshop01.esm`** | **`dirty`** (3 entries) | `*quickClean` (`FO4Edit v4.1.5q`) | **v1.11.221.0 only**: Steam `0x95CE281B`, Gamepass `0x24BB840E`, Epic `0x7EECAA24` | 3 ITM, 0 UDR, 0 NAV | — |
| **`DLCCoast.esm`** | **`dirty`** (3 entries) | `*quickClean` (`FO4Edit v4.1.5q`) | **v1.11.221.0 only**: Steam `0xF1F28026`, Gamepass `0xFF82DDC0`, Epic `0xED6F86B8` | 83 ITM, 86 UDR, 0 NAV | — |
| **`DLCworkshop02.esm`** | **`clean`** (3 entries) | `FO4Edit v4.1.5q` | **v1.11.221.0 only**: Steam `0x83ABC821`, Gamepass `0x537C3844`, Epic `0x31F7E92C` | Clean | Explicitly verified **clean** — no `dirty:` entry. |
| **`DLCworkshop03.esm`** | **`dirty`** (3 entries) | `*quickClean` (`FO4Edit v4.1.5q`) | **v1.11.221.0 only**: Steam `0xE0089FBB`, Gamepass `0xD21220D5`, Epic `0x497AEF73` | 20 ITM, 10 UDR, 0 NAV | — |
| **`DLCNukaWorld.esm`** | **`dirty`** (3 entries) | `*quickClean` (`FO4Edit v4.1.5q`) | **v1.11.221.0 only**: Steam `0x43D25C56`, Gamepass `0xD6AFA81A`, Epic `0x41894183` | 193 ITM, 418 UDR, **7 NAV** | Uses `*quickClean` despite `nav: 7`; also tagged `Relev`. |
| **`DLCUltraHighResolution.esm`** | **`clean`** (1 entry) | `FO4Edit v4.1.5f` | `0x9B2A2AAC` | Clean | Explicitly verified **clean**. |
| **Next-Gen Base-Game CC** (9 plugins under `## Base Game ##`, lines 772–827) | **6 `clean`**, **3 `dirty`** | `FO4Edit v4.1.5q` (`*quickClean` for dirty) | Single CRC per plugin | Dirty: `ccOTMFO4001-Remnants.esl` (2 ITM, `0xED4E6F26`), `ccbgsfo4046-tescan.esl` (10 ITM, `0x38E253E7`), `ccbgsfo4115-x02.esl` (7 ITM, `0x1DF0B20D`) | Clean: `ccbgsfo4096-as_enclave.esl`, `ccFSVFO4007-Halloween.esl`, `ccbgsfo4116-heavyflamer.esl`, `ccbgsfo4044-hellfirepowerarmor.esl`, `ccSBJFO4003-Grenade.esl`, `ccbgsfo4110-ws_enclave.esl`. Regex `cc[A-Z]{3}F(O\|0)4[0-9]{3}.*\.es(l\|m)` assigns `*ccGroup`. Across all 173 literal CC entries: 27 `dirty`, 146 `clean`. |

#### Skyrim SE / AE Official Masters, DLCs & Base-Game CC (`loot/skyrimse`, `v0.29`)

| Plugin | Annotation | Anchor / Util | Build Coverage & CRCs | ITM / UDR / NAV | Notes |
| :--- | :--- | :--- | :--- | :--- | :--- |
| **`Skyrim.esm`** | Entry present (`group: *mainGroup`), **no `dirty`/`clean`** | — | — | — | Explicit entry at line 927, no cleaning blocks. |
| **`Update.esm`** | **`dirty`** (10 entries) | `*quickClean` (`SSEEdit v4.0.4`–`v4.1.5q`, `TES5VREdit v4.1.5n`) | **10 builds**: Steam `1.5.97` (`0x17AB5E20`), `1.6.640`, `1.6.1130.0`, `1.6.1170.0` (`0xE6BA88BB`), `1.7.9900.0`, `1.7.104.0` (`0x2207CF03`), GOG `1.6.659`, `1.6.1179.0`, EGS `1.6.678`, VR `1.4.15.0` | 232–476 ITM, 91–93 UDR, 0–6 NAV (varies by build) | Uses `*quickClean` despite `nav: 3`–`6`. |
| **`Dawnguard.esm`** | **`dirty`** (10 entries) **+ conditional `msg`** | `*quickClean` + `*wildEdits` `msg` (`type: say`) | **10 builds** (same matrix as `Update.esm`: `1.5.97` `0xCC81E5D8` through `1.7.104.0` `0x6CEC879A`, GOG, EGS, VR) | 766–853 ITM, 82 UDR, 57–59 NAV | Conditional `msg` fires on 5 **post-QAC CRCs** (`checksum("Dawnguard.esm", ADFC1487)` etc.) when `not active("unofficial skyrim special edition patch.esp")`, linking to Appendix B manual wild-edits guide. |
| **`HearthFires.esm`** | **`dirty`** (10 entries) | `*quickClean` | **10 builds** (`1.5.97` `0xBAD9393A` through `1.7.104.0` `0x1EABC985`, GOG, EGS, VR) | 220–256 ITM, 11 UDR, 5 NAV | Uses `*quickClean` despite `nav: 5`. |
| **`Dragonborn.esm`** | **`dirty`** (10 entries) **+ conditional `msg`** | `*quickClean` + `*patch3rdParty` `msg` | **10 builds** (`1.5.97` `0x0EB10E82` through `1.7.104.0` `0xE4A4F6EA`, GOG, EGS, VR) | 81–142 ITM, 8 UDR, 1 NAV | Uses `*quickClean` despite `nav: 1`. Conditional `msg` checks NIF checksum for JS Dragon Claws Amethyst patch. |
| **`SkyrimVR.esm`** | **`dirty`** (1 entry) | `*quickClean` (`TES5VREdit v4.1.5n`) | VR `1.4.15.0` (`0xD36F5D34`) | 6 ITM, 0 UDR, 0 NAV | — |
| **AE Base-Game CC & Resource Pack** (5 plugins under `### Base Game ###`, lines 1268–1338) | **3 `dirty`**, **2 `clean`** | `*quickClean` (`SSEEdit v4.0.4c` / `v4.1.5d` / `v4.1.5q`) | Multi-build CRCs per plugin (pre-1.6.1170 + 1.6.1170/1.7.9900/1.7.104) | Dirty: `ccbgssse001-fish.esm` (3 ITM, 4 UDR), `ccqdrsse001-survivalmode.esl` (1 ITM), `ccbgssse025-advdsgs.esm` (3 ITM) | Clean: `ccbgssse037-curios.esl`, `_ResourcePack.esl`. Regex `cc[a-z]{3}sse\d{3}[-_]\w+\.es[lm]` assigns `*ccGroup`. Across all 79 literal CC entries: 41 `dirty`, 38 `clean`. |

#### Key Differences & Design Implications for AutoQACNative

1. **Historical build retention differs sharply:** `loot/skyrimse` retains 10 historical/storefront CRCs per official master (supporting SE `1.5.97` downgraders alongside AE `1.6.x`/`1.7.x`, GOG, EGS, and VR), whereas `loot/fallout4` (`v0.29`) retains **only `v1.11.221.0`** CRCs for Steam, Gamepass, and Epic. Users running downgraded Fallout 4 (`v1.10.163`) will **not** match any `dirty` or `clean` CRC in `loot/fallout4/v0.29`! AutoQACNative must represent cleaning metadata lookup as a 3-state result: `KnownDirty`, `KnownClean`, or `Unknown` — never equating `Unknown` with `Clean`.
2. **Official masters with `nav > 0` still use `*quickClean`, not `*reqManualFix`:** Both masterlists intentionally annotate official masters that contain deleted navmeshes (`DLCRobot.esm`, `DLCNukaWorld.esm`, `Update.esm`, `Dawnguard.esm`, `HearthFires.esm`, `Dragonborn.esm`) with `<<: *quickClean` rather than `<<: *reqManualFix`. AutoQACNative should therefore distinguish between the anchor/`detail` text and the raw `nav > 0` integer when displaying **Cleaning Report** warnings (since **Quick Auto Clean** itself does not automatically repair deleted navmeshes in official masters the same way it strips **ITM**s / repairs **UDR**s).
3. **FO4 `DLCworkshop02.esm` & `DLCUltraHighResolution.esm` are clean out of the box:** Unlike Skyrim SE's four official masters (all dirty), Fallout 4 has two official DLC masters explicitly annotated `clean:` in LOOT. AutoQACNative can skip already-verified `KnownClean` CRCs in a **Cleaning Queue** (or surface "Verified clean by LOOT" in a **Dry Run**).

---

## 4. CRC-32 Calculation Specification

### 4.1 Exact Algorithm & Byte Scope Used by LOOT

Verified directly in both `loot/libloot` ([src/plugin/mod.rs#L383-L398](https://github.com/loot/libloot/blob/master/src/plugin/mod.rs)) and `loot/loot-condition-interpreter` ([src/function/eval.rs#L194-L218](https://github.com/loot/loot-condition-interpreter/blob/master/src/function/eval.rs)):

```rust
fn calculate_crc(path: &Path) -> std::io::Result<u32> {
    let file = File::open(path)?;
    let mut reader = BufReader::new(file);
    let mut hasher = crc32fast::Hasher::new();

    let mut buffer = reader.fill_buf()?;
    while !buffer.is_empty() {
        hasher.write(buffer);
        let length = buffer.len();
        reader.consume(length);
        buffer = reader.fill_buf()?;
    }

    Ok(hasher.finalize())
}
```

- **Algorithm:** Standard **IEEE 802.3 / ISO 3309 / ITU-T V.42 / zlib CRC-32** via [`crc32fast`](https://docs.rs/crc32fast/latest/crc32fast/) (polynomial `0x04C11DB7`, reflected `0xEDB88320`, initial value `0xFFFFFFFF`, reflected input & output, final XOR `0xFFFFFFFF`; test vector `"123456789"` -> `0xCBF43926`).
- **Byte Scope:** **Every raw byte of the Plugin file on disk** from offset `0` to EOF (no record parsing, no header exclusion, no decompression). Note that ghosted plugins (`Foo.esp.ghost`) are hashed on their actual file bytes on disk while their logical **Plugin** name has `.ghost` stripped.

### 4.2 Exact Compatibility with .NET 9/10 `System.IO.Hashing.Crc32`

- **Algorithm match:** `System.IO.Hashing.Crc32` implements the **exact same IEEE 802.3 / ITU-T V.42 CRC-32** algorithm ([Microsoft Learn — Crc32 Class](https://learn.microsoft.com/en-us/dotnet/api/system.io.hashing.crc32)).
- **NuGet packaging:** `System.IO.Hashing` is an **out-of-band** NuGet package on both .NET 9 and .NET 10 (`<PackageReference Include="System.IO.Hashing" Version="9.*" />` or `10.*`); it is not included in-box in `Microsoft.NETCore.App`.
- **CRITICAL Endianness Pitfall:** Per [Microsoft Learn](https://learn.microsoft.com/en-us/dotnet/api/system.io.hashing.crc32), `Crc32.Hash(...)` and `Crc32.GetCurrentHash()` emit bytes in **Little-Endian** order so the CRC residue property holds (e.g., `0x2144DF1C` is emitted as `{ 0x1C, 0xDF, 0x44, 0x21 }`). Converting `GetCurrentHash()` directly via `Convert.ToHexString(...)` reverses the byte order and will **never** match LOOT CRCs!
- **Correct .NET 9/10 streaming implementation:** Always extract the numeric value with **`GetCurrentHashAsUInt32()`** (or `Crc32.HashToUInt32(ReadOnlySpan<byte>)`):

```csharp
using System.IO.Hashing;

public static async Task<uint> ComputeLootCrc32Async(string pluginPath, CancellationToken ct = default)
{
    var crc32 = new Crc32();
    await using var stream = new FileStream(
        pluginPath,
        FileMode.Open,
        FileAccess.Read,
        FileShare.Read,
        bufferSize: 65536,
        useAsync: true);

    await crc32.AppendAsync(stream, ct);
    return crc32.GetCurrentHashAsUInt32(); // Matches LOOT's u32 directly; format as $"0x{crc:X8}"
}
```

### 4.3 Representation & Matching Rules

| Context | Format in LOOT | Parsing / Matching Rule |
| :--- | :--- | :--- |
| YAML `dirty` / `clean` `crc` | Unquoted YAML integer, conventionally 8-digit uppercase hex with `0x` prefix (`crc: 0x6462841A`; 100% of all 881 FO4 and 2,296 SSE entries follow `^0x[0-9A-Fa-f]{8}$`) | Parse into `uint` (`UInt32`), accepting both `0x`-prefixed hex and plain decimal integers; compare by exact `uint` equality (`computedCrc == entry.Crc`). |
| Condition `checksum(path, hex)` | Unquoted bare hexadecimal digits **without** `0x` prefix (e.g., `checksum("Dawnguard.esm", ADFC1487)`) | Parse with `uint.Parse(token, NumberStyles.HexNumber, CultureInfo.InvariantCulture)`; compare by exact `uint` equality. |
| UI / **Cleaning Report** display | Uppercase 8-digit zero-padded hex | `$"0x{crc:X8}"` (or `$"{crc:X8}"` for bare display, matching LOOT UI). |

---

## 5. Primary Source Citations

- **libloot repository, Cargo workspace, C++ `cxx` wrapper, & releases:**
  - https://github.com/loot/libloot
  - https://github.com/loot/libloot/blob/master/Cargo.toml
  - https://github.com/loot/libloot/blob/master/cpp/Cargo.toml
  - https://github.com/loot/libloot/blob/master/cpp/CMakeLists.txt
  - https://github.com/loot/libloot/releases/tag/0.29.8
  - https://github.com/loot/loot-api-c (archived C wrapper)
  - https://crates.io/crates/libloot
- **libloot metadata syntax specification & Rust implementation:**
  - https://github.com/loot/libloot/blob/master/docs/metadata/data_structures/cleaning.rst
  - https://github.com/loot/libloot/blob/master/docs/metadata/data_structures/plugin.rst
  - https://github.com/loot/libloot/blob/master/docs/metadata/data_structures/message.rst
  - https://github.com/loot/libloot/blob/master/docs/metadata/data_structures/localised_content.rst
  - https://github.com/loot/libloot/blob/master/docs/metadata/conditions.rst
  - https://github.com/loot/libloot/blob/master/docs/metadata/file_structure.rst
  - https://github.com/loot/libloot/blob/master/docs/metadata/changelog.rst
  - https://github.com/loot/libloot/blob/master/src/metadata/metadata_document.rs
  - https://github.com/loot/libloot/blob/master/src/metadata/yaml/merge.rs
  - https://github.com/loot/libloot/blob/master/src/metadata/yaml/parse.rs
  - https://github.com/loot/libloot/blob/master/src/metadata/plugin_cleaning_data.rs
  - https://github.com/loot/libloot/blob/master/src/metadata/plugin_metadata.rs
  - https://github.com/loot/libloot/blob/master/src/database/mod.rs
  - https://github.com/loot/libloot/blob/master/src/plugin/mod.rs
- **Condition interpreter & transitive `esplugin` license:**
  - https://github.com/loot/loot-condition-interpreter/blob/master/Cargo.toml
  - https://github.com/loot/loot-condition-interpreter/blob/master/ffi/Cargo.toml
  - https://github.com/loot/loot-condition-interpreter/blob/master/src/function/eval.rs
  - https://github.com/Ortham/esplugin/blob/master/Cargo.toml
- **Official CC0-1.0 masterlists & prelude (`v0.29`):**
  - https://github.com/loot/fallout4/blob/v0.29/masterlist.yaml
  - https://github.com/loot/skyrimse/blob/v0.29/masterlist.yaml
  - https://github.com/loot/prelude/blob/v0.29/prelude.yaml
- **Windows discovery paths & HTTP update behavior (LOOT, MO2 `lootcli`, Vortex):**
  - https://github.com/loot/loot/blob/master/src/gui/state/loot_paths.cpp
  - https://github.com/loot/loot/blob/master/src/gui/state/game/game.cpp
  - https://github.com/loot/loot/blob/master/src/gui/state/game/game_id.cpp
  - https://github.com/loot/loot/blob/master/src/gui/state/game/game_settings.h
  - https://github.com/loot/loot/blob/master/src/gui/state/game/game_settings.cpp
  - https://github.com/loot/loot/blob/master/src/gui/state/loot_settings.cpp
  - https://github.com/loot/loot/blob/master/src/gui/qt/tasks/update_masterlist_task.cpp
  - https://github.com/ModOrganizer2/modorganizer-lootcli/blob/master/src/lootthread.cpp
  - https://github.com/ModOrganizer2/modorganizer-lootcli/blob/master/src/game_settings.cpp
  - https://github.com/Nexus-Mods/extension-plugin-management/blob/master/src/util/masterlist.ts
  - https://github.com/Nexus-Mods/extension-plugin-management/blob/master/src/util/UserlistPersistor.ts
  - https://github.com/Nexus-Mods/extension-plugin-management/blob/master/src/autosort.ts
- **.NET libraries (`YamlDotNet`, `System.IO.Hashing.Crc32`):**
  - https://github.com/aaubry/YamlDotNet
  - https://www.nuget.org/packages/YamlDotNet
  - https://learn.microsoft.com/en-us/dotnet/api/system.io.hashing.crc32
  - https://www.nuget.org/packages/System.IO.Hashing
