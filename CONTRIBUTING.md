# Contributing to InstallRedirector

Thank you for your interest in contributing to **InstallRedirector**!

## Development Requirements

No Visual Studio or external SDK is required—only Windows 10/11 with the built-in 64-bit `.NET Framework 4.x` compiler (`C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe`).

> **Note on C# Language Version**: Built-in `csc.exe` targets **C# 5.0**. Please keep code compatible with C# 5.0 (avoid C# 6+ syntax such as string interpolation `$""`, auto-property initializers, null-conditional `?.`, or `out _` discards).

## Building & Testing Locally

```powershell
# Compile InstallRedirector.exe
powershell -ExecutionPolicy Bypass -File .\build.ps1

# Run the automated test suite (safe: never modifies real HKLM registry or C:\Program Files)
powershell -ExecutionPolicy Bypass -File .\tests\run_tests.ps1
```

## Pull Request Guidelines

1. Keep changes focused and modular inside `src/`.
2. Add or update tests in `tests/TestRunner.cs` covering new logic or bug fixes.
3. Ensure `.\build.ps1` compiles with zero warnings/errors and `.\tests\run_tests.ps1` passes completely before opening a PR.
4. Never commit compiled `.exe` binaries, local `.reg` exports, or runtime `*.json` state files.
