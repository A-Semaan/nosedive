# Nosedive recon: how Freefall works, and what a C# Windows client needs

Written 2026-12-16 against upstream `walidboulanouar/freefall` at commit
`9f629e4` ("Safety: Return in a focused chat or text field asks first…").
Upstream moves fast; re-check anything marked *verify on sync* after each
`git merge upstream/main`.

## 1. License

`LICENSE` is the MIT License, "Copyright (c) 2026 Freefall contributors".
Nosedive keeps that text intact and appends its own copyright line.

## 2. Architecture in one picture

```
 ┌──────────── client (one per OS) ────────────┐        ┌──────────── brain (Python, src/freefall) ───────────┐
 │ capture → JPEG frames (binary WS frames)    │  WS    │ server/  Hub + Session (one per WebSocket)           │
 │ mic → PCM16 24 kHz (binary WS frames)       │ ─────▶ │ brain/loop.py  planner turn loop                     │
 │ UI Automation → element tables (ax.*)       │ JSON   │ providers/  vendor:model routing (OpenAI, Anthropic, │
 │ executes command lines (dry-run: plans only)│ ◀───── │   Gemini, OpenRouter, Ollama/LM Studio via           │
 │ Esc-twice kill switch, takeover, confirm UI │        │   openai_compatible, fake:demo)                      │
 └─────────────────────────────────────────────┘        │ safety/gate.py  risk gate → allow / confirm / block  │
                                                         │ mcp/  `freefall mcp` (stdio/HTTP tools)              │
                                                         └──────────────────────────────────────────────────────┘
```

The brain never touches the screen or input itself when a client is
connected: the client captures, the brain plans, the client acts.

## 3. The client↔brain protocol (v1)

**Source of truth:** `protocol/freefall-protocol.v1.json` (JSON Schema draft
2020-12, `additionalProperties: false` everywhere) plus `protocol/README.md`.
It is checked against the brain (`tests/test_protocol_spec.py`), the Swift
client and the Rust clients. Confidence that we can implement it from source:
**high** — the schema has examples for every payload, and I ran a real
session against the brain with the Demo model (see §7).

### Transport
- One WebSocket per session: `ws://127.0.0.1:8765/v1/session` (any other path
  is closed with 1008). Loopback only unless the user opts into a remote brain
  over `wss://`. Max message 8 MiB. The brain accepts only `Origin: null`
  (i.e. no Origin header) — browsers can't connect.
- **Text frames:** one JSON envelope `{type, id, session, ts, data}`.
  `id` 1–128 chars, `session` string or null, `ts` seconds ≥ 0. Brain frames
  always carry `id`, `session`, `ts`.
- **Binary frames:** 13-byte big-endian header `struct ">BdI"` =
  `kind:u8, ts:f64, seq:u32`, then the payload.
  - kind 1 `screen_frame` client→brain, JPEG
  - kind 2 `audio_in` client→brain, PCM16 little-endian, 24 kHz mono
  - kind 3 `voice_out` brain→client, PCM16 24 kHz mono

### Handshake
1. Client opens the socket and must send `session.create` **first, within
   10 s** (`server/__init__.py: Hub.websocket`). Anything else → close 1008.
2. Payload (`SessionCreate`): `client`, `displays[]` (`id, width_pt,
   height_pt, scale, origin[x,y]`), `modes[]`, `mode`, `input_backend`,
   `target_app`, `capabilities[]`, `drive_consent`, `capture` (`screen`|`app`),
   `confirmations`, `platform` (`windows` for us → brain plans `ctrl`
   shortcuts and Windows shell deny rules), `app_notes`, and optionally
   `owner_nonce` + `owner_proof`.
3. **Owner proof** (optional, recommended when the client starts the brain):
   start the brain with env `FREEFALL_OWNER_TOKEN` (≥32 chars). Client sends
   `owner_nonce` (32–128 ASCII alphanumerics, single use) and
   `owner_proof = HMAC-SHA256(token, "freefall owner app\n" + nonce)` hex.
   Brain answers `session.created.owner_proof = HMAC(token, "freefall owner
   brain\n" + nonce)`; the client must verify it before trusting the brain.
   A brain started with a token serves **only** its owner. Only the owner may
   *relax* settings (e.g. turn confirmations off) — Nosedive never does.
4. Brain replies `session.created` (`session, brain, provider, decider,
   routines?, voice_local, owner_proof?`) then `computer.label.updated`
   (`Listening`).

### Client → brain events
| type | payload | when |
|---|---|---|
| `session.create` | SessionCreate | first message |
| `media.frame.meta` | `seq, width, height, display, scale, changed_rect?, region?, windows?, captured?` | right after each JPEG binary frame with the same `seq` |
| `input.text.append` | `text, routine_only?, replay?` | a typed request (starts a task) |
| `input.audio.end` | `{}` | end of a push-to-talk utterance (audio went as kind-2 frames) |
| `computer.command.results` | `results[] {cmd_id, ok, at, error?, observed?}` | after executing/planning each command; `observed.via` ∈ `x-observed-via` (`dry-run`, `noop`, `hid-events`, `ax-press`, …), dry-run adds `planned[]` |
| `computer.input.nack` | `scope` (`user-input`/`escape`/`permission`), `cmd_ids[]`, `released[]` | takeover or Esc twice |
| `confirm.reply` | `confirm_id, approved` | answer to `confirm.request` |
| `client.state` | `held[], pointer{x,y}, frontmost_app?, drive_consent?, ax_focus?, …` | periodic state |
| `ax.result` | `query_id, app?, elements[], windows?, frame?` | answer to `ax.query` |
| `ax.elements` | `table, frame_seq, frame[w,h], elements?, truncated?, unchanged?` | numbered element table after a frame (Private mode only) |
| `task.activate/dismiss/finish` | `task_id` | task list controls |
| `live.start` / `live.stop` | `provider?, speak?` / `{}` | realtime voice mode |
| `memory.set`, `routines.set`, `answer.insert`, `draw.event` | see schema | optional features |

### Brain → client events
| type | payload | client duty |
|---|---|---|
| `session.created` | above | store `session` |
| `computer.label.updated` | `label, detail?` (`Listening`, `Thinking`, `Working`, `Waiting for you`, `Paused`…) | show status; on `Paused`/`Listening` drop the queue and release held input |
| `computer.commands` | `cmds[] {cmd_id, line, seq?, frame_seq?, mode?, target?, element?, ax_only?, image?}`, `turn?`, `frame_seq?` | run each line in order, reply with results |
| `computer.safety.started/finished` | `cmd_id, risk?, outcome (allow/confirm/block), reason?, target?, frame_seq?, withdrawn?` | informational; Nosedive also uses it for client-side enforcement (§5) |
| `confirm.request` | `confirm_id, cmd_id?, summary, countdown_s` (60) | **must** show native UI; reply `confirm.reply` |
| `say` | `text` | show/speak |
| `task.updated` | `task_id, state (active/queued/done/stopped), title, notes?, routine?, origin?` | task list |
| `ax.query` | `query_id, app?` | answer `ax.result` (target only) |
| `ink.draw` | `shape, params, color?, ttl_ms?` | overlay drawing (v1 ink) |
| `clock.report` | timings | optional telemetry display |
| `error` | `code, message` (`dry_run_only`, `missing_key`, `bad_event`…) | show |
| `live.state/transcript/activity` | realtime voice | optional |

### Command lines (`WireCommand.line`)
The grammar is shared by the Python, Swift and Rust parsers
(`clients/core/src/lines.rs` documents it best):

```
move X Y            click X Y [left|right|middle] [x1|x2|x3]   double X Y
drag X1 Y1 X2 Y2    scroll X Y DX DY                            type "text"
press KEY[+KEY]     hold KEY | release KEY (| hold mouse [btn])  wait MS (≤10000)
press #N  click #N  type #N "text"  focus #N                    open "App"
inspect / say / done / note / task / point …   (no input → ack as noop)
```
Aliases (`hotkey`, `doubleclick`, `rightclick`, `hover`, `sleep`, `write`…)
arrive unchanged. Coordinates are **frame pixels** of frame `frame_seq`; the
client maps them back through that frame's region (pixel centre:
`region.x + (px + 0.5) * region.w / frame.w`). Text ≤ 2,000 chars.

### Modes (`x-modes`)
`dry-run` (**default**: plan every event, post nothing), `background` (needs a
bound target app; acts via UIA/posted messages without moving the pointer),
`drive` (real `SendInput`, needs `drive_consent`), `guide` (never acts — the
client refuses every input line itself). A command whose `mode` differs from
the session mode is refused.

### Error handling
- Client errors go in `CommandResult.error`, codes from `x-client-errors`
  (`stale_target`, `no_frame_mapping`, `no_target_app`, `off_target_window`,
  `element_disabled`, `background_focus`, `bad_command: …`).
- Brain errors are `error` events; malformed events → `bad_event`; the socket
  stays open. A bad `session.create` closes with 1008.
- Reconnect = a new session (task ids are never reused across sessions).

## 4. What the macOS client does, and the Windows mapping

`app/Sources/FreefallClient` + `FreefallCore` (Swift):

| Step (macOS) | Source | Windows equivalent in Nosedive |
|---|---|---|
| Start brain with owner token, keys from Keychain as env | `BrainProcess.swift`, `BrainLaunch.swift` | `BrainProcessHost` → `freefall serve`, keys from Credential Manager |
| Connect, `session.create`, verify owner proof | `BrainConnection.swift`, `ClientSession.swift` | `BrainConnection` (ClientWebSocket, reconnect/backoff) + `ClientSession` |
| ScreenCaptureKit capture, JPEG, frame gate | `Capture.swift`, `FrameGate.swift`, `CapturePlan.swift` | Windows.Graphics.Capture (+ DXGI Desktop Duplication fallback), WIC/GDI+ JPEG |
| Accessibility tree → element tables, secure fields masked | `AX.swift`, `Elements.swift`, `SecureFieldMask.swift` | FlaUI UIA3, password fields never read |
| Execute lines (CGEvent/AX) | `Executor.swift`, `EventPoster.swift`, `InjectedInput.swift` | `SendInput` (CsWin32), UIA patterns in background mode |
| Esc twice + takeover tap | `InputTap.swift`, `Safety.swift` | `WH_KEYBOARD_LL`/`WH_MOUSE_LL` hooks |
| Confirmation pill | `UI/Overlay.swift`, `ConfirmPillTests` | native WPF confirm dialog |
| Companion/overlay, drawing | `Companion.swift`, `UI/*` | WPF transparent click-through overlay per monitor |
| Mic + speech | `Audio.swift`, `Speech.swift` | NAudio WASAPI → PCM16 24 kHz |
| Menu bar app, settings, onboarding | `FreefallApp/*` | WPF tray app + settings window |

Notable macOS behaviours to keep: confirmation default countdown is 10 s
client-side (brain backstop 60 s) and silence = **deny**; takeover only while
the agent is busy and never in background/guide; held keys/buttons are
always released on stop, failure and exit.

## 5. Safety gate: where it's enforced

**Brain** (`src/freefall/safety/gate.py`, `server/dispatch.py: WireGate`):
every command passes the gate before it is sent. It scores risk (decider
model + rules: sends, deletes, purchases, payments, credentials, risky key
combos like Shift+Delete on Windows, shell deny rules), emits
`computer.safety.started/finished` with `outcome`, and for `confirm` sends
`confirm.request` and **waits** for `confirm.reply` (label "Waiting for
you"). In live modes risky categories are always checked regardless of
config. `blocked` commands are never sent. In dry-run the gate still reports
`confirm` outcomes but does not ask (nothing executes).

**Client** (`clients/core/src/safety.rs`, Swift `Safety.swift`): mode gate per
command, guide never acts, Esc twice (`KillSwitch`, 1 s window, agent events
tagged `0x05C7D1FE` are ignored), takeover (`InputArbiter`), held-input
release, Private-mode frame guard, secure field masking, and a client without
UI **denies** every confirmation.

Nosedive adds client-side defence in depth (M7): a `ConfirmationLedger` that
refuses to execute any command whose `safety.finished` outcome was `confirm`
unless the user approved a `confirm.request` for that `cmd_id` in a native
dialog, refuses `block` outcomes outright, and a local keyword check
(send/delete/buy/pay/…) on element presses and Enter that asks natively even
if the brain didn't. There is no setting to disable any of this, and
`session.create.confirmations` is always `true`.

## 6. Existing Windows/Linux code in `clients/`

A **Rust** workspace (`clients/core`, `clients/windows`, `clients/linux`,
`clients/protocol`, `clients/brain/*`). The Windows client `freefall-windows`
is a headless CLI with real backends: WGC capture + WIC JPEG, UIA (raw COM),
background acting via patterns/posted messages, `SendInput` drive (refused —
no consent UI), LL hooks, MSI via WiX 5. Its own README says **nothing under
`src/win/` has ever run on real Windows** (type-checked only). There is no
tray app, no overlay, no voice, no confirmation UI (it denies all).

**Decision: don't reuse the Rust code at runtime; reuse its decisions.**
Nosedive's client is C#/.NET by requirement and must be maintainable by a
C# engineer; mixing a Rust core via FFI would double the toolchains and the
review surface. But the Rust core is the clearest written spec of client
behaviour, so the C# `Nosedive.Core` mirrors its *rules* (line grammar,
mapping, held-input release, takeover/Esc arbitration, element-table
ordering, secure-field rules, mode gate) and its tests are used as test-case
inspiration. We leave `clients/windows` (Rust) untouched so upstream merges
stay clean; the C# client lives in `clients/windows-dotnet/` (see PLAN.md for
why not `clients/windows/`).

Packaging bits worth borrowing later: the MSI's signed embeddable-Python
brain bundle (`clients/windows/packaging/build-msi.ps1`, hash-locked
`scripts/brain-lock-windows.txt`).

## 7. The Demo provider (no keys, no network)

`fake:demo` (`src/freefall/providers/fake.py`; `--provider demo` maps to it in
`cli.py`) streams a canned script. With a frame it plays:

```
say "This is a dry run. I plan every click and key, and post nothing."
move X Y          (640,360, or the frame centre if the frame is smaller)
click X Y
type "hello from Freefall"
done "dry run finished, nothing was sent to your apps"
```

It refuses non-dry-run modes (`error dry_run_only`). The decider `fake` and
STT `fake:search` keep everything offline. `clients/scripts/fake_brain.py`
starts the real Hub on a free loopback port, prints `PORT <n>` and serves
until stdin closes — ideal for our end-to-end test.

Verified here: a probe client sent `session.create` (platform windows), one
1280×800 JPEG + `media.frame.meta`, and `input.text.append "show me a dry
run"`; the brain answered `session.created` (provider `fake:demo`), labels
Listening→Thinking→Working→Listening, five `computer.commands` batches
(`say`, `move 640 360`, `click 640 360`, `type "hello from Freefall"`,
`done …`) each wrapped in `computer.safety.started/finished` (the `type` line
got `outcome: confirm`, "the focused element is unknown", but no
`confirm.request` since this is a dry run), and `task.updated` active→done.

Equivalent by hand: `freefall serve --provider fake:demo --decider fake --stt fake:search`.

## 8. Dependency licenses

### Python brain (installed set, `pip` metadata)
All permissive (MIT, BSD-2/3, Apache-2.0, MIT-0, MIT-CMU, PSF-2.0) except:
- **certifi — MPL-2.0** (weak, file-level copyleft). Used unmodified as a CA
  bundle; MPL obligations apply only if we modify its files. *Flag, not a
  blocker.* Pulled in by httpx.
- macOS-only pyobjc (MIT) and Windows-only pywin32 (PSF-2.0) are permissive.
- Optional `local-stt` extras (onnxruntime MIT, numpy BSD, protobuf BSD,
  sympy BSD, …) are permissive. `sounddevice` (MIT) bundles PortAudio (MIT).

No GPL/AGPL/LGPL dependency in the brain.

### Rust clients
`clients/deny.toml` enforces MIT / Apache-2.0 / Unicode-3.0 / Unlicense /
IJG only; `r-efi` is taken under MIT/Apache. Not shipped by Nosedive.

### Swift client
Apple frameworks only.

### Nosedive C# client (chosen in PLAN.md; all checked on nuget.org/GitHub)
| Package | License |
|---|---|
| NAudio (Wasapi/Core) | MIT |
| FlaUI.Core / FlaUI.UIA3 | MIT |
| Microsoft.Windows.CsWin32 (build-time generator) | MIT |
| Microsoft.Windows.SDK.NET projections (WinRT, via TFM) | MIT |
| xUnit v3, Microsoft.NET.Test.Sdk, coverlet | Apache-2.0 / MIT |
| WiX Toolset v5 (build-time only) | MS-RL — **build tool only, not shipped**; generated MSI isn't covered. Flagged. |
