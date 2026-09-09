# StockLens review fixes

Base: b54139d09a8ffea18d5b7d6f6f67febb6d62bb07. Working branch: `fix/stocklens-1.1.1-review`.

This file records recoverable progress if the development session stops.

## Checkpoint 1

Implemented R1 (refresh cancellation), R2 (first-run shutdown), R4 (chart evidence priority), R8 (manual ticker refresh), and R9 (short ticker recognition).

- Added a refresh gate that permits only one pending request per ticker and ignores completion of superseded requests.
- Moved market refresh scheduling ahead of the OCR/manual-mode check and retained visible data during refresh.
- Kept explicit shutdown during first-run setup until the real main window exists.
- Made full-window OCR evidence a fallback and required consecutive, unambiguous detections.
- Added regression tests for the gate and ticker selection.

Remaining: SEC raw XML/status handling and nullable values; X provenance; AI response accounting, provider status and linked citations; versioning and Windows build validation.

Validation: 14 core regression cases passed locally on 9 September 2026; Windows CI and native UI checks remain pending.
