# Business-logic parity

This project ports the upstream Swift business logic without platform UI dependencies. The tests are an executable console suite; no external test framework or package is needed.

| Windows source | Upstream reference | Preserved behavior |
| --- | --- | --- |
| `QuotaModel.cs` | `Sources/QuotaModel.swift`, `Sources/WireValue.swift` | Grouped-over-legacy decoding, ordinal group ordering, Codex preference, primary/secondary fallback, numeric-only required fields, remaining percentage clamping. |
| `QuotaForecast.cs` | `Sources/QuotaForecast.swift` | 20-minute fit before 1-hour fit, four points spanning four minutes, maximum 20-minute gaps, 0.02 percentage-point/minute threshold, 0.2% exhaustion threshold, >5-point reset cut, real-tail forecast anchor, historical rate recovery. |
| `RateMemory.cs` | `Sources/RateMemory.swift`, `QuotaStream.refreshEstimates` | Persisted latest falling rate, stream-level 0.4% exhaustion threshold, blocked-until handling, previous-estimate and remembered-rate priority. |
| `UsageLedger.cs` | `Sources/UsageLedger.swift` | Main group only, window-length tracks, 25-second capture cooldown, local-date filenames, epoch timestamps, original JSONL field names and layout, 45-day cleanup. |
| `ResetMoments.cs` | `Sources/ResetMoments.swift` | At least 95% recovered and at least 10 points upward, marks within 120 seconds merge into the first mark. |
| `AlertRulebook.cs` | `Sources/AlertRulebook.swift` | First sample establishes baseline; low warning requires same-cycle threshold crossing; deduplication by rounded reset time, window length and threshold; reset requires old reset expiry, a later reset and increased remaining quota. |

## Upstream behavior deliberately retained

`QuotaForecast.Shifted` computes its duration relative to `now`, but preserves the original forecast's `MeasuredAt`. This is what the Swift implementation does even though its comment describes a fixed zero-date of `blockedUntil + burn duration`. Repeated updates can therefore move the displayed zero-date. The test **forecast inherits upstream shifted MeasuredAt timestamp behavior** records this compatibility decision explicitly; correcting it should be an intentional upstream-aligned change.

The core's Chinese convenience captions are fallback strings. The Windows presentation layer is responsible for translating labels into the selected language.

## Windows persistence adaptations

- File paths are supplied by the application instead of resolved through macOS Application Support/UserDefaults.
- Rate memory uses a local JSON file with atomic replacement.
- Writes run on a serialized background task queue and can be flushed explicitly at shutdown.
- Reload merges already-captured data whose writes may still be queued, avoiding lost samples during reload.
- Cleanup deletes only correctly named daily ledger files, preserving unrelated JSONL files.
- Invalid or unsupported numeric values and malformed ledger rows are ignored; disk failures remain available as `LastError`.

## Validation

Run from the repository root:

```powershell
& .\.tools\dotnet\dotnet.exe run --project Windows/QuotaDock.Core.Tests -c Debug
```

The 25 checks cover decoding, exact forecast rates and anchors, fit boundaries, reset detection, blocked forecasts, alert transitions and deduplication, compatible disk encoding, retention, corrupt data, concurrent reload and remembered rates. They validate the port against the checked-in source rules and known mathematical results; they do not claim execution equivalence against a running macOS build.
