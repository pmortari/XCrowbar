# XCrowbar

XCrowbar imports locally installed Xbox and Microsoft Store games into a Windows Steam library. The same desktop executable handles game launches in the background. No terminal or permanent service is required.

I started XCrowbar as a personal project because I wanted to launch my Xbox and Microsoft Store games from Steam and keep my in-game status visible to friends. Other tools already do similar things, but I wanted to build the simplest solution I could for the way I play.

I expect to add features as my own needs evolve. Eventually, I'd like to turn XCrowbar into a portable tool I can take from one PC to another.

Suggestions and bug reports are welcome! You can [open an issue on GitHub](https://github.com/pmortari/XCrowbar/issues) to share an idea or report a problem.

> **Disclaimer** XCrowbar is an independent, open-source application and is not affiliated with, endorsed by, or sponsored by Microsoft Corporation or Valve Corporation. Xbox and Microsoft Store are trademarks of Microsoft Corporation. Steam is a trademark of Valve Corporation. All trademarks belong to their respective owners.

## Build and run

Use 64-bit Windows 10 or 11, the .NET 10 SDK or a compatible later SDK with .NET 10 targeting packs, and the .NET 10 Desktop Runtime. Sign in to the Steam desktop client at least once on this PC.

1. Extract the entire repository to a folder you plan to keep.
2. Open `XCrowbar.sln` in Visual Studio 2026 with the **.NET desktop development** workload.
3. Set **XCrowbar** as the startup project. Select **Release** and run with **Ctrl+F5**.

Alternatively, open a terminal at the solution root and run

```powershell
dotnet build XCrowbar.sln -c Release
.\XCrowbar\bin\Release\net10.0-windows\XCrowbar.exe
```

There are no third-party NuGet dependencies. The solution contains source only. No installer or administrator rights are required for normal use.

**Keep the build output files together.** Steam shortcuts point to this copy of XCrowbar.exe. If you clean the build, rebuild the same configuration before launching a game. If you change folders or switch builds, use **Update shortcuts** from the new copy.

## Move or upgrade XCrowbar

1. Open XCrowbar from the folder you want to keep and select the Steam profile to update.
2. Click **Update shortcuts** next to **Refresh**. No game selection is needed. XCrowbar checks the entire profile, including games hidden by filters or no longer installed.
3. Review the affected games and the new target, then confirm. XCrowbar backs up the existing library before writing. If no changes are needed, Steam stays open and the file is left untouched. Repeat for other profiles as needed.

The update recognizes shortcuts with an existing AppID, an executable named `XCrowbar.exe` and the original `--launch <64-digit hexadecimal key>` options. It changes **Target** and **Start In** in place, keeping the AppID, name, tags, icon, launch options and last-played timestamp. Shortcuts with custom executables or different arguments are skipped. XCrowbar does not store playtime totals. History in other tools depends on how they identify games.

For compatibility with [Windows process creation](https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-createprocessw), imports and updates require a standard absolute path of at most 259 UTF-16 code units including the executable name. This conservative limit applies even when long paths are enabled in Windows. Spaces and Unicode are supported. If the path is too long, move the entire build folder to a shorter location, reopen XCrowbar there and try again.

## Import games

You can browse installed games even if Steam is missing or has no local profiles. A yellow banner explains how to continue. Install or repair Steam if needed, sign in once, then click **Refresh**. The profile selector and **Import** stay disabled until XCrowbar finds a valid installation and a local profile. Steam can be closed during import.

1. Check the Steam profile at the top of the window. XCrowbar shows the public display name and cached avatar when available, plus at most the last four digits of the account number. It reads these details locally from Steam. If the name is unavailable, the profile appears as **Steam account**. The active account is selected when available.
2. Search for games and click rows to select them. **Select all visible** applies to the current filter. Changing filters retains earlier selections. Refreshing or changing profiles resets them.
3. If a Store game is missing, try **Show other packaged apps**. This also lists non-game applications. Check the title before selecting.
4. Click **Import** and review the titles. If Steam is open, confirm the temporary shutdown. Close any running Steam games first. Downloads may pause.
5. XCrowbar requests a normal exit, waits for Steam to close, reads the latest shortcuts and imports new entries. It asks Steam to reopen if it was running. A closed Steam client stays closed.
6. Launch games from your Steam library. The helper exits after the game closes. Close the game normally from its own menu. Steam's Stop button may only stop tracking.

## Discovery and launch behavior

The scanner reads the current Windows account's registered applications, package manifests, XboxGames folders on local drives and recognized .GamingRoot locations. It skips content without a registered playable entry. A game configuration or Xbox protocol is a strong classification signal. The classification is a heuristic. Store games with inaccessible or unusual manifests may be missing. The scanner does not change folder permissions.

The Steam launch argument is a stable hash of the registered application identifier. At launch, the app resolves it again from the local catalog. It checks the signature of the Xbox GameLaunchHelper executable and opens it in the game's own directory when available. Other games use Windows application activation with a shell fallback. An Xbox sign-in, update or additional launch prompt can still be required. The Xbox app handles licenses and game updates.

The helper waits up to 120 seconds for the expected game process in the current Windows session. It exits after three consecutive two-second checks without the process. Games using another launcher, a shared executable name or a different process than the manifest may have inaccurate running status. Steam privacy settings affect visibility. Steam Input, achievements, overlay, playtime and streaming are not guaranteed.

## Backup and recovery

Existing binary shortcut records are preserved when adding entries. Unknown field types, unreadable files and malformed data stop the import. Duplicate detection uses game identifiers and known launch paths. Manually configured shortcuts with unrelated arguments may not be recognized.

When a shortcuts file exists, a verified copy is saved under `%LOCALAPPDATA%\XCrowbar\Backups\<account number>` before replacement. The app verifies the new file before and after an atomic replacement and attempts to restore the prior version on verification failure while Steam is closed.

To undo a single import, remove the non-Steam shortcut in Steam. To restore a complete prior library, exit Steam fully, keep a copy of the current file and copy the desired backup to `<Steam>\userdata\<account number>\config\shortcuts.vdf`. Restart Steam. Restoring a backup replaces all shortcut changes made since that backup.

## Development

| Project | Responsibility |
| --- | --- |
| XCrowbar | WPF selection window and headless launch entry point |
| XCrowbar.Core | Game model and stable identifiers |
| XCrowbar.Discovery | Xbox and Store catalogs and manifest parsing |
| XCrowbar.Steam | Account discovery, binary shortcut merge, backup and restart |
| XCrowbar.Launcher | Helper verification, Windows activation and process monitoring |
| XCrowbar.Tests | Standalone test runner and optional read-only integration scan |

Run the automated checks from the solution root. They use disposable fixtures and a simulated client. A failing check exits with a nonzero code.

```powershell
dotnet run --project XCrowbar.Tests -c Release
```

To inspect the real catalog and preview the merge in memory without writing to Steam, run

```powershell
dotnet run --project XCrowbar.Tests -c Release -- --scan
```

The diagnostic report lists game titles. Review it before sharing it publicly.

For an end-to-end check, use a test Steam account, import one title, confirm that its existing shortcuts survive, launch the new title and verify that the running state clears after quitting. Repeat the import and confirm that the same title is marked **In Steam**.
