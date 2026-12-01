# AutoQACNative

Domain language for AutoQACNative, an automated Bethesda plugin cleaning engine and desktop workflow modeled on xEdit's Quick Auto Clean procedure.

## Language

### Bethesda Modding Entities

**Target Game**:
A supported Bethesda game installation whose **Load Order** and **Plugins** are being analyzed or cleaned.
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
The automated **Plugin**-cleaning procedure modeled on xEdit's `-quickautoclean` mode, which detects and removes **ITM** records and repairs **UDR** records and deleted navmeshes.
_Avoid_: Auto-clean, manual clean

**ITM (Identical to Master)**:
An override record in a **Plugin** whose contents match its winning **Master** record identically, making the override redundant.
_Avoid_: Duplicate record, identical override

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

**Skip List**:
A rule set identifying **Plugins** excluded from automated cleaning, combining bundled game-specific exclusions with user-defined entries.
_Avoid_: Ignore list, blacklist, exclusion list

**Backup**:
A preserved pre-clean copy of a **Plugin** saved prior to in-place modification so the original file can be restored.
_Avoid_: Snapshot, archive copy
