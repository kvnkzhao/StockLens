# StockLens Native 1.1.1

StockLens Native is the compiled Windows 11 replacement for the original
PowerShell/WPF prototype. The shipped application does not invoke PowerShell.

## Changes in 1.1.1

- Fixed first-run shutdown and repeated cancellation during loading. Manual tickers refresh on schedule, and existing results remain visible while refreshing.
- Prioritized chart evidence over unrelated screen text and recognized short symbols with clear finance/exchange context.
- Fixed SEC ownership XML retrieval and blocked-response caching. Missing insider amounts remain unknown, with transaction footnotes preserved.
- Excluded parody X accounts, enforced the follower threshold and preserved self-described role provenance in summaries.
- Counted OpenAI usage before parsing summaries, reserved estimated spending before sending requests and increased the reasoning/output allowance to 8192 tokens.
- Included provider failures and collection limits in AI inputs; cached summaries retain clickable source citations and invalidate when coverage or reasoning settings change.

Install the 1.1.1 setup executable over the existing installation, or extract the
portable ZIP into a new folder. Existing settings and encrypted credentials use
the same location. Old excerpt and summary caches are ignored automatically.

Spending guards estimate this app's usage, not the whole provider account or an
invoice. Estimates retained after interrupted requests may exceed actual usage.
Pricing estimates currently support GPT-5.6 Sol and GPT-6 Astra. See
`BUGFIX_PROGRESS.md` at the repository root for validation and remaining limits.

## User experience

- Launches by double-clicking `StockLens.exe` or the installed shortcut.
- Uses an in-app first-run setup window and settings screen.
- Automatically imports compatible credentials and preferences from the
  original `%LOCALAPPDATA%\StockLens\settings.json` file.
- Runs Windows OCR locally and displays the sidebar without a console window.
- Prioritizes the active chart header and confirms symbols across scans to avoid
  unrelated TradingView labels being treated as tickers.
- Uses a fully templated dark-navy interface that remains consistent regardless
  of the current Windows light/dark theme.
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
