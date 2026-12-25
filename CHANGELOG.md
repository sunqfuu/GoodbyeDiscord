# Changelog

## 2.1.1 - 2026-12-25

### Added
- Windows setup installer and fully extracted portable package.
- A readable `SHA256SUMS.txt` checksum list for setup and portable releases.
- Real-time connection health check for Discord endpoints.
- Named target profiles for Discord, gaming, and social sites.
- Diagnostic ZIP export containing app configuration, system summary, and recent sanitized logs.
- Keyboard shortcuts: `Ctrl+T` toggles the connection, `Ctrl+,` opens settings, and `F11` minimizes to the tray.
- Official GitHub Releases update feed for `sunqfuu/GoodbyeDiscord`.
- SHA-256 checksum generation for release archives.
- Optional Authenticode signing support in the release build script.
- Additional Turkish and English localization strings.

### Improved
- The connection status now reports healthy or degraded service.
- Settings now include target profile selection and live status details.
- Release documentation now reflects the 2.1.1 package and checksum workflow.

### Security
- Diagnostic exports sanitize log lines and do not include passwords or custom credential fields.
- Updates remain restricted to allowlisted HTTPS GitHub hosts and SHA-256 verification.
