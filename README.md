<p align="center"><img src="src/Sweepabler/Assets/supurucu-polished.png" width="112" alt="Sweepable’r logo"></p>
<h1 align="center">Sweepable’r</h1>
<p align="center">Choose which Windows apps to update from one compact window.</p>
<p align="center">WinGet · Chocolatey · Scoop · Supported official installers</p>
<p align="center"><a href="https://github.com/27-coder/Sweepabler/releases/latest"><strong>↓ Download for Windows x64</strong></a></p>
<p align="center">English · <a href="README.tr.md">Türkçe</a> · Free and open source</p>

<p align="center"><img src="docs/media/update-en.png" width="430" alt="Sweepable’r Update view showing installed apps with extracted icons, centered header, and snowy window top"></p>

Sweepable’r finds outdated apps and updates the ones you choose. Its Turkish name is **Süpürücü**, and it is the first product in the Able’r family.

## Try it

1. Open the [latest Windows release](https://github.com/27-coder/Sweepabler/releases/latest), download the **Windows x64 ZIP**, and extract it.
2. Run `Süpürücü.exe`, choose **Turkish** or **English**, and let first-run setup finish.
3. Press **Detect geezer's**, select the apps you want to update, and press **Sweep!**.

First run requests administrator access and prepares any missing WinGet, Git, Chocolatey, and Scoop tools. The EXE is currently unsigned, so Windows may show a warning. See [Running it](#running-it) for details.

## An 18-second look

<p align="center"><img src="docs/media/interface-demo.gif" width="430" alt="Animated Sweepable’r interface demo cycling through Update, Delete, Patch, and Backup with compact in-header Sweep Guy action animations"></p>

The screenshots and demo use the actual app interface with installed apps and Windows patch controls checked read-only. No updates, uninstalls, or patches ran during capture. **Backup is a development preview**, with its action buttons disabled.

## What it does

- Finds updates through WinGet, Chocolatey, Scoop, and a catalog of official download sources.
- Downloads up to three direct installers at once. Smaller downloads start first; large ones slow down while smaller jobs finish. Installation stays one app at a time. Package managers handle their own downloads.
- Groups related apps, such as Python, Anaconda, and Miniconda, while keeping their versions and selections separate.
- Keeps chosen apps out of updates through **Pirate Lover!**.
- Reviews and removes chosen apps (via Scoop, Chocolatey, MSI, WinGet, or official uninstallers), recommends leftover folders, broken shortcuts, and registry keys to review afterwards (backing up registry keys to `.reg` first), offers Force Clean for broken uninstallers, and finds largest/likely-junk files with Recycle Bin by default plus locked-file and delete-on-restart handling.
- Reviews and locks off Windows telemetry (policies, services, and scheduled tasks), Copilot, Recall, Edge reinstall/background bloat (keeping WebView2 intact), OneDrive, ads, and buried Windows freedom/optimization controls with `.reg` backups, drift detection, and one-click undo, plus removes selected built-in Windows bloat apps.
- Checks downloaded installers and keeps a local update and cleanup history.
- Updates itself from this repository through **Sweep the Sweepable’r**.

The app is available in Turkish and English. While idle or scanning, the header stays clean and centered; when an update, cleanup, or patch action runs, a compact high-FPS 3D Sweep Guy scene animates in the top-left header slot for the active page (sweeping updates, kicking fighting apps out of a Windows frame, boxing the Windows frame on Patch, or shielding yellow files into the vault on Backup).

Click the small red wardrobe in the top-right corner to cycle through **Update → Delete → Patch → Backup**. Update keeps the existing updater controls, Delete lets you review installed apps or largest files before cleanup, and Patch inspects and locks off Windows telemetry, bloat apps, and hidden system controls with backups and undo. Backup currently shows planned features with disabled action buttons.

## Running it

Download the **Windows x64 ZIP** from the [latest release](https://github.com/27-coder/Sweepabler/releases/latest), extract it, and open `Süpürücü.exe`.

On the first run, choose **Turkish** or **English**. Setup installs any missing WinGet, Git, Chocolatey, and Scoop tools, checks them, then opens the app. You can change the language later from the footer’s **Language** menu.

Press **Detect geezer's** to scan, pick the apps you want, then press **Sweep!**. If an app is open, Sweepable’r shows a foreground warning above other windows and asks before force-closing it. It restores its window if minimized; No is the default. Save your work before agreeing. Discord is excluded because of its update and relaunch behavior.

**Detect geezer's** also checks this repo for a Sweepable’r update, including development releases. Sweepable’r stays out of the normal app list; the **Sweep the Sweepable’r** text turns green when a verified newer release is available. Clicking that button verifies the download, closes the app, replaces the current copy, and opens it again. **Delete Sweepable’r** asks for confirmation and removes that portable EXE; your saved data and installed tools stay.

The current stable release is **1.3.0**. The app is still in development and the EXE is unsigned, so Windows may show a warning when you open it.

## What’s next

More supported apps, backups, and secure file shredding. These are plans; they aren’t part of the app yet.

## Why Sweepable’r?

Most of us started on Windows. Over the years, we built a setup around it: work, games, tools, and all the little things we’re used to. Switching to Linux or macOS sounds appealing, but taking that whole setup with us is a lot of work.

Sweepable’r is for those of us staying on Windows. It starts with keeping the apps in that setup up to date.

## Source and data

Sweepable’r uses WPF and .NET 10. The app source is in [src/Sweepabler](src/Sweepabler). Settings, history, and cached downloads stay under `%LOCALAPPDATA%\Supurucu`. There’s no account or background service.

The source is [MIT licensed](LICENSE). Contributions are welcome.

Developers: [27-coder](https://github.com/27-coder) and [umutkkgz](https://github.com/umutkkgz).
