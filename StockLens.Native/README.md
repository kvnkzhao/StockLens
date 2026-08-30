# StockLens Native 1.0

StockLens Native is the compiled Windows 11 replacement for the original
PowerShell/WPF prototype. The shipped application does not invoke PowerShell.

## User experience

- Launches by double-clicking `StockLens.exe` or the installed shortcut.
- Uses an in-app first-run setup window and settings screen.
- Automatically imports compatible credentials and preferences from the
  original `%LOCALAPPDATA%\StockLens\settings.json` file.
- Runs Windows OCR locally and displays the sidebar without a console window.
- Ships as both a portable ZIP and a normal per-user installer.

## Privacy

Screen captures, OCR output and window titles remain local. OpenAI receives only
the allowlisted market-data bundle built from X posts, news, SEC filing text,
insider transactions and analyst ratings. API secrets are encrypted for the
current Windows user using DPAPI.

## Build

The Windows workflow restores .NET dependencies, builds and publishes a
self-contained `win-x64` application, creates the portable ZIP, compiles the
Inno Setup installer and emits SHA-256 checksums.

The first prototype build is intentionally unsigned. Windows SmartScreen may
display an unknown-publisher warning until a code-signing certificate is added.
