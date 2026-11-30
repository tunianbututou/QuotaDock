# Windows validation

The port was developed against upstream commit `542e58f93466b99c107f18fe5463ad2d0d9e5c7c` on Windows 11 x64 with .NET SDK 10.0.404. It does not claim pixel-for-pixel or all-platform equivalence with macOS.

## Automated checks

| Suite | Checks | Coverage |
| --- | ---: | --- |
| `QuotaDock.Core.Tests` | 25 | Legacy/grouped decoding, quota boundaries, fitting windows and gaps, reset handling, blocked forecasts, alert deduplication, ledger compatibility/retention and persistence. |
| `QuotaDock.Bridge.Tests` | 32 | Registered Store helper discovery without PATH or parent-directory enumeration, fake helper transport, split Unicode, concurrent requests, timeouts/cancellation, account changes, unsupported auth kinds, atomic auth import, process cleanup, fifteen-second recovery after transient failure, idle helper exit and session refresh. |
| `QuotaDock --self-test` | 22 | Dock geometry and DPI, animation completion/interruption/reduced-motion path, desktop backend decisions and malformed IDs, multilingual controls, synthetic chart rendering, RTL geometry, first left-click targets at multiple client sizes and native mouse-message dispatch. |

All 79 checks passed locally. Core and bridge tests are executable console projects without third-party test frameworks. UI tests use isolated synthetic data and offscreen rendering; they do not query a real account. Real account tests are opt-in with `Windows/build.ps1 -LiveTest` and must not run on CI with stored credentials.

## Desktop checks

- Tested HUD and mini-window modes with a local signed-in Codex helper; only windows actually returned by the helper are displayed.
- Tested floating-window expansion/collapse, context menus, history scrolling/zooming/panning/hovering and Arabic settings/layout. A client-size versus reported-DPI mismatch was reproduced and fixed by sharing the rendering coordinate system with hit testing.
- Simulated failure tests require a refreshed session before recovery. A separate local integration check terminated only the helper belonging to the test QuotaDock process, then observed a new helper and a fresh real quota report after automatic reconnection.
- Actual desktop switching requires interactive validation. The port can read and validate the local Explorer current-desktop identifier independently of ordinary windows, but an empty-desktop round trip was not completed during testing. Do not interpret mock-backend tests as proof of Windows desktop migration.

## Limits and review points

- Explorer registry layout is an undocumented compatibility surface; ordinary-window desktop identification remains a fallback. macOS `canJoinAllSpaces` and Windows active following differ during transitions.
- Frame animation matches the upstream 0.18-second duration, not AppKit's exact scheduling/materials. RTL retains chronological time progressing left-to-right.
- System notifications, autostart after a real reboot, monitor hot-plug, other Windows versions, and all language/DPI combinations need broader end-to-end coverage.
- Forecast accuracy over long real workloads cannot be established by short runs. The upstream shifted-timestamp behavior is intentionally retained and tested; see `QuotaDock.Core/PARITY.md`.
- Authentication import is a Windows adaptation: only a valid existing auth document is copied once into an ACL-restricted isolated helper workspace. No browser cookies, conversation files, credentials, personal screenshots, quota ledgers, or local diagnostic reports are included in this contribution.

Run `./Windows/build.ps1 -SkipPublish` for the credential-free checks. See `README.md` for optional real-helper diagnostics and `PARITY.md` for the source mapping.
