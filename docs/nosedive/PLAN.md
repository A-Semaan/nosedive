# Nosedive plan: a native C#/.NET Windows client for the Freefall brain

## Goal
A WPF tray app for Windows that talks to the unchanged Python brain over
protocol v1 (`protocol/freefall-protocol.v1.json`), with dry-run on by
default, native confirmations, an Esc-twice kill switch and a visible log of
what goes to which model. Upstream stays mergeable.

## Key decisions

| # | Decision | Why |
|---|---|---|
| D1 | **Client lives in `clients/windows-dotnet/`**, solution `Nosedive.Windows.sln`. *Overrides the default `clients/windows/`.* | `clients/windows/` is upstream's Rust crate (a member of `clients/Cargo.toml`'s workspace, with `src/`, `tests/`, `packaging/`). Putting a .NET solution in the same folder would interleave with files upstream edits weekly and confuse both `cargo` and `dotnet` globbing. A sibling folder gives zero merge conflicts. |
| D2 | Keep internal Python names (`src/freefall`, `freefall serve`, `FREEFALL_*` env vars, `freefall/0.2` brain id). Rename only user-facing surfaces: README, app name, window titles, tray, installer, docs. | Renaming the package touches hundreds of upstream files and every merge would conflict. The brain is an implementation detail behind the protocol. |
| D3 | Two-layer solution: **`Nosedive.Core`** (`net10.0`, no Windows APIs: protocol, line parser, planner, `CoordinateMapper`, safety, session state machine, brain launcher) and **`Nosedive.Windows`** (`net10.0-windows10.0.22621.0`, WPF: capture, input, UIA, overlay, tray). | Everything that decides is unit-tested on any OS (CI runs it on Linux and Windows); the Windows layer is thin adapters behind interfaces. |
| D4 | Reuse upstream Rust client *rules*, not code. | See RECON §6. Rust core is the clearest written client spec; C# is required for maintainability. |
| D5 | Protocol types are hand-written C# records, **verified against the schema in tests** (every example deserializes with unmapped members disallowed; every payload we send only uses schema properties and fills required ones). | The schema uses `if/then` envelopes and `x-*` annotations that generators handle poorly; a schema-driven test gives the same guarantee and stays idiomatic. |
| D6 | Coordinates: the process is Per-Monitor-V2 DPI aware; the wire uses **physical pixels** with `scale: 1` per display (as upstream's Windows client). `CoordinateMapper` is the only place that converts frame pixels ↔ physical ↔ per-monitor DIPs ↔ `SendInput` absolute units. | One tested choke point for mixed-DPI, multi-monitor and negative-origin layouts. |
| D7 | Capture: Windows.Graphics.Capture (monitor or window item) via Vortice.Direct3D11; fallback DXGI Desktop Duplication for monitors. Window capture never falls back to cropping the screen (fail closed). JPEG via WPF `JpegBitmapEncoder`. | WGC draws the system capture border and handles occluded windows; DXGI covers older/odd GPUs. |
| D8 | Input: `SendInput` via CsWin32, every record tagged `0x05C7D1FE` in `dwExtraInfo` (upstream's tag) so our hooks ignore our own input. UIA via FlaUI.UIA3. Mic via NAudio WASAPI, resampled in Core to PCM16 24 kHz mono. | As requested; all MIT. |
| D9 | Keys: API key stored in Windows Credential Manager (`CredWrite`, target `Nosedive/<vendor>`), passed to the brain process only as its env var (`OPENAI_API_KEY`, …); never logged, never in settings JSON. Settings JSON in `%APPDATA%\Nosedive\settings.json`. | No plaintext secrets on disk. |
| D10 | Owner proof: the app starts the brain with a random `FREEFALL_OWNER_TOKEN`, proves it in `session.create` and verifies the brain's proof back, so a stray local process can't impersonate the brain or hijack it. | Upstream protocol feature; cheap. |
| D11 | Safety is enforced in the client too (defence in depth): mode gate, guide never acts, dry-run never posts, a `ConfirmationLedger` that refuses any command the brain marked `confirm` without a matching user approval, local sensitive-keyword check, native confirm dialog (deny on timeout, click-only approve), `confirmations: true` always. **No setting bypasses any of it.** | Brief M7. |
| D12 | Live modes (`background`, `drive`) ship but are behind an explicit per-session switch with a warning; the app starts in dry-run every launch. Drive requires the consent checkbox each time. | Dry-run default; never surprise-act. |

## File layout

```
clients/windows-dotnet/
  Nosedive.Windows.sln
  Directory.Build.props        net10, nullable, warnings as errors, analyzers
  Directory.Packages.props     central package versions
  global.json                  .NET 10 SDK
  src/Nosedive.Core/
    Protocol/   EventTypes, Envelope + ProtocolJson, Messages (records), MediaFrame, OwnerProof, TaskId
    Commands/   CommandLine (parser), ParsedLine, PlannedEvent, EventPlanner, HeldInput, KeyNames
    Geometry/   PhysicalRect, DisplayInfo, DisplayLayout, FrameMapping, CoordinateMapper, FrameSizing
    Safety/     KillSwitch, InputArbiter, ModeGate, ConfirmationLedger, SensitiveActionDetector, ConfirmationBroker
    Accessibility/ AxNode, UiaRoles, ElementTableBuilder
    Audio/      PcmResampler (→ PCM16 24 kHz mono)
    Brain/      ProviderSpec, ApiKeyEnv, BrainLaunchOptions, BrainProcessHost, ReconnectPolicy
    Session/    ClientSession (actor loop), interfaces (IBrainTransport, IScreenSource, IInputSink, IAccessibilitySource, ISessionObserver), WebSocketTransport, SessionSupervisor
    Logging/    TrafficLog (what went to which model)
  src/Nosedive.Windows/        WPF tray app
    App, Tray/, Views/ (Panel, Settings, Confirm, About, Log), Overlay/, Capture/, Input/, Automation/, Audio/, Hotkeys/, Security/ (CredentialStore, Elevation), Native (CsWin32 NativeMethods.txt)
  tests/Nosedive.Core.Tests/   xUnit: protocol vs schema, parser, CoordinateMapper, safety, ledger, resampler, element table, E2E with the Demo brain
  packaging/                   publish + WiX v5 MSI
scripts/sync-upstream.ps1
.github/workflows/nosedive-windows.yml, nosedive-release.yml, nosedive-upstream-sync.yml
docs/nosedive/ (RECON, PLAN), docs/windows.md, docs/privacy.md, THIRD_PARTY_NOTICES.md
```

## Milestones (one branch + squash-merged PR each)

| M | Scope | Done when |
|---|---|---|
| M1 Skeleton | solution, Core protocol + transport + reconnect + brain launcher + session loop, tray, settings, Credential Manager, minimal CI | Core tests green; app builds |
| M2 Capture | WGC/DXGI capture, scope (screen/monitor/window), downscale + JPEG, fps cap, capture border | frame sizing + mapping tests |
| M3 Voice | `RegisterHotKey` push-to-talk, NAudio mic → 24 kHz PCM16 `audio_in`, `input.audio.end`, text box | resampler tests |
| M4 Actions | parser, planner, held input, `SendInput` executor; dry-run renders on overlay | parser/planner tests |
| M5 UIA | FlaUI tree → element tables, background acting via patterns, timeouts for slow/empty trees | element table tests |
| M6 Overlay | per-monitor transparent click-through windows, markers, status | mapper tests (mixed DPI) |
| M7 Safety | LL hook kill switch, confirm dialog + ledger, traffic log window, elevated-window detection | safety tests |
| M8 Packaging/CI | PR CI (Windows build+tests, Python tests), release on `v*` (win-x64/arm64 zip + MSI) | workflows green |
| M9 Upstream sync | `scripts/sync-upstream.ps1`, weekly PR workflow | workflow lint |
| M10 Docs | README, docs/windows.md, docs/privacy.md, CONTRIBUTING, notices | — |

The E2E smoke test (Demo brain, dry-run, assert actions rendered not executed)
lands with M4 once there is an executor to prove is *not* called.

## Risks
- **No Windows machine in the build environment.** Everything OS-neutral is
  tested in CI on Linux and `windows-latest`; WGC/DXGI/SendInput/UIA/hooks/
  overlay are compiled but only manually testable on a real desktop. The
  final report lists exactly what ran where.
- WGC interop details (CsWinRT `FromAbi`, D3D staging copies) are easy to
  get subtly wrong; DXGI fallback and clear errors mitigate.
- Upstream churn in the line grammar or schema → our schema tests fail on
  the weekly sync PR, which is the point.
- `RegisterHotKey` gives key-down only; push-to-talk release is detected by
  polling `GetAsyncKeyState` while recording.
- Elevated target windows can't receive our input or hooks (UIPI); we
  detect and say so rather than fail silently.
- The upstream CI (`ci.yml`: macOS, Rust, CodeQL, Scorecard) runs on the fork
  too and may fail for reasons unrelated to Nosedive (macOS runners,
  billing). Our own workflow is the gate for Nosedive PRs.
