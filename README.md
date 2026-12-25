<div align="center">

<img src="src/MemBooster/Assets/mem-booster-logo.png" width="120" alt="Mem-Booster logo" />

# Mem-Booster

**A native Windows 11 utility that frees up system resources before a gaming session — safely.**

[![Platform](https://img.shields.io/badge/platform-Windows%2011-0078D4?logo=windows11&logoColor=white)](https://www.microsoft.com/windows)
[![Framework](https://img.shields.io/badge/.NET%208-WinUI%203-512BD4?logo=dotnet&logoColor=white)](https://dotnet.microsoft.com/)
[![Version](https://img.shields.io/badge/version-0.11.0-22C55E)](https://github.com/ox1d3x3/mem-booster/releases)
[![Build](https://img.shields.io/badge/build-self--contained%20x64-0F6B3E)](#build-from-source)

*Created by **Ox1d3x3***

</div>

---

## Overview

Mem-Booster prepares your PC for a cleaner gaming session by closing selected non-gaming background apps, reducing unnecessary background activity, and optionally applying **reversible** Windows 11 gaming-session optimisations.

The goal is simple: **free up system resources before gaming without unsafe "debloat" tricks** that can break Windows, security tools, drivers, launchers, overlays, or anti-cheat systems. Mem-Booster deliberately stays away from anything that could destabilise your system.

---

## Screenshots

### Main view — Dark theme
Memory in use, what your selection can free, and one Boost button. Apps are grouped by executable, sorted by memory use, and labelled with a safety status.

![Mem-Booster main view in dark theme](docs/screenshots/01-dark-mode.png)

### Main view — Light theme
Switch between dark and light from the menu in the header.

![Mem-Booster main view in light theme](docs/screenshots/02-light-mode.png)

### Load an XML profile
Profiles are portable XML files. Load a shared profile, or one of the bundled examples, straight from disk.

![Loading an XML profile in Mem-Booster](docs/screenshots/03-load-xml-profile.png)

---

## Features

- **Native Windows 11 app** built with .NET 8 and **WinUI 3** (Windows App SDK).
- **Live system snapshot** — memory usage, running app count, and per-app memory grouped by executable. App memory is the private working set, the same figure Task Manager shows.
- **Three one-click selection modes** — Safe, Extreme, and Aggressive.
- **Safety-aware** — protected system, driver, security, launcher, overlay, VPN, and anti-cheat processes are never auto-selected.
- **Local and shareable profiles** — save your selection locally or export/import portable XML profiles.
- **Game Ready page** — checks refresh rate, memory speed, charger, Game Mode, background recording and more, worst first, with a fix or the right Windows page next to each.
- **Reversible Device Optimise** — opt-in Windows 11 gaming-session settings that can be rolled back.
- **Select, Boost, Results** — one window, three steps, no stack of pop-ups.
- **Gaming Mode** — after a boost, choose which running Windows services that interrupt games (search indexing, SysMain, updates, telemetry, background updaters) to stop, and optionally use the High performance power plan. Nothing is disabled, so one restart returns your normal workstation.
- **Back to normal** — one button undoes Gaming Mode without a restart.
- **Games page** — finds your Steam, Epic Games, Ubisoft Connect and GOG games; add any other by its shortcut. Each can have its own apps, services and desktop shortcut. **Boost and play** goes from desktop to match, then Mem-Booster closes.
- **Find hogs** — watches for 10 seconds and puts the apps using the most processor, graphics card and data on top, because a small busy app costs more FPS than a big idle one.
- **One-click boost** — a desktop shortcut that runs your saved profile without opening a window at all.
- **Publisher column** — see who makes each app, and search by publisher.
- **Reclaimable-memory estimate** — see roughly how much RAM your selection will free before you boost.
- **Freed-RAM readout** — the Results page shows how much free RAM you actually gained, updated again once Windows settles. Back-to-back boosts are counted together.
- **Respawn-aware** — apps Windows restarts the moment they close (Start menu, search and input hosts, web views) are trimmed instead: their memory is paged out and they keep running.
- **Light footprint** — one native call per scan (no per-process objects), compiled bindings and lightweight list rows, pages created only when needed, animations run on the GPU compositor and pause in the background, and the app hands its own idle memory back to Windows a few seconds after you switch to your game. Update checks happen at most once a day.
- **Run once, then gone** — open it, boost, close it. If you forget, it closes itself quietly after 15 minutes unused: no dialog, no focus change, never during a boost.
- **Optional Fast boost** and **Close apps politely first**, remembered between launches.
- **Dark and light themes**, including the title bar and dialogs.
- **Detailed logging and one-click diagnostics** for troubleshooting.

---

## Requirements

**Latest build:** https://github.com/ox1d3x3/mem-booster/releases

| Scenario | What you need |
| --- | --- |
| Release build (self-contained x64) | Windows 11 x64. Nothing else to install — the .NET 8 and Windows App SDK runtimes ship with the app. |
| Building from source | Visual Studio 2022, .NET 8 SDK, and the **.NET Desktop Development** workload with the Windows App SDK C# templates |

---

## Basic usage

1. Open **Mem-Booster** (use **Run as admin** if you want to stop services too).
2. Tick apps in the list, or press **Safe**, **Extreme** or **Aggressive**. **Selected only** shows just your picks.
3. Press **Boost**.
4. The Results page shows what was freed, then lists the services that can interrupt games. Tick what you want and press **Stop**, or **Skip**.
5. Press **Play** if you've chosen a game, or **Close Mem-Booster**.
6. Afterwards, restart Windows, or open Mem-Booster and press **Back to normal**.

> **Tip:** Save your profile once and it loads by itself next time. **Profile > Create one-click boost shortcut** turns the whole thing into a double-click.

---

## Selection modes

| Mode | What it selects |
| --- | --- |
| **Safe** | Common background apps that are usually safe to close before gaming. |
| **Extreme** | A larger known list — browsers, Office/Microsoft 365 helpers, widgets, cloud sync apps, dev tools, AI apps, animated wallpapers, PowerToys, download managers, and similar background software. |
| **Aggressive** | A stronger gaming-session cleanup list for users who want a more focused session and are comfortable closing more non-gaming background apps. |

Use **Selected only** to review your picks before pressing **Boost**.

---

## Profiles

Mem-Booster supports both local and shareable XML profiles.

| Action | What it does |
| --- | --- |
| **Save Current Profile** | Saves your current apps **and Gaming Mode services** to this PC. |
| **Export XML** | Creates a portable, shareable `.xml` profile with both. |
| **Load XML** | Imports a profile and replaces your current selection. |

Gaming Mode services are pre-ticked from your profile. Tick **Do this after every boost without asking** and save the profile to skip that step next time (change it again from **Settings > Gaming Mode services**). A profile you load from a file can pre-tick services, but never stops them without asking.

### One-click boost

**Profile > Create one-click boost shortcut** saves your selection and puts **Mem-Booster Boost** on your desktop. It runs `Mem-Booster.exe --boost`: your saved apps are closed, your saved services are stopped if you chose "without asking", a sound plays, and it exits. No window opens and the UI framework is never started. Windows asks for administrator rights; if you say no, it boosts without touching services.

If a game is set to **Start after a normal boost** on the Games page, it starts that too. A game's own shortcut (**Games > More > Create desktop shortcut**) runs `Mem-Booster.exe --boost --game <id>`: that game's apps and services, then the game.

It closes apps **straight away without asking**, so save your work first. Moving or renaming `Mem-Booster.exe` breaks the shortcut; create it again.

If a profile contains apps that are not installed or not currently running, Mem-Booster skips them automatically. Hard-protected system processes are never imported, and only services on Mem-Booster's allowlist are ever read from a profile.

### Boost & Play

Installed Steam, Epic Games, Ubisoft Connect and GOG games are found from the launchers' own lists on your PC; nothing is sent anywhere. For EA, Battle.net, Xbox and anything else, **Add a game...** accepts its `.exe` or a shortcut to it.

**Set up** gives a game its own profile from what's currently ticked. Games without one use the selection on the Boost page. If a game's services are set to stop without asking, or it has none, it starts by itself after the boost; otherwise you choose, then press **Play**. The game is started through Explorer, so it runs with your normal rights even when Mem-Booster is running as administrator. Your choice stays on this PC and is never written to an exported profile.

---

## How it works

Mem-Booster scans running user-level apps and groups them by executable name. You can select apps manually, load a saved profile, or use one of the built-in selection modes.

When you press **Boost**, Mem-Booster closes the selected apps and their related process trees. It skips missing apps automatically and avoids protected Windows, driver, security (including Microsoft Defender and SmartScreen), gaming, overlay, VPN, firewall, and anti-cheat processes.

Selected apps that run as **Windows services** (for example a VPN or updater service) are stopped through Windows' Service Control Manager instead of being killed. A killed service is restarted by Windows within seconds; a stopped one stays stopped until you press **Back to normal** or restart. This needs administrator mode, and the confirmation names every service it will stop.

Services are stopped at the same time as other apps are closed, so they add little to boost time. A boost waits at most 3 seconds for them: a slow one (Windows Search can take 10+ seconds to flush its index) finishes stopping on its own, and its process is never killed mid-shutdown. Services with running dependents are never stopped; Windows itself enforces this.

Process trees are matched safely: Windows remembers a process's parent ID even after the parent exits, and IDs get reused, so a process only counts as a child if it started *after* its parent. An unrelated app can't be swept into a target's tree by a recycled ID.

Closing an app never drags down a game launcher, VPN, chat, driver or tuning tool that was merely opened from it; those close only if you tick them. File Explorer and app launchers (PowerToys Run, Command Palette, Flow Launcher) close alone and leave everything you opened with them.

A few seconds after each boost, Mem-Booster re-scans. Apps that came straight back (Windows shell hosts, apps with watchdogs) are marked **Respawns** in the Status column. Later boosts don't close them for nothing: they **trim** them instead, paging their memory out while the app keeps running. Windows can then hand that memory to your game first, and a page only comes back if the app actually uses it (for example when you open the Start menu). Trimming isn't the same as closing, so these apps stay out of the reclaimable-memory estimate. Elevated apps (such as HWiNFO) can only be trimmed when Mem-Booster runs as administrator. A tag expires 7 days after it was last confirmed; the next boost then tries closing the app once more and re-tags it if it comes back.

Mem-Booster is meant to run once per gaming session. If it's left open and nobody clicks, scrolls or types in it for 15 minutes, it closes itself quietly. It waits if a boost or other operation is running, dismisses an unanswered dialog first (same as Cancel), and never closes while the Explorer file picker is open. Stopped services and Device Optimise changes stay as they are; reopen Mem-Booster to undo them.

The full warning appears before your first ever boost. After that you get a short confirmation, which you can turn off with **Settings > Ask before boosting**; a boost that would stop an app's service still asks once per session. Extra clicks within 1.5 seconds of a boost finishing are ignored.

On launch, Mem-Booster forgets any stopped service that Windows has already restarted (for example after a reboot), so **Back to normal** only appears when there is something to undo.

The Results page shows **≈ X freed**: the difference in free physical RAM before and after the boost. Other programs keep allocating in the meantime, so treat it as an honest estimate rather than an exact figure.

Mem-Booster does **not** attempt to restore closed apps automatically. After a heavy boost, restart Windows to return to a normal background-app state.

---

## Game Ready

Looks for the things that really cost frame rate or smoothness on this PC. The check only reads; nothing changes until you press a button.

| Check | What Mem-Booster offers |
| --- | --- |
| Refresh rate below what the screen can do | Opens the Windows page to change it |
| On battery, or the Power saver plan | Tells you, or opens Gaming Mode |
| Services known to interrupt games | Opens the Gaming Mode list |
| Background recording, Game Mode, optimisations for windowed games | One-click fix |
| Memory below its rated speed (XMP/EXPO off), or a single stick | Explains what to change in the BIOS |
| Low space on the Windows drive | Opens storage clean-up |
| Laptop with two graphics cards | Opens the page to pick the fast one for your chosen game |
| GPU scheduling, mouse acceleration | Your choice; one-click, with the trade-off explained |
| Memory integrity | Information only. Mem-Booster never changes security settings |

**Undo fixes** puts back every value that was there before the first fix.

---

## Device Optimise

Device Optimise offers selectable Windows 11 gaming-session settings. Each option can be reviewed before applying, and supported options can be rolled back with **Undo fixes** on the Game Ready page.

Supported optimisation areas include:

- Ultimate Performance power plan
- Windows Game Mode
- Xbox / Game DVR capture and background recording
- Visual effects such as transparency and animations
- Widgets taskbar button
- Windows Search indexing pause
- Advanced options such as enhanced pointer precision, multimedia scheduler profile, and hardware-accelerated GPU scheduling

Mem-Booster intentionally does **not** disable or modify antivirus, Defender, Memory Integrity / VBS, HPET, GPU drivers, game launchers, anti-cheat, Discord, MSI Afterburner, RivaTuner, VPNs, firewalls, RGB tools, or fan-control tools.

---

## Gaming Mode

The running services are checked in the background when Mem-Booster starts and again during each boost, so the Gaming Mode step opens instantly afterwards. It needs administrator mode; without it, the step offers to restart as administrator and brings you straight back.

| Group | Examples | Default |
| --- | --- | --- |
| **Biggest gaming impact** | SysMain, Windows Search indexing, telemetry (DiagTrack), Delivery Optimization, Windows Update and BITS, Error Reporting, Optimize Drives, Windows AI Fabric, compatibility scans, NVIDIA/Intel/Dell/HP/Lenovo/ASUS telemetry, browser, Adobe, OneDrive and Dropbox updaters | Ticked |
| **Situational** | Print Spooler, scanners, network discovery and casting, Phone Link, clipboard history, Game Bar recording, file sharing, Hyper-V/WSL, Remote Desktop, mobile hotspot, Office Click-to-Run, local databases, Docker, troubleshooters | Unticked |
| **Never touched** | Audio, networking, firewall, Defender, Bluetooth, Xbox services, anti-cheat (Vanguard, EasyAntiCheat, BattlEye, FACEIT), Steam/EA/Ubisoft, GPU drivers, input | Not shown |

How it stays safe:

- **Allowlist only.** Mem-Booster can only ever stop services on its built-in list, plus a hard never-stop list on top.
- **Stop, never reconfigure.** Startup types are never changed, so a restart always returns every service to normal: competitive gaming station for the session, normal workstation after one restart.
- **No cascades.** A service with any running dependent is skipped rather than taking other services down with it.
- **Remembered.** Every service Mem-Booster stops is recorded, so **Back to normal** works even after you close and reopen the app.
- **The power plan switches itself back.** Windows remembers power plans across restarts, so before switching to High performance Mem-Booster registers a one-time sign-in entry that restores your original plan. If you change the plan yourself in the meantime, your choice wins.

Some services (Windows Update, BITS, Delivery Optimization) can be restarted by Windows on demand — that's expected and harmless. While they are stopped, the Microsoft Store and Xbox app can't download or install; press **Back to normal** first.

**Settings > Startup apps** opens Windows' own list of apps that start at sign-in. Turning off what you don't need there is the lasting fix for background bloat.

---

## Logs and diagnostics

Logs are stored at:

```text
%APPDATA%\Mem-Booster\logs
```

| File | Contents |
| --- | --- |
| `mem-booster.log` | Main activity log |
| `performance.log` | Operation timings |
| `boost.log` | Boost results |
| `device-optimise.log` | Device Optimise and revert details |
| `services.log` | Gaming Mode, Back to normal and app-service details |
| `startup.log` | Startup crash log |
| `snapshots\*.csv` | Before / after process snapshots (newest 40 kept) |

- **Settings > Logs** opens it.
- **Settings > Diagnostics** puts a support bundle (logs, process snapshots, running services, local profile, settings, and current process details) into a single ZIP on your Desktop.

---

## Build from source

Open the solution in Visual Studio 2022:

```text
MemBooster.WinUI.sln
```

To publish a self-contained x64 build from the command line:

```bat
clean-publish-win-x64.bat
```

The published executable is created under:

```text
src\MemBooster\bin\Release\net8.0-windows10.0.19041.0\win-x64\publish\Mem-Booster.exe
```

To run the logic tests (they only write to a temporary folder):

```bat
dotnet run --project tests\MemBooster.Tests
```

Every push to GitHub is also built and tested on Windows. The finished app and a screenshot of it running are under **Artifacts** on the run's page in the **Actions** tab. Pushing a tag such as `v0.11.0` creates a draft release with the zip attached.

Other helper scripts in the repository root:

| Script | Purpose |
| --- | --- |
| `run-dev.bat` | Run a local development build |
| `verify-build.bat` | Quick build verification |
| `publish-native-aot-experimental.bat` | **Experimental:** compile to native code (faster start, less memory). Needs the C++ desktop workload. |

---

## Project structure

```text
mem-booster/
├─ MemBooster.WinUI.sln          Visual Studio solution
├─ docs/screenshots/             README screenshots
├─ src/MemBooster/
│  ├─ Program.cs                  Entry point: normal app or one-click --boost
│  ├─ App.xaml(.cs)               Shared styles and startup
│  ├─ AppInfo.cs                  Version and links
│  ├─ MainWindow.xaml(.cs)        The window, split by job:
│  │                              Navigation, Apps, Boost, GamingMode, GameReady, Games, Hogs, Profiles,
│  │                              Tools, Dialogs, Lifetime
│  ├─ Views/ResultsView           Boost progress, results and the Gaming Mode step
│  ├─ Views/GamesView             Installed games and their own profiles
│  ├─ Views/GameReadyView         What holds games back on this PC, with fixes
│  ├─ Views/SettingsView          Options and tools
│  ├─ Assets/                     Logo and icons
│  ├─ Models/                     ProcessGroup (one list row)
│  ├─ Profiles/                   Bundled example XML profiles
│  └─ Services/                   Core logic, no UI:
│     ├─ BoostEngine              Plans and runs a boost (window and --boost share it)
│     ├─ QuickBoost               One-click boost and its desktop shortcut
│     ├─ GameLauncher             Starts the chosen game with normal rights
│     ├─ GameFinder / GameLibrary Installed games; each game's own profile
│     ├─ HogFinder                Processor, GPU and data use per app
│     ├─ PowerPlanService         High performance plan for one session
│     ├─ ListDiff                 Minimal list updates
│     ├─ ProcessService           Scanning, grouping, process-tree termination
│     ├─ NativeProcessSnapshot    One-call native process list (PID, parent, name, memory)
│     ├─ SelfTrimService          Returns Mem-Booster's own idle memory while in the background
│     ├─ MemoryService            System memory readout
│     ├─ ProfileService           Local + XML profile save/load
│     ├─ SafetyRules              Protected-process and risk classification
│     ├─ DeviceOptimizationService Reversible Windows 11 tweaks
│     ├─ ServiceControlService    Allowlisted + app service stop / restore
│     ├─ RespawnTracker           Remembers apps that come back after a boost
│     ├─ LoggerService            Activity, performance, and boost logs
│     ├─ DiagnosticsService       Support-bundle collection
│     ├─ UpdateService            Update checks
│     └─ AdminService             Elevation handling
├─ tests/MemBooster.Tests/       Logic tests (no test framework needed)
├─ .github/workflows/build.yml   Builds, tests and opens the app on every push
└─ *.bat                          Build / publish / run helper scripts
```

---

## Disclaimer

Mem-Booster is provided **as is**, with **no warranty** of any kind. Use it at your own risk.

The app is designed to avoid unsafe Windows modifications, but closing apps and changing system settings can still affect running programs, unsaved work, background sync, overlays, notifications, or other active tasks.

**Always save your work before using Boost, one-click boost or Device Optimise.** Restart Windows if you want to return to a normal background-app state.

---

<div align="center">

Created by **Ox1d3x3** · [Releases](https://github.com/ox1d3x3/mem-booster/releases)

</div>
