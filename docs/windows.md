# Nosedive on Windows

## Requirements

- Windows 10 version 2004 (build 19041) or later, Windows 11 recommended. x64 or Arm64.
- The brain: Python 3.11+ through [uv](https://docs.astral.sh/uv/) (`winget install --id=astral-sh.uv -e`).
- To build: the .NET 10 SDK (`winget install Microsoft.DotNet.SDK.10`).

## Build and test from source

```powershell
git clone https://github.com/A-Semaan/nosedive; cd nosedive
uv sync --frozen --no-dev

cd clients/windows-dotnet
dotnet build Nosedive.Windows.sln -c Release
$env:NOSEDIVE_PYTHON = (Resolve-Path ../../.venv/Scripts/python.exe)   # enables the Demo-brain end-to-end test
dotnet test --project tests/Nosedive.Core.Tests -c Release
dotnet run --project src/Nosedive.Windows -c Release
```

`Nosedive.Core` targets plain `net10.0`, so its tests also run on Linux and macOS.
The Windows project also builds there (`EnableWindowsTargeting`), but only runs on Windows.

Publish a single self-contained exe:

```powershell
dotnet publish src/Nosedive.Windows -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o out
```

## Run a dry run with the Demo (no keys, no network)

1. Start Nosedive. It always starts in **dry run**.
2. Settings → **Brain → Folder**: your `nosedive` checkout. Command stays `uv`.
3. Model stays `fake:demo`. Press **Connect**, then type `show me a dry run`.
4. The overlay shows a move, a click and the text it would type, labelled
   **DRY RUN**; nothing is clicked or typed.

Or run the brain yourself and turn off "Start the brain for me":

```powershell
uv run --frozen freefall serve --provider fake:demo --decider fake --stt fake:search
```

(A brain you start yourself has no owner token, so any local program can
connect to it. When Nosedive starts the brain, it pins it to Nosedive with a
random owner token.)

## Run with Ollama, fully local

```powershell
ollama pull qwen3-vl
```

Settings → Model: `ollama:qwen3-vl`. Connect. Nothing leaves your PC.

## Live modes

From the tray icon → **Mode**: Guide, Background or Drive. Each asks you first
and lasts until you quit; the next launch is dry run again.

- **Background** needs one app: Settings → *What Nosedive can see* → *One
  app's window only*, and its process name (e.g. `notepad`).
- **Esc twice** (within a second) stops everything at once and doesn't reconnect.
- Moving the mouse or typing while Nosedive acts in Drive mode takes over: it stops.

## What Windows won't let it do

- **Administrator windows.** Windows blocks a normal app from sending input to,
  or reading UI Automation of, an elevated window (UIPI). Nosedive detects this
  and tells you. Don't run Nosedive as administrator to get around it.
- **Secure desktop** (UAC prompts, Ctrl+Alt+Del, the lock screen) can't be
  seen or controlled.
- **Protected content** (DRM video, some password managers) captures as black.

## Screen capture

Windows.Graphics.Capture first (Windows 10 2004+; window capture needs it),
then DXGI Desktop Duplication for monitors. Window capture never falls back to
the whole screen. A thin orange border shows what is being captured.

## Displays and DPI

Nosedive is Per-Monitor DPI Aware v2. Everything on the wire is in physical
pixels; `CoordinateMapper` converts frames ↔ screen ↔ SendInput on mixed-DPI,
multi-monitor layouts (monitors left of or above the primary included).

## Unsigned builds and SmartScreen

Release builds are not code-signed. On first run SmartScreen says "Windows
protected your PC": click **More info → Run anyway** after checking the
download against `SHA256SUMS.txt` on the release page.

## Files

| What | Where |
|---|---|
| Settings | `%APPDATA%\Nosedive\settings.json` (no keys) |
| API keys | Windows Credential Manager, `Nosedive/<vendor>` (Control Panel → Credential Manager → Windows Credentials) |
| MSI install | `%LOCALAPPDATA%\Programs\Nosedive` (per user, no admin) |
