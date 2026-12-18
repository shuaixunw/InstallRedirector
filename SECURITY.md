# Security Policy

## Transparency & Verifiable Builds

Because `InstallRedirector.exe` requests Administrator elevation (`requireAdministrator`) to temporarily update `HKLM` registry entries, rewrite elevated installer dialogs, and create NTFS Directory Junctions inside `C:\Program Files`, we take transparency seriously:

- **100% open-source C#** with zero third-party binary dependencies.
- **Reproducible builds**: Anyone can compile `InstallRedirector.exe` locally in seconds using Windows' built-in `csc.exe` via `.\build.ps1`.
- **Release checksums**: Official releases include `SHA256SUMS.txt` so downloaded binaries can be verified.

## Reporting a Vulnerability or Safety Issue

If you discover a safety bug (for example, a scenario where registry settings fail to restore, a symlink operation risks user data, or an unintended UI window is modified), please open an issue or contact the maintainer via GitHub directly with reproduction steps.
