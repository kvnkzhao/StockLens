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

Checkpoint 1 also passed the full Windows workflow: https://github.com/kvnkzhao/StockLens/actions/runs/34349960693

## Checkpoint 2

Implemented R3 (raw ownership XML), R5 (X filtering and provenance), R7 (SEC error cache), and R10 (unknown insider amounts).

- Resolve transformed SEC ownership URLs to raw XML, check HTTP status, handle Form 4 amendments and report partial failures.
- Ignore legacy excerpt caches and never cache blocked HTTP responses.
- Preserve unknown shares/prices/values as null, retain transaction footnotes, and display unavailable values clearly.
- Exclude parody accounts; verified accounts must still meet the follower threshold unless in the curated catalogue. Preserve self-declared role provenance in AI inputs.
- Propagate cancellation and safely combine multiple provider errors in the interface.

Validation: 21 core cases passed locally on 9 September 2026. Tests cover mocked provider responses, XML amounts, cache recovery, X filters, refresh gating and ticker detection.

Checkpoint 2 also passed the full Windows workflow: https://github.com/kvnkzhao/StockLens/actions/runs/34350972198

## Checkpoint 3

Implemented R6 (AI accounting), R11 (provider status/scope) and R12 (linked citations). All 12 reviewed findings now have fixes.

- Record a conservative estimate before sending an OpenAI request; reconcile reported input/output tokens before checking completion or parsing summary JSON. Interrupted requests retain their estimate. Serialize requests within the app and write the ledger atomically; an unreadable ledger blocks new requests.
- Increase output/reasoning allowance from 1800 to 8192 tokens and estimate costs for the selected supported model. Display the actual model in Settings.
- Include provider availability, partial failures, collection limits, excerpt availability and source URLs in the AI input and cache identity.
- Persist the source catalogue with each summary, validate source IDs and add clickable title/date references to each bullet. Open only HTTP(S) sources.
- Bump app, manifest, installer and workflow outputs to 1.1.1; run CI for test-only changes and retain test results.

Validation: 32 core cases passed locally on 9 September 2026. The full Windows run for code commit `68d9940b1d80703295fa045e3176010001488fa0` passed **33 tests, zero failures**, built with zero warnings/errors, and produced the 1.1.1 installer, portable ZIP and SHA-256 checksums:

https://github.com/kvnkzhao/StockLens/actions/runs/34352012344

The package is the `StockLens-Native-1.1.1` artifact (ID `10104184558`). The final documentation-only commit does not change tested application code.

Interactive Windows UI/OCR and paid provider integration checks require the target environment and credentials; no paid requests were made during these fixes.
