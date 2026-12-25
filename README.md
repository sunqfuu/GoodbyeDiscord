<div align="center">

<img src="GoodbyeDiscord/Resources/logo.png" alt="Goodbye Discord Logo" width="128" />

# Goodbye Discord

**Lightweight, security-hardened Windows DPI bypass client optimized for Discord and unrestricted web access.**

`v2.1.2` &nbsp;·&nbsp; `.NET 10` &nbsp;·&nbsp; `Windows x64` &nbsp;·&nbsp; `10 Languages` &nbsp;·&nbsp; [`MIT License`](LICENSE)

<br />

**[English](README.md)** &nbsp;&nbsp;|&nbsp;&nbsp; [Türkçe](README.tr.md)

</div>

## Screenshots

<p align="center">
  <img src="assets/screenshots/connected-en.png" alt="Connected state" width="280" />
  &nbsp;&nbsp;
  <img src="assets/screenshots/disconnected-en.png" alt="Disconnected state" width="280" />
</p>

## Highlights

| Feature | Description |
| :--- | :--- |
| **Modern Windows UI** | Built with `.NET 10` (WPF + WinForms), high-DPI aware (`PerMonitorV2`), with system tray support. |
| **Presets & Profiles** | Ready-to-use profiles with custom preset import and export (`PresetService`, `PresetImportExportService`). |
| **Security Hardening** | Binary integrity checks (`BinaryIntegrityService`), child-process containment (`JobObject`), and strict input validation (`InputValidator`). |
| **Hardened Updater** | GitHub Releases updater restricted to HTTPS and allowed GitHub hosts with SHA-256 verification. |
| **Autostart & Logging** | Optional Windows startup launch and local logging (`AutostartService`, `Logger`). |
| **10 Built-in Languages** | `en-US`, `tr-TR`, `de-DE`, `el-GR`, `es-ES`, `fr-FR`, `pt-PT`, `ru-RU`, `zh-CN`, `zh-TW`. |

## Quick Start

1. Open the **Releases** page and choose:
   - `GoodbyeDiscord-v2.1.2-Setup-win-x64.exe` for a standard Windows installation.
   - `GoodbyeDiscord-v2.1.2-Portable-win-x64.zip` for a folder-based portable copy.
2. *(Optional)* Verify the archive's integrity in PowerShell:
   ```powershell
   Get-FileHash .\GoodbyeDiscord-v2.1.2-Setup-win-x64.exe -Algorithm SHA256
   ```
   Compare the result with `SHA256SUMS.txt` beside the downloaded package.
3. Extract the entire archive into a folder.
   > [!IMPORTANT]
   > Keep the `essentials\` folder next to `GoodbyeDiscord.exe` — the **WinDivert** kernel driver and `goodbyedpi.exe` must exist on disk and cannot run from inside a single-file bundle.
4. Launch **`GoodbyeDiscord.exe`**, pick a preset, and start bypassing.

> [!NOTE]
> The release archive is published as **self-contained**, so you do **not** need to install the .NET Runtime separately.

> [!NOTE]
> The latest published release is **v2.1.2**. The `main` branch contains the current development source for the unreleased v2.1.3; release-specific source snapshots remain available through GitHub tags and Releases.

## Build from Source

**Prerequisites:** Windows (x64) and the **.NET 10 SDK**.

```powershell
cd GoodbyeDiscord
.\publish.ps1
```

This builds the self-contained app, portable ZIP, setup EXE, and `SHA256SUMS.txt` under `GoodbyeDiscord\publish\`. The current development source produces v2.1.3 packages.

<details>
<summary><strong>Enabling In-App Auto-Updates</strong></summary>

This repository is configured to check releases from `sunqfuu/GoodbyeDiscord`. For a fork, change `ReleasesUrl` in `GoodbyeDiscord/Services/UpdateService.cs` to your own release feed:

1. Set `ReleasesUrl` in `GoodbyeDiscord/Services/UpdateService.cs`:
   ```csharp
   private const string ReleasesUrl = "https://api.github.com/repos/<owner>/<repo>/releases?per_page=30";
   ```
2. Rebuild using `.\publish.ps1`.
3. Keep release asset filenames in these formats:
   ```text
   GoodbyeDiscord-vX.Y.Z-Portable-win-x64.zip
   GoodbyeDiscord-vX.Y.Z-Setup-win-x64.exe
   ```

</details>

## Project Structure

```text
GoodbyeDiscord/
  GoodbyeDiscord/                Main WPF + WinForms application
    Controls/ & Converters/      Custom UI controls and value converters
    Models/ & ViewModels/        Data models and MVVM view models
    Services/                    DPI runner, integrity checks, updater, presets, localization
    Resources/                   App theme and logo
    essentials/goodbyedpi/       goodbyedpi.exe, WinDivert drivers & third-party licenses
    local/                       10 JSON localization files
    publish.ps1                  Release packaging script
  GoodbyeDiscord.Tests/          Automated test suite
  LICENSE                        MIT License + third-party notices
  README.md                      English documentation
  README.tr.md                   Turkish documentation
```

## Credits & License

Developed by **sunqfu**.

This project builds upon **GoodbyeDPI (ValdikSS)** and is distributed under the [MIT License](LICENSE).

Third-party license texts for bundled components (`GoodbyeDPI`, `WinDivert`, `uthash`, and `getline`) are preserved in [`GoodbyeDiscord/essentials/goodbyedpi/licenses/`](GoodbyeDiscord/essentials/goodbyedpi/licenses/).
