# Monster Hunter World Mod Manager

A local Windows mod manager for **Monster Hunter: World**. Import an archive, see which game files it provides, and choose which mod wins when two archives contain the same path. The library works offline.

## Install or update

Use 64-bit Windows with the .NET 10 SDK and PowerShell 7 to build from source. A PC running the published app needs the x64 .NET 10 **Desktop Runtime**.

Close the manager, open PowerShell in the repository, and run:

```powershell
pwsh -File .\Install.ps1
```

The installer publishes a Release build, runs the built-in self-test against a temporary game and library, then replaces and verifies the application files. The default destination is `D:\games\MHW`. To choose another location, pass `-Destination 'C:\Tools\MHWModManager'`. Start `MHWModManager.exe` from that folder.

## Manage your first mod

1. Check the game directory shown in the manager. If Steam detection misses it, choose **Game folder…** and select the folder containing `MonsterHunterWorld.exe`.
2. Drop a ZIP, RAR, or 7z archive into the window, or choose **Import mods…**. Review the destination before confirming. Confirmation moves the archive into the managed cache. For an unpacked mod, use **Import folder…**.
3. Use the **Deploy** switch to enable the whole mod. For optional files, check the entries under **Archive files** and choose **Install selected**. Review the affected paths and apply the change.
4. Use the switch again to disable the mod and keep its archive for later. To remove both, choose **More → Uninstall and recycle archive…**.

### Find files and resolve conflicts

- Press **Ctrl+F** and enter a mod name, tag, file path, or equipment ID such as `swo001`. Select a result to inspect the matching paths and their active owner.
- In **Archive files**, green means the game file matches the archive, white means it is missing, and orange means the contents differ. After editing game files outside the manager, press **F5** to refresh their status.
- Select **Conflicts only** to narrow the tree. Click an archive in the shared-path panel to jump to its library entry, or choose **Win…** to review the effect of changing priority.
- Sort by **Date added** or **Last installed**, organize mods with tags and favorites, and pin a loadout to switch back to its file selections and priorities.

## Updates, variants and troubleshooting

When an imported archive resembles an existing entry, choose **Compare with** to review the added, changed, and removed paths. Choose **Add as a separate mod** to keep both entries. **More → Replace archive…** opens the comparison directly for a selected mod. Replacement carries forward the checked paths that still exist. New paths start unchecked. The review shows the cache destination and where the previous archive remains.

Select related mods, open **Organize…**, and give them a **Variant group**. Enable a member to review switching off the other members. A batch can enable one member per group. Loading an existing loadout preserves its saved selections and flags groups with multiple active variants.

- **Library activity…** shows the latest 200 recorded actions. Launching the game from the manager creates a bookmark for **Since last game launch**. Each action lists up to 200 change details.
- **Library health check…** checks archive locations, verifies deployed file contents, and lists unmanaged files under `nativePC`. Select a missing archive to locate it. The manager verifies the stored paths and file hashes before relinking.
- **More → Notes and screenshot…** stores personal notes and a screenshot preview with the library. Both appear in the mod inspector. Notes and variant group names are searchable.

## Bring over a legacy library

Choose **Migrate old cache…** and select the legacy `ModsCache` folder. Keep the original `ModManagerData` directory together so the manager can also read its `mods.db`. Review the migration results. **Legacy snapshot…** lets you review recorded file selections when a database was imported.

The installed manager keeps its library and recovery data in `Data\` beside the executable. New libraries use `Data\ModsCache\` for archives. A migrated library can keep using its existing `ModManagerData\ModsCache\`. For a backup, include both the entire `Data\` folder and any archive cache stored outside it.

## Develop and test

```powershell
dotnet run --project .\MHWModManager.csproj
```

A development build uses `App\Data\` by default. If `App\library-location.txt` exists, it points the build at an existing library. Check that file before testing changes against personal mods.

Run the regression checks in a fresh temporary directory:

```powershell
$scratch = Join-Path ([System.IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString())
dotnet run --project .\MHWModManager.csproj -- --self-test $scratch
Test-Path (Join-Path $scratch 'passed.txt')
```

## Credits and license

This is a modified project based on UE MM by KintaroModding and contributors. See the [upstream project](https://github.com/KintaroModding/uemodmanager), [license](LICENSE), [additional terms](NOTICE.md), and [contributor credits](CONTRIBUTORS.md).
