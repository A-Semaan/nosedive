<h1 align="center">
  <img src="clients/windows-dotnet/src/Nosedive.Windows/Assets/nosedive.png" alt="" width="96"><br>
  Nosedive
</h1>

<p align="center">
  <a href="https://github.com/A-Semaan/nosedive/actions/workflows/nosedive-windows.yml"><img src="https://github.com/A-Semaan/nosedive/actions/workflows/nosedive-windows.yml/badge.svg" alt="Windows CI"></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-blue" alt="License: MIT"></a>
  <img src="https://img.shields.io/badge/Windows-10%2F11-0078D4" alt="Windows 10 and 11">
</p>

<p align="center"><b>An open-source voice and screen computer-use agent, with a native Windows client.</b></p>

Nosedive is a fork of [Freefall](https://github.com/walidboulanouar/freefall) by walidboulanouar, used under the MIT License. Not affiliated with Freefall or OpenAI.

You tell Nosedive what you want, by voice or in a text box. It looks at your
screen, a model plans the steps, and Nosedive shows them (dry run) or does them
with your mouse, keyboard and the app's accessibility controls. It works with
OpenAI, Anthropic, Gemini, OpenRouter, DeepSeek, or a model on your own PC
through Ollama or LM Studio.

Nosedive keeps Freefall's Python "brain" unchanged and adds a native Windows
client written in C#/.NET 10 (WPF) that speaks the same
[protocol](protocol/freefall-protocol.v1.json).

## Safe by default

- **Dry run on every launch.** Nosedive draws what it *would* do on a
  transparent overlay and never touches your mouse or keyboard. Acting modes
  are switched on per run from the tray menu, after a warning.
- **Esc twice stops everything**, immediately: actions are cancelled, held keys
  released, the connection dropped, and Nosedive won't reconnect on its own.
- **Send, delete, buy and pay always ask you** in a native dialog that needs a
  mouse click on "Allow once". No answer means no. There is no setting to turn
  this off.
- **You see what leaves your PC.** The Activity log lists every frame, message
  and audio chunk sent, and which model the brain forwards it to.
- **Keys stay in Windows Credential Manager**, never in files or logs.
- **Admin windows are off limits**: Windows doesn't let a normal app control an
  elevated window, and Nosedive tells you so instead of failing silently.

More in [docs/privacy.md](docs/privacy.md).

## Windows quickstart

Download `Nosedive-<version>-win-x64.zip` (or `-win-arm64.zip`, or the `.msi`)
from [Releases](https://github.com/A-Semaan/nosedive/releases). The builds are
not code-signed yet, so SmartScreen warns on first run: **More info → Run
anyway**, after checking the file against `SHA256SUMS.txt`.

The app needs the brain, which runs with [uv](https://docs.astral.sh/uv/):

```powershell
winget install --id=astral-sh.uv -e
git clone https://github.com/A-Semaan/nosedive; cd nosedive
uv sync --frozen --no-dev        # installs the brain's Python packages into .venv
```

Start `Nosedive.exe`, open **Settings**, set **Brain → Folder** to the
`nosedive` folder, and press **Connect**. The default model is the offline
**Demo** (`fake:demo`): no key, no network, and it only ever runs in dry run, so
you can see the whole loop safely. Type "show me a dry run" and watch the
overlay.

Build from source instead: see [docs/windows.md](docs/windows.md).

## Models

Pick the model in **Settings → Model** as `vendor:model`:

| Model string | Runs | Key |
|---|---|---|
| `fake:demo` | built-in Demo, scripted, dry run only | none |
| `chatgpt-account:` | your ChatGPT plan, signed in from Settings | none |
| `chatgpt:` | your ChatGPT plan through the Codex CLI | none |
| `ollama:<model>` | [Ollama](https://ollama.com) on this PC, e.g. `ollama:qwen3-vl` | none |
| `lmstudio:<model>` | LM Studio on this PC | none |
| `openai:<model>` | OpenAI | `OPENAI_API_KEY` |
| `anthropic:<model>` | Anthropic | `ANTHROPIC_API_KEY` |
| `gemini:<model>` | Google Gemini | `GEMINI_API_KEY` |
| `openrouter:<model id>` | any OpenRouter model | `OPENROUTER_API_KEY` |
| `deepseek:<model>` | DeepSeek | `DEEPSEEK_API_KEY` |

**Use your ChatGPT plan instead of a key**, two ways:

- **Add ChatGPT account** (Settings): signs in to OpenAI in your browser with
  OpenAI's official [Sign in with ChatGPT for open-source apps](https://developers.openai.com/siwc/token-sharing-open-source)
  (a preview). Nosedive registers itself with OpenAI on the first sign-in, keeps
  the login (refresh token) in Windows Credential Manager, renews it, and calls
  the public Responses API with your plan's usage; model `chatgpt-account:`
  (or `chatgpt-account:<model>`). No other program needed. Sign out revokes it.
- **Use ChatGPT via Codex** (Settings): goes through OpenAI's Codex CLI, which
  holds the login itself; model `chatgpt:`. Nosedive finds the Codex inside the
  OpenAI VS Code / Cursor extension, or one installed with
  `npm install -g @openai/codex`.

Claude needs an Anthropic API key.

Paste the key in Settings; it goes to Windows Credential Manager and is handed
only to the brain process Nosedive starts, only for that vendor. The full list
of providers and options is in the [brain's README](docs/freefall-README.md#use-any-model).

### Local only, with Ollama

```powershell
winget install Ollama.Ollama
ollama pull qwen3-vl
```

Then set **Model** to `ollama:qwen3-vl` and Connect. Frames, text and element
tables go to Ollama on `localhost:11434` and nowhere else.

## Voice

**Hands-free (default):** while connected, Nosedive keeps the microphone on and
listens for its name: "Nosedive" at first, or any name you give it in Settings → Voice. Say "Nosedive, open Notepad and type hello". For a
minute after a request (or after its task ends), a short follow-up that is a command, like "now
make it bold" needs no name. Speech is turned into text on this PC; anything
not addressed to Nosedive is dropped there, so nothing goes to the model, and
the screen is only sent once a request starts. "Stop" works without the name
while a task runs. Change the wake word or turn this off in **Settings →
Voice**, or mute it from the tray. It needs a speech model on this PC.

**Push-to-talk:** hold the push-to-talk keys (Ctrl+Alt+Space by default; pick or record others in
**Settings → Voice**) and speak. Speech-to-text runs on this PC by default
(`parakeet:v3`, 25 European languages; `whisper:turbo` or `whisper:small` for
99 languages). It's free and your voice never leaves the PC. It needs the brain
on Python 3.12 or 3.13 with its `local-stt` extra, plus the model, once:

```powershell
uv venv --python 3.13
uv sync --frozen --no-dev --extra local-stt
uv run --frozen --no-dev --extra local-stt freefall speech-model install parakeet:v3
```

Or set speech-to-text to `openai:gpt-4o-mini-transcribe` to use OpenAI with
an API key. To store that key while your model is something else, pick an
`openai:` model, paste the key, save, then switch back.

## Modes

| Mode | What it does |
|---|---|
| Dry run (default) | Plans and draws on the overlay; posts no input |
| Guide | Points at things; never clicks or types |
| Background | Acts inside one app you picked, through UI Automation, without moving your pointer |
| Drive | Uses your real mouse and keyboard |

## Repository layout

| Path | What |
|---|---|
| `clients/windows-dotnet/` | Nosedive's Windows client: `Nosedive.Core` (protocol, safety, planning; tested on any OS) and `Nosedive.Windows` (WPF tray app) |
| `src/freefall/` | The Python brain from upstream, unchanged |
| `protocol/` | The client↔brain protocol (JSON Schema) |
| `app/`, `clients/` (other folders) | Upstream's macOS app and Rust clients |
| `docs/nosedive/` | Recon and plan for the fork |

## Contributing

See [CONTRIBUTING.md](CONTRIBUTING.md). Upstream changes come in through a PR
that a person reviews ([scripts/sync-upstream.ps1](scripts/sync-upstream.ps1), or the "Nosedive upstream sync" workflow).

## License

MIT. See [LICENSE](LICENSE) and [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
