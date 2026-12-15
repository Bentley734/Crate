# Crate for Windows

Browse a Plex music library and save original tracks, albums, artists, playlists or folders to your PC. Switch to **Folders** to see filenames and directories without music tags.

**[Download Crate for Windows](https://github.com/Bentley734/Crate/releases/latest/download/Crate.Windows.zip)** · [Release notes and checksums](https://github.com/Bentley734/Crate/releases/latest)

![Crate for Windows showing albums from the built-in sample library](https://raw.githubusercontent.com/Bentley734/Crate/main/docs/albums.png)

## Getting started

1. Extract the Windows ZIP and open **Crate.exe**. Windows 10 or 11, .NET Framework 4.8 and the [Microsoft Edge WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/) are required. The executable is unsigned.
2. Choose **Connect Plex**. Open [plex.tv/link](https://plex.tv/link) in a browser and approve the four-character code. Select a server and music library if prompted.
3. Choose **Settings** to switch libraries or change the download folder. Crate starts with a folder named **Crate** under your Windows Music folder.
4. Click a download arrow to save one item. Open an album, artist, folder or playlist to inspect its contents or download the whole selection. Checkboxes let you download several items together. Use **Downloads** to monitor or cancel transfers and retry unfinished files.

**Explore the sample library** works without Plex. It contains original short WAV samples, and its download buttons save real files. The sample server path is illustrative. Use **Exit sample** to return to sign-in.

## Updating Crate

If you have version 1.0.0, close Crate and extract the [latest Windows ZIP](https://github.com/Bentley734/Crate/releases/latest/download/Crate.Windows.zip) into a folder you can write to. Open the new `Crate.exe` once. Your settings, Plex connection and downloaded music stay in place.

Starting with version 1.1.0, Crate checks GitHub for a newer stable release at startup and every 24 hours while open. You can turn off **Check automatically** or choose **Check for updates** under **Settings** or **Updates** on the welcome screen. Checking GitHub does not require Plex sign-in.

When a version is available, review the release notes and choose **Update and restart**. Finish or cancel music downloads first. You can cancel the app download until installation begins. Crate verifies the ZIP against the size and SHA-256 digest reported by GitHub and checks the app name and version before swapping the executable. If the new app fails to start, Crate attempts to restore and reopen the previous version.

## Browsing and saving

- Search filters the current view. Press Ctrl+K to focus search. Alt+Left and Alt+Right move through browsing history.
- Albums and artists use album artist and album tags. Downloads keep the source filename when available and are organized by album artist and album. A track with multiple versions uses its first accessible original.
- Playlists come from the selected server and can span libraries. Downloading a playlist saves numbered audio files under `Playlists\Playlist name`, including repeated tracks in their original order.
- **Folders → Plex server** shows the original directory names and filenames of indexed music files where Plex provides their paths. Folder downloads preserve the directory tree relative to the library root. A server with multiple roots gets a separate entry per root.
- **Browse this PC** or **Folders → This PC** shows actual subfolders and files, including non-music files, under a folder you choose. Use **Downloads → Browse files** to inspect saved files in the same view. It skips hidden and system entries and never reads music tags. Choose a file to reveal it in Explorer. Linked directories must be selected directly in the Windows folder picker.
- Windows-incompatible names and very long paths may be shortened or sanitized. Crate checks downloaded bytes against any same-name file. Identical copies are reused and different files get numbered suffixes. Changing the destination affects new jobs. Completed files stay on disk after closing the app or disconnecting. The queue lasts for the current session.

## Connection and storage

Crate uses HTTPS connections advertised by Plex through `plex.direct`. It requests original parts with the [Plex download API](https://developer.plex.tv/pms/). Your account must have permission to download from the server. Crate does not transcode audio. Refresh the library to pick up server changes.

Crate stores settings, its WebView2 profile and a Windows account-protected sign-in under `%LOCALAPPDATA%\Crate`. Disconnecting removes the saved Plex sign-in from this PC. No Plex password or manual token entry is required.

## Building and testing

Install a .NET 6 or newer SDK on Windows. The first build needs internet access to download WebView2 SDK 1.0.3537.50 from NuGet unless the verified files are cached. From the repository root, run

```powershell
powershell.exe -NoProfile -File .\build.ps1 -Test
```

The script verifies dependency checksums, generates the Windows icon from `Crate\Web\crate.png`, compiles against .NET Framework 4.8, runs offline tests and creates `dist\Crate.exe`, `dist\Crate.Windows.zip` and a SHA-256 checksum file. To build while the original executable is open, add `-OutputDirectory dist\new`.

Run `Crate.exe --demo` to start directly in the sample library. The optional `--smoke-test <directory>` and `--smoke-welcome <directory>` switches use isolated profiles and save WebView2 screenshots in the specified directory.

After a test build, `build\Crate.Tests.exe --smoke-test build\checks` also exercises browsing, search and all five download actions. It saves sample audio inside a new test profile under the output directory.

Run `powershell.exe -NoProfile -File .\Tests\run-install-check.ps1` to test installation and rollback on disposable apps under `build`. The optional `build\Crate.Tests.exe --check-release` checks the live public GitHub release and verifies its ZIP in memory without installing it.

For future updates, publish a stable release in `Bentley734/Crate` using a tag like `v1.2.3` and an assembly version of `1.2.3.0`. Upload the build’s `Crate.Windows.zip` with `Crate.exe` at the archive root. The updater uses the SHA-256 digest on GitHub’s release asset.

WebView2 license and notice files are included in the Windows ZIP.
