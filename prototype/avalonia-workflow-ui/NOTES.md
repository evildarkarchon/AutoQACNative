# Prototype Notes — Avalonia Desktop Workflow & Cleaning Report UI (#11)

## Question

> How should the Avalonia desktop application present and drive the end-to-end **Quick Auto Clean** workflow?

## Variants Explored

- **Variant A — Split Workbench**: `FluentAvalonia` `NavigationView` left rail, top **Target Game** / environment ribbon, master-detail `DataGrid` + right inspector, dedicated **Cleaning Report** / **Backups** / **Skip List** / **Settings** views.
- **Variant B — Guided Stage Pipeline**: Top 4-step pipeline (`Environment → Cleaning Queue → Execute → Cleaning Report`) with sticky pre-flight footer and utility drawers.
- **Variant C — Operations Console**: Single-screen 3-pane live deck with left environment/filters/backups rail, center live queue matrix + log strip, and right always-on inspector.

## Verdict

- **Winner**: **Variant A — Split Workbench**, with the following refinements:
  1. **5-item `NavigationView` left rail** (`Clean`, `Report`, `Backups`, `Skip List`, `Settings`) + **auto-switch to `Report`** when a **Dry Run** or live clean completes (while keeping inline row progress visible in `Clean` during execution).
  2. **Single-Plugin & live log ergonomics**: Row quick-action / context menu (*Dry Run / Clean this Plugin*) alongside checkbox multi-select, plus a **collapsible bottom log drawer** (collapsed by default) pulled from Variant C.
  3. **Environment & Output controls**: Compact top ribbon (`Target Game`, detected install + MO2/Vortex/Manual badge, clickable **Output / Backup** pill opening a quick popover for In-Place vs. **Alternate Output Directory** / `.zip`), with full path configuration mirrored in **Settings**.
  4. **LOOT strictly advisory; on-disk QAC counts authoritative**: LOOT `userlist.yaml` load failures and metadata/fetch anomalies stay in a quiet sidebar footer indicator/tooltip (never a high-priority top warning banner). The **Cleaning Report** leads with actual on-disk QAC findings and displays LOOT metadata (CRC / expected counts / `clean:` match) in a subdued secondary reference block.
