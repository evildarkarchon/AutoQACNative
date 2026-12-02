# Use Copy-First Backup and `File.Move(overwrite: true)` Instead of `File.Replace` or Move-Before-Replace

AutoQACNative commits in-place cleaned **Plugins** by copying the original `Data\<Plugin>` into an app-managed **Backup** folder outside `Data/`, flushing the patched bytes to a same-directory temporary file, disposing read handles, and replacing the target with `File.Move(temp, target, overwrite: true)` (`MoveFileExW` with `MOVEFILE_REPLACE_EXISTING`). It deliberately avoids both `.NET`'s `File.Replace` (`ReplaceFileW`) and TES5Edit's move-original-to-backup-before-rename pattern.

## Considered Options

- **`.NET` `File.Replace` (`ReplaceFileW`)**: Standard .NET atomic replace-with-backup helper, but rejected because Mod Organizer 2's USVFS (`ModOrganizer2/usvfs`, `hooks/kernel32.h` and `hooks/ntdll.h`) hooks neither `ReplaceFileW` nor `NtSetInformationFile` (`FileRenameInformation`), risking VFS bypass or access errors under MO2, and `ReplaceFileW` fails across volumes whenever the **Backup** directory sits on a different drive from `Data/`.
- **TES5Edit move-before-replace (`RenameSaved`)**: Moves `Data\<Plugin>` out to a backup path and then renames the staged file into `Data\<Plugin>`, but rejected because under MO2 USVFS, moving `Data\<Plugin>` out removes the file from the VFS redirection tree (`removeMapping`) and physically vacates the source mod folder, causing the subsequent temp-file move to create a brand-new file inside `MO2\overwrite\` instead of updating the source mod in place.
- **Direct in-place stream truncation (`FileMode.Create`)**: Preserves hardlinks and USVFS mappings, but rejected because a crash mid-write corrupts the target **Plugin** and under Vortex hardlink deployment it silently mutates Vortex's Mod Staging copy in place (`valchange`) before Vortex prompts the user.
- **Copy-first Backup + `File.Move(temp, target, overwrite: true)`**: Chosen. `MoveFileExW(..., MOVEFILE_REPLACE_EXISTING)` is explicitly hooked by USVFS (`hook_MoveFileExW` / `hook_MoveFileWithProgressW`, including automatic `MOVEFILE_COPY_ALLOWED` cross-drive fallback), keeping the existing virtual file mapped so `rerouteNew(..., replaceExisting: true)` atomically updates the owning MO2 mod folder with zero `Overwrite\` pollution.

## Consequences

- **MO2 USVFS clean in-place updates**: Source mod folders are updated in place without emptying them or leaving stray files in `MO2\overwrite\`, and storing **Backups** outside `Data/` avoids polluting `Overwrite\` or Vortex's `Data/` folder.
- **Vortex hardlink safety**: Replacing via `File.Move(overwrite: true)` atomically breaks the NTFS hardlink (`refchange`), keeping Vortex's Mod Staging copy intact as the uncleaned baseline while natural `LastWriteTime` updates ensure Vortex defaults its External Changes prompt to **Save Changes**.
- **Cross-volume Backup freedom**: Because the **Backup** is created via a regular copy before commit rather than an atomic rename, `<BackupRoot>` may reside on any drive (such as `%LOCALAPPDATA%` on `C:\` while the **Target Game** lives on another drive).
- **Mandatory handle disposal before commit**: The target **Plugin**'s Mutagen overlay and file handles must be disposed before calling `File.Move(overwrite: true)` so Windows does not reject the replacement with sharing/lock violations.
