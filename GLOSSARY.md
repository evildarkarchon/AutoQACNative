# AutoQACNative

Domain language for AutoQACNative, an automated Bethesda plugin cleaning engine and desktop workflow modeled on xEdit's Quick Auto Clean procedure.

## Language

### Bethesda Modding Entities

**Target Game**:
A supported Bethesda game title (such as Skyrim SE/AE or Fallout 4) whose **Load Order** and **Plugins** are being analyzed or cleaned, across any store edition or installation directory.
_Avoid_: Game mode, profile

**Plugin**:
A Bethesda game data file (`.esm`, `.esp`, or `.esl`) that defines or overrides game records within a **Load Order**.
_Avoid_: Mod file, ESP (as a catch-all)

**Master**:
A **Plugin** declared as a prerequisite dependency by another **Plugin** and loaded ahead of it in the **Load Order**.
_Avoid_: Parent file, base plugin

**Load Order**:
The ordered sequence of active **Plugins** for a **Target Game**, determining which **Plugin**'s record edits take precedence on conflict.
_Avoid_: Mod list, plugin order

### Cleaning Workflow

**Quick Auto Clean (QAC)**:
The automated **Plugin**-cleaning procedure modeled on xEdit's `-quickautoclean` mode, which repairs **UDR** records, removes **ITM** records across up to three convergence passes, and reports deleted navmeshes as warnings without modifying them.
_Avoid_: Auto-clean, manual clean

**ITM (Identical to Master)**:
An override record in a **Plugin** whose contents semantically match its originating **Master** with no conflict across any intermediate loaded **Masters**, making the override redundant.
_Avoid_: Duplicate record, identical override

**ITPO (Identical to Previous Override)**:
An override record in a **Plugin** whose contents match an intermediate **Master** override rather than its originating **Master**; unlike an **ITM**, an **ITPO** is intentionally preserved by **Quick Auto Clean (QAC)**.
_Avoid_: Redundant override, winning-master ITM

**UDR (Undelete and Disable Reference)**:
A placed reference deleted by a **Plugin** that is restored to undeleted state, marked initially disabled, and repositioned below the world to prevent game crashes.
_Avoid_: Deleted reference fix, undeleted record

**Cleaning Queue**:
An ordered list of **Plugins** scheduled to be analyzed or cleaned in a single session, whether containing one **Plugin** or many.
_Avoid_: Batch list, job list

**Dry Run**:
A non-destructive execution of **Quick Auto Clean** detection against a **Plugin** or **Cleaning Queue** that produces a **Cleaning Report** without modifying files on disk.
_Avoid_: Preview mode, scan-only pass, test run

**Cleaning Report**:
The structured record of findings and outcomes (counts and identities of **ITM**s, **UDR**s, deleted navmeshes, warnings, and status) produced for a **Plugin** by a clean pass or **Dry Run**.
_Avoid_: Cleaning log, summary dump

**Hard-Blocked Master**:
A core base-game **Master** (such as `Skyrim.esm` or `Fallout4.esm`) permanently barred from automated cleaning and non-overridable by the **Skip List**.
_Avoid_: Protected master, locked master, read-only master

**Skip List**:
An overridable rule set identifying **Plugins** excluded from automated cleaning, combining read-only bundled game-specific defaults with user-defined entries and overrides.
_Avoid_: Ignore list, blacklist, exclusion list

**LOOT Cleaning Status**:
The advisory classification of a **Plugin** against LOOT's checksum-indexed cleaning metadata (`KnownDirty`, `KnownClean`, or `Unknown`), used to annotate the **Cleaning Queue** and **Cleaning Report**.
_Avoid_: Dirty flag, LOOT verdict, clean status

**Backup**:
A preserved pre-clean copy of a **Plugin** saved prior to in-place modification so the original file can be restored.
_Avoid_: Snapshot, archive copy

**Alternate Output Directory**:
An optional user-selected directory outside `Data/` where cleaned **Plugins** (or a mod-manager archive of them) are written instead of modifying `Data/` in place.
_Avoid_: Export folder, staging path, target directory

**Diagnostic Bundle**:
A shareable troubleshooting archive containing redacted application logs, configuration, environment metadata, and the latest **Cleaning Report**, always excluding **Plugin** binaries and **Backups**.
_Avoid_: Support zip, log dump, crash archive
