# Nosedive privacy

Nosedive has **no telemetry** and no account. It talks to one program: the
brain on `127.0.0.1`, which it usually starts itself. The brain sends what it
needs to plan to **the model you picked**, and to no one else.

## What is sent, while connected

| What | When | Notes |
|---|---|---|
| Screen frames (JPEG, ≤1920 px on the long edge) | Up to 2 a second by default, only while connected | Only the monitor, all monitors, or the one app window you chose in Settings. A border shows what is captured. |
| Your typed text | When you press Send | |
| Your voice (PCM audio) | Only while you hold push-to-talk (Ctrl+Alt+Space) | Goes to the speech-to-text service the brain uses; none when you use a local model and type. |
| UI element tables (names, roles, positions) | In one-app mode, when the brain asks | Password fields and other secure fields are never read. Max 150 elements. |

The **Activity log** (tray or panel → Activity log) lists every item sent, its
size, and the model it is going to. Frames and audio are listed by size only.

## Where it goes

The brain forwards to the provider in your model string: `openai:` → OpenAI,
`anthropic:` → Anthropic, `gemini:` → Google, `openrouter:` → OpenRouter (and
the model's maker), `deepseek:` → DeepSeek. With `ollama:`, `lmstudio:` or the
`fake:demo` Demo, **nothing leaves your PC**.

Nosedive gives the brain only the key of the vendor you picked, so the brain
can't send anything to another cloud provider on its own (for example for a
safety check or transcription) unless you pick that provider.

## Keys

Stored in Windows Credential Manager (DPAPI-protected, your Windows account
only). Passed to the brain process as an environment variable, never on the
command line, never written to disk or to the log. The brain's output is
filtered for the key before it is shown.

## Local files

`%APPDATA%\Nosedive\settings.json` holds settings only. Nosedive writes no
screenshots or recordings. The upstream brain may keep timing logs under
`runs/` in its folder; they stay on your PC.
