# AutoQACNative

AutoQACNative is a native Windows desktop application (`.NET 10` / Avalonia) that delivers xEdit **Quick Auto Clean (QAC)** parity for **Skyrim Special Edition / Anniversary Edition** (`SkyrimSE`) and **Fallout 4** (`Fallout4`) directly—without launching xEdit.

Canonical project terminology follows [`GLOSSARY.md`](GLOSSARY.md).

## Key Features

- **Native Quick Auto Clean (QAC) Parity**: Repairs **UDR (Undelete and Disable Reference)** records, removes **ITM (Identical to Master)** records across up to three convergence passes while intentionally preserving **ITPO (Identical to Previous Override)** records, and reports deleted navmeshes as warnings without modifying them.
- **Safety-First In-Place Commits**: Uses copy-first **Backups** outside `Data\` followed by atomic `File.Move(overwrite: true)` commits ([ADR-0003](docs/adr/0003-copy-first-atomic-plugin-commit.md)), protecting both Mod Organizer 2 USVFS and Vortex hardlink setups.
- **Dry Run & Cleaning Reports**: Run non-destructive **Dry Run** passes over any **Cleaning Queue** to inspect findings before touching files on disk, and review or export structured **Cleaning Reports** (`JSON`, `CSV`, plain text, or LOOT YAML).
- **Hard-Blocked Masters & Skip List**: Permanently bars **Hard-Blocked Masters** (`Skyrim.esm`, `Fallout4.esm`) from automated cleaning, backed by a customizable **Skip List** layering user rules and overrides over bundled game-specific defaults.
- **Offline-Ready LOOT Cleaning Status**: Ships with bundled `CC0-1.0` LOOT `v0.29` masterlists to classify **Plugins** (`KnownDirty`, `KnownClean`, `Unknown`), with optional read-only `userlist.yaml` layering and non-blocking launch update checks.
- **Mod Manager Friendly**: Passively detects `MO2 USVFS`, `Vortex Deployed`, `Manual Override`, and `Native` environments, supports **Alternate Output Directory** (loose **Plugins** or a flat-root mod-manager `.zip` archive), and exports redacted **Diagnostic Bundles** (always excluding **Plugin** binaries and **Backups**).

---

## Download, Installation & Safe Upgrades

### Download

Download the canonical `win-x64` release archive from [GitHub Releases](https://github.com/evildarkarchon/AutoQACNative/releases):

- `AutoQACNative-v<SemVer>-win-x64.zip` — self-contained multi-file Windows x64 build (**no separate `.NET 10` runtime installation required**).
- `SHA256SUMS.txt` — canonical SHA-256 checksum for verifying the archive.

The archive wraps a single top-level `AutoQACNative\` directory:

```text
AutoQACNative\
  AutoQACNative.exe
  LICENSE
  THIRD-PARTY-NOTICES.txt
  README.md
  assets\
    loot\
      v0.29\
        skyrimse\masterlist.yaml
        fallout4\masterlist.yaml
        snapshots.json
  <self-contained .NET 10 runtime and application binaries>
```

### Installation

1. Extract `AutoQACNative-v<SemVer>-win-x64.zip` into an independent, user-writable tools folder such as `C:\Tools\AutoQACNative\`.
2. **Do NOT extract AutoQACNative into:**
   - `C:\Program Files\` or `C:\Program Files (x86)\` (protected system directories).
   - Any **Target Game**'s `Data\` folder (AutoQACNative detects and flags this as an unsafe install location).
   - Mod Organizer 2's `mods\` folder or Vortex's Mod Staging folder (never install AutoQACNative *as a mod*).
3. Launch `AutoQACNative.exe` directly or through your mod manager (see [Mod Manager Setup](#mod-manager-setup)).

### Safe In-Place Upgrades

Shipped release archives intentionally **omit** the portable marker file (`portable` / `portable.txt`). By default, AutoQACNative stores all user data under `%LOCALAPPDATA%\AutoQACNative` (`settings.json`, `skiplist.json`, `logs\`, `reports\`, `backups\`, and `loot\`).

- **Standard install upgrade**: Close AutoQACNative, replace (or delete and re-extract) the `AutoQACNative\` application folder from the new release `.zip`, and launch again. Your `settings.json`, **Skip List**, **Cleaning Reports**, LOOT cache, and **Backups** remain intact in `%LOCALAPPDATA%\AutoQACNative`.
- **Portable mode upgrade**: Keep your `<AppDir>\userdata\` folder and `portable` / `portable.txt` marker file intact while replacing the application files around them.

---

## Windows SmartScreen & Checksum Verification (Unsigned v1 Builds)

Initial v1 builds are **unsigned** (no commercial EV code-signing certificate yet; future releases may be code-signed via SignPath Foundation). Because the binary is unsigned, Windows Defender SmartScreen may display a **"Windows protected your PC"** prompt on first launch.

Before running an unsigned build, verify that your downloaded archive matches the official `SHA256SUMS.txt` attached to the GitHub Release:

```powershell
Get-FileHash .\AutoQACNative-v<SemVer>-win-x64.zip -Algorithm SHA256
```

1. Compare the `Hash` output (case-insensitive) against the matching entry in `SHA256SUMS.txt` on the official [GitHub Releases](https://github.com/evildarkarchon/AutoQACNative/releases) page.
2. Only proceed if the SHA-256 hash matches byte-for-byte.
3. If SmartScreen prompts when launching `AutoQACNative.exe`, click **More info** and then **Run anyway**.

---

## Portable Mode & Command-Line Flags (GUI-Only)

> **Desktop GUI-only in v1:** AutoQACNative v1 is a desktop GUI application with **no headless CLI mode**. Passing unrecognized flags, duplicate options, or missing/invalid values displays a usage dialog and exits immediately with exit code `1`.

### Configuration Root (`<AppConfigRoot>`) & Portable Mode

AutoQACNative stores `settings.json`, `skiplist.json`, `logs\`, `reports\`, `backups\`, and `loot\` inside `<AppConfigRoot>`, resolved in strict precedence order:

1. `--config-dir <path>` command-line argument.
2. `AUTOQAC_CONFIG_DIR` environment variable.
3. **Portable marker next to `AutoQACNative.exe`**: create an empty file named either `portable` **or** `portable.txt` in the same folder as `AutoQACNative.exe` (both filenames are recognized to avoid Windows Explorer hidden file-extension mistakes). This resolves `<AppConfigRoot>` to `<AppDir>\userdata\`.
4. **Default**: `%LOCALAPPDATA%\AutoQACNative`.

**Fail-fast writability check:** On startup, AutoQACNative verifies that the resolved `<AppConfigRoot>` can be created and written to. If an explicitly configured or portable `<AppConfigRoot>` is not writable (for example, when placed inside `Program Files`), AutoQACNative fails fast with an actionable error dialog instead of silently falling back to `%LOCALAPPDATA%`.

### Supported Launch Arguments

Both `--option value` and `--option=value` forms are accepted (option names and game IDs are case-insensitive):

| Option | Values | Behavior |
| --- | --- | --- |
| `--game <TargetGame>` | `SkyrimSE` \| `Fallout4` | Selects the initial **Target Game** for that launch session without overwriting the saved `LastSelectedGame` preference in `settings.json` unless you switch the **Target Game** in the UI. |
| `--config-dir <path>` | Directory path | Overrides `<AppConfigRoot>` for that session (settings, **Skip List**, logs, **Cleaning Reports**, LOOT cache, and **Backups**). |

Example:

```powershell
C:\Tools\AutoQACNative\AutoQACNative.exe --game SkyrimSE --config-dir "D:\MO2\SkyrimSE\AutoQACConfig"
```

### Single-Instance Lock

AutoQACNative enforces a per-`<AppConfigRoot>` OS single-instance lock (`Local\AutoQACNative.Instance.<sha256>` on Windows). If a second instance is launched against the same `<AppConfigRoot>`, AutoQACNative displays an **Already Running** dialog asking you to close the first instance (or specify a separate `--config-dir` path) rather than silently focusing the existing window. This prevents accidentally mixing an MO2 USVFS-virtualized session with a non-USVFS desktop session.

---

## Mod Manager Setup

AutoQACNative passively classifies your runtime environment and shows a badge in the top Environment & Action Ribbon:

- **`MO2 USVFS`**: Detected in-process via loaded `usvfs_x64.dll` / `usvfs_x86.dll` (AutoQACNative never reads MO2 configuration files).
- **`Vortex Deployed`**: Detected via an existence-only check for `Data\vortex.deployment.json` (AutoQACNative never opens or parses it).
- **`Manual Override`**: Shown when a custom `Data\` path override is active in **Settings -> Paths & Output**.
- **`Native`**: Direct Steam or GOG installation with no USVFS module or Vortex deployment marker present.

AutoQACNative also resolves all bundled assets (`LICENSE`, `THIRD-PARTY-NOTICES.txt`, LOOT masterlists) strictly relative to `AppContext.BaseDirectory` rather than the process working directory (`Start in`), making it immune to launcher working-directory differences.

### Mod Organizer 2 (MO2) Setup

1. **Extract outside MO2 and `Data\`**: Extract `AutoQACNative-v<SemVer>-win-x64.zip` to an independent tools folder such as `C:\Tools\AutoQACNative\`. Do **not** extract it into the game's `Data\` folder or MO2's `mods\` folder, and **never** install AutoQACNative as a mod.
2. **Register as an MO2 executable**:
   - Click the **Executables** (gears) icon in MO2.
   - Click **+** -> **Add from file...** and browse to `C:\Tools\AutoQACNative\AutoQACNative.exe`.
3. **Configure optional Arguments**:
   - For a shared install used across multiple games, set **Arguments** to `--game SkyrimSE` (for Skyrim SE/AE) or `--game Fallout4` (for Fallout 4).
   - To keep separate settings, **Skip Lists**, **Cleaning Reports**, and **Backups** per portable MO2 instance, also pass `--config-dir "<path-to-instance-folder>\AutoQACConfig"` (quoted if the path contains spaces).
4. **Leave "Create files in mod instead of overwrite" OFF (unchecked)**:
   - Per [ADR-0003](docs/adr/0003-copy-first-atomic-plugin-commit.md), AutoQACNative copies the pre-clean **Backup** outside `Data\` first, writes the cleaned **Plugin** to a temporary file, disposes open handles, and commits via atomic `File.Move(temp, target, overwrite: true)` (`MoveFileExW` with `MOVEFILE_REPLACE_EXISTING`).
   - MO2's USVFS hooks `MoveFileExW` cleanly so the owning mod folder is updated in place with **zero `Overwrite\` pollution**, and your **Backups** stay safely outside `Data\` and `Overwrite\`.
5. **Save and launch**: Click **OK**, select **AutoQACNative** in MO2's executable dropdown, and click **Run**. Confirm the top ribbon shows the **`MO2 USVFS`** badge before running a **Dry Run** or cleaning your **Cleaning Queue**.

*(Technical note: `AutoQACNative.exe` is compiled with `<CetCompat>false</CetCompat>` to avoid Intel CET shadow-stack crashes under MO2's USVFS injection.)*

### Vortex Setup

#### In-Place Cleaning Workflow (Recommended)

1. **Extract outside Vortex and `Data\`**: Extract `AutoQACNative-v<SemVer>-win-x64.zip` to an independent folder such as `C:\Tools\AutoQACNative\` (not inside `Data\` or Vortex's Mod Staging folder).
2. **Add as a Dashboard Tool**:
   - Open Vortex -> **Dashboard** -> **Tools** -> **Add Tool** -> **New**.
   - Set **Target** to `C:\Tools\AutoQACNative\AutoQACNative.exe`.
   - *(Optional)* Set **Command Line** to `--game SkyrimSE` or `--game Fallout4`.
   - Save the tool entry.
3. **Deploy Mods first**: Always click **Deploy Mods** in Vortex before launching AutoQACNative so `Data\` reflects your active **Load Order**. AutoQACNative will show the **`Vortex Deployed`** badge when `Data\vortex.deployment.json` is detected.
4. **Run Dry Run / Clean**: Launch AutoQACNative from the Vortex Dashboard, review your **Cleaning Queue** (optionally with **Dry Run** first), and run **Clean**.
5. **Accept Vortex External Changes**: When you return to Vortex and deploy or refresh, Vortex detects the cleaned **Plugins** and displays an **External Changes** prompt. Choose **Save Changes** to apply the cleaned **Plugins** back to your Vortex staging folders.
   - Per [ADR-0003](docs/adr/0003-copy-first-atomic-plugin-commit.md), atomic `File.Move(overwrite: true)` breaks Vortex's NTFS hardlink cleanly (preserving the uncleaned baseline in Mod Staging until you confirm) while updating `LastWriteTime` naturally so **Save Changes** is Vortex's default action.

#### Alternative Workflow: Alternate Output Directory (`.zip` Override Mod)

If you prefer to keep `Data\` strictly read-only and install cleaned **Plugins** as a separate Vortex override mod:

1. In AutoQACNative, open the top ribbon's **Output & Backup Mode** popover or go to **Settings -> Paths & Output**.
2. Enable **Use Alternate Output Directory (keep Data/ strictly read-only)** and pick an output folder outside `Data\`.
3. Check **Package cleaned Plugins as a mod-manager .zip archive (flat archive root)**.
4. Run **Clean**. AutoQACNative writes `AutoQACNative_<TargetGame>_<yyyy-MM-dd_HH-mm-ss>.zip` containing only cleaned **Plugins** at the archive root (already-clean **Plugins** are omitted).
5. Install that `.zip` into Vortex as a new mod and configure it to override the original mods in your **Load Order**.

---

## Licensing (`GPL-3.0-only`), Corresponding Source & Attribution

AutoQACNative is licensed under the **GNU General Public License v3.0 only (`GPL-3.0-only`)**, matching its core Bethesda record library `Mutagen.Bethesda.*`. See [`LICENSE`](LICENSE) for the full license text.

### Corresponding Source (GPLv3 §6(d))

Corresponding source code for every release is publicly hosted on GitHub:

- **All Releases**: <https://github.com/evildarkarchon/AutoQACNative/releases>
- **Exact Release Tag (`v<SemVer>`)**: `https://github.com/evildarkarchon/AutoQACNative/releases/tag/v<SemVer>` (includes the tagged source tree and downloadable source archives)

### Third-Party Notices & Bundled Data

Every official `win-x64` release archive ships `LICENSE` and a deterministically generated `THIRD-PARTY-NOTICES.txt` next to `AutoQACNative.exe`, documenting:

- Every resolved direct and transitive runtime NuGet package (verified in CI against a `GPL-3.0-only`-compatible allowlist).
- The bundled self-contained **.NET 10 Runtime** (`MIT`, Microsoft Corporation).
- The bundled **LOOT `v0.29` masterlists** (`CC0-1.0` Public Domain Dedication), pinned in [`assets/loot/v0.29/snapshots.json`](assets/loot/v0.29/snapshots.json):
  - `loot/skyrimse` (`v0.29`) — commit `8374f45853188f9fcb2e45c5059ac93386ec5466` (`2026-11-13T01:56:58Z`)
  - `loot/fallout4` (`v0.29`) — commit `4c7858a84bc65b34904b53c5e6252d3f6f9b1247` (`2026-11-01T11:31:15Z`)

### In-App License Viewer & Notify-Only Update Checks

In the application, open **Settings -> About & Licenses** to:

- Inspect the running version, build metadata, and **Corresponding Source (GitHub)** link for the exact release tag.
- Open the bundled `LICENSE` and `THIRD-PARTY-NOTICES.txt` directly in the in-app viewer.
- Configure or run **Application Updates (Notify-Only)**. Launch update checks are throttled to once every 24 hours and can be disabled for offline operation. AutoQACNative **never** automatically downloads or self-updates executables.

---

## Nexus Mods Mirror Checklist

When mirroring an official GitHub Release to Nexus Mods, maintainers must verify every item:

- [ ] **Mirror the exact GitHub Release `.zip`**: Upload the unmodified `AutoQACNative-v<SemVer>-win-x64.zip` downloaded from the canonical GitHub Release. Never rebuild a separate archive locally for Nexus Mods.
- [ ] **Publish the exact SHA-256 checksum**: Copy the lowercase SHA-256 digest from the release's `SHA256SUMS.txt` into the Nexus Mods file description and confirm the uploaded archive hash matches.
- [ ] **Link the exact GitHub Release tag**: Include `https://github.com/evildarkarchon/AutoQACNative/releases/tag/v<SemVer>` in the Nexus Mods changelog/description.
- [ ] **Provide the GPLv3 §6(d) Corresponding Source link**: Explicitly state that AutoQACNative is licensed under `GPL-3.0-only` and link directly to `https://github.com/evildarkarchon/AutoQACNative/releases/tag/v<SemVer>` for the exact corresponding source.
- [ ] **State signing status clearly**: For unsigned v1 builds, include the SmartScreen + `SHA256SUMS.txt` verification steps above (or note code-signing status once SignPath signing is enabled).

---

## Building, Testing & Packaging from Source

### Prerequisites

- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) (solution targets `net10.0` via [`Directory.Build.props`](Directory.Build.props); [`global.json`](global.json) configures `Microsoft.Testing.Platform`).
- Windows 10/11 (`win-x64`) for running the desktop GUI, Windows-specific integration checks, and release packaging.
- PowerShell 7 (`pwsh`) for running the license audit and release packaging scripts.

> Note: `TES5Edit/` and `Mutagen/` are strictly read-only upstream reference submodules and are not required to build the solution or run the CI test suites.

### Running Tests

> **Never pass `--no-build`** to `dotnet test` or `dotnet run`, so source changes are always compiled before execution.

Run the core, game adapter, and desktop application test projects:

```powershell
dotnet test --project tests/AutoQACNative.Core.Tests/AutoQACNative.Core.Tests.csproj
dotnet test --project tests/AutoQACNative.Games.Skyrim.Tests/AutoQACNative.Games.Skyrim.Tests.csproj
dotnet test --project tests/AutoQACNative.Games.Fallout4.Tests/AutoQACNative.Games.Fallout4.Tests.csproj
dotnet test --project tests/AutoQACNative.App.Tests/AutoQACNative.App.Tests.csproj
```

#### Parity Test Tiers (`AutoQACNative.Parity.Tests`)

This repository uses `Microsoft.Testing.Platform` with `xunit.v3.mtp-v2`, so trait filters use `--filter-trait`:

- **Tier 1 — Golden Manifest Parity (`Category=Golden`)** *(runs in CI without xEdit)*: Verifies AutoQACNative against committed JSON golden manifests captured from `SSEEdit`/`FO4Edit 4.1.5s`:
  ```powershell
  dotnet test --project tests/AutoQACNative.Parity.Tests/AutoQACNative.Parity.Tests.csproj --filter-trait "Category=Golden"
  ```
- **Tier 2 — Live Synthetic Differential Parity (`Category=Parity`)** *(opt-in local)*: Runs AutoQACNative side-by-side against local `SSEEdit`/`FO4Edit 4.1.5s` (configure via `AUTOQAC_XEDIT_PATH`, `AUTOQAC_SSEEDIT_PATH`, `AUTOQAC_FO4EDIT_PATH`, or gitignored `parity.local.json`):
  ```powershell
  dotnet test --project tests/AutoQACNative.Parity.Tests/AutoQACNative.Parity.Tests.csproj --filter-trait "Category=Parity"
  ```
- **Tier 3 — Real-Game Corpus Differential Parity (`Category=RealGameParity`)** *(opt-in local)*: Stages isolated temporary copies of installed official DLCs and configured **Plugins** without modifying your real game installation:
  ```powershell
  dotnet test --project tests/AutoQACNative.Parity.Tests/AutoQACNative.Parity.Tests.csproj --filter-trait "Category=RealGameParity"
  ```

### Running the License Audit & Packaging Locally

Audit the resolved `win-x64` runtime dependency graph for `GPL-3.0-only` compatibility and generate `THIRD-PARTY-NOTICES.txt`, then run the license-audit negative test suite:

```powershell
pwsh -NoProfile -File scripts/audit-licenses.ps1 -OutputPath artifacts/THIRD-PARTY-NOTICES.txt
pwsh -NoProfile -File scripts/test-audit-licenses.ps1
```

Build and package the canonical self-contained `win-x64` release zip and `SHA256SUMS.txt` locally:

```powershell
pwsh -NoProfile -File scripts/package-release.ps1 -Version 1.0.0 -OutputDir artifacts/release
```

This runs the license audit, publishes `AutoQACNative.App` as a self-contained multi-file `win-x64` release, verifies packaging hygiene (single `AutoQACNative\` root, bundled `LICENSE`/`THIRD-PARTY-NOTICES.txt`/`README.md`/LOOT masterlists, English-only resources, no portable marker, only AutoQACNative's own portable `.pdb` files), and writes `AutoQACNative-v1.0.0-win-x64.zip` alongside `SHA256SUMS.txt` in `artifacts/release`.
