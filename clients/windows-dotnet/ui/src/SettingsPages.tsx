import { useCallback, useEffect, useRef, useState, type ReactNode } from "react";
import { host, type Hotkey, type ScopeKind, type Settings, type SpeechState } from "./host";
import {
  AlertIcon,
  ChipIcon,
  CursorIcon,
  DownloadIcon,
  KeyIcon,
  LayersIcon,
  MicIcon,
  MonitorIcon,
  ShieldIcon,
  SparkIcon,
  StopIcon,
  WindowIcon,
} from "./icons";

// ------------------------------------------------------------------ shared draft + save bar

function useDraft(settings: Settings) {
  const [draft, setDraft] = useState(settings);
  const [error, setError] = useState<string | null>(null);
  const [saved, setSaved] = useState(false);
  const [apiKey, setApiKey] = useState("");
  useEffect(() => setDraft(settings), [settings]);
  const dirty = JSON.stringify(draft) !== JSON.stringify(settings) || apiKey.length > 0;
  const set = useCallback(<K extends keyof Settings>(key: K, value: Settings[K]) => {
    setSaved(false);
    setDraft((d) => ({ ...d, [key]: value }));
  }, []);
  const save = async () => {
    setError(null);
    try {
      await host.call<Settings>("settings.save", { settings: draft, apiKey: apiKey || null });
      setApiKey("");
      setSaved(true);
      setTimeout(() => setSaved(false), 2400);
    } catch (e) {
      setError((e as Error).message);
    }
  };
  const reset = () => {
    setDraft(settings);
    setApiKey("");
    setError(null);
  };
  return { draft, set, dirty, save, reset, error, saved, apiKey, setApiKey };
}

function SaveBar({ d }: { d: ReturnType<typeof useDraft> }) {
  if (!d.dirty && !d.error && !d.saved) return null;
  return (
    <div className="savebar">
      <span className={`hint${d.error ? " bad" : d.saved ? " ok" : ""}`}>{d.error ?? (d.saved ? "Saved." : "You have unsaved changes.")}</span>
      {d.dirty && (
        <>
          <button className="btn ghost" onClick={d.reset}>
            Discard
          </button>
          <button className="btn primary" onClick={d.save}>
            Save changes
          </button>
        </>
      )}
    </div>
  );
}

function Page({ title, lede, children }: { title: string; lede: string; children: ReactNode }) {
  return (
    <div className="page">
      <div className="page-head">
        <div>
          <h1>{title}</h1>
          <p className="lede">{lede}</p>
        </div>
      </div>
      {children}
    </div>
  );
}

function Card({ icon, title, sub, children }: { icon: ReactNode; title: string; sub?: string; children: ReactNode }) {
  return (
    <section className="card">
      <div className="card-head">
        <span className="card-icon">{icon}</span>
        <div>
          <h3>{title}</h3>
          {sub && <p>{sub}</p>}
        </div>
      </div>
      {children}
    </section>
  );
}

export function Toggle({ on, onChange, label }: { on: boolean; onChange: (v: boolean) => void; label: string }) {
  return <button type="button" role="switch" aria-checked={on} aria-label={label} className={`toggle${on ? " on" : ""}`} onClick={() => onChange(!on)} />;
}

// ------------------------------------------------------------------ models

export const providerPresets: { value: string; label: string }[] = [
  { value: "chatgpt-account:", label: "ChatGPT plan (signed in here)" },
  { value: "chatgpt:", label: "ChatGPT plan through Codex" },
  { value: "openai:gpt-5.2", label: "OpenAI API · GPT-5.2" },
  { value: "anthropic:claude-opus-5-5", label: "Anthropic API · Claude Opus 5.5" },
  { value: "gemini:gemini-3-pro", label: "Google API · Gemini 3 Pro" },
  { value: "openrouter:qwen/qwen3-vl-235b-a22b-instruct", label: "OpenRouter · Qwen3-VL" },
  { value: "ollama:qwen3-vl", label: "Ollama on this PC · Qwen3-VL" },
  { value: "lmstudio:qwen3-vl", label: "LM Studio on this PC · Qwen3-VL" },
  { value: "fake:demo", label: "Offline demo (no key, no network)" },
];

export function useAccount() {
  const [signedIn, setSignedIn] = useState<boolean | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  useEffect(() => {
    void host.call<{ signedIn: boolean }>("account.state").then((s) => setSignedIn(s.signedIn));
  }, []);
  const signIn = async () => {
    setBusy(true);
    setError(null);
    try {
      const s = await host.call<{ signedIn: boolean }>("account.signIn");
      setSignedIn(s.signedIn);
      return s.signedIn;
    } catch (e) {
      setError((e as Error).message);
      return false;
    } finally {
      setBusy(false);
    }
  };
  const signOut = async () => {
    setBusy(true);
    try {
      const s = await host.call<{ signedIn: boolean }>("account.signOut");
      setSignedIn(s.signedIn);
    } finally {
      setBusy(false);
    }
  };
  return { signedIn, busy, error, signIn, signOut };
}

export function useKeyState(provider: string) {
  const [text, setText] = useState("");
  useEffect(() => {
    let live = true;
    void host.call<string>("settings.keyState", { provider }).then((t) => live && setText(t));
    return () => {
      live = false;
    };
  }, [provider]);
  return text;
}

export function Models({ settings }: { settings: Settings }) {
  const d = useDraft(settings);
  const account = useAccount();
  const keyState = useKeyState(d.draft.provider);
  const [codex, setCodex] = useState<{ state: string; text: string } | null>(null);
  const [codexNote, setCodexNote] = useState<string | null>(null);
  const preset = providerPresets.some((p) => p.value === d.draft.provider);
  const needsKey = /^(openai|anthropic|gemini|openrouter):/.test(d.draft.provider);

  useEffect(() => {
    void host.call<{ state: string; text: string }>("codex.status").then(setCodex);
  }, []);

  return (
    <Page title="Models" lede="Pick the model that sees your screen and decides what to do. Keys stay in Windows Credential Manager, never in a file.">
      <Card icon={<SparkIcon />} title="Model" sub="vendor:model. Local models stay on this computer.">
        <div className="grid-2">
          <div className="field">
            <label>Model</label>
            <select className="select" value={preset ? d.draft.provider : "custom"} onChange={(e) => e.target.value !== "custom" && d.set("provider", e.target.value)}>
              {providerPresets.map((p) => (
                <option key={p.value} value={p.value}>
                  {p.label}
                </option>
              ))}
              <option value="custom">Something else…</option>
            </select>
          </div>
          <div className="field">
            <label>As text</label>
            <input className="input" value={d.draft.provider} onChange={(e) => d.set("provider", e.target.value.trim())} spellCheck={false} />
          </div>
        </div>
        {needsKey && (
          <div className="field" style={{ marginTop: 14 }}>
            <label>API key</label>
            <input className="input" type="password" value={d.apiKey} onChange={(e) => d.setApiKey(e.target.value)} placeholder="Paste a key to store or replace it" />
            <span className="hint">{keyState}</span>
          </div>
        )}
        {!needsKey && keyState && (
          <p className="hint" style={{ margin: "12px 0 0" }}>
            {keyState}
          </p>
        )}
      </Card>

      <Card icon={<KeyIcon />} title="ChatGPT plan" sub="Use your ChatGPT subscription instead of an API key.">
        <div className="row">
          <div className="grow">
            <div className="row-title">ChatGPT account</div>
            <div className="row-sub">
              {account.error ??
                (account.signedIn
                  ? "Signed in. Nosedive keeps the login in Windows Credential Manager and renews it."
                  : "Opens OpenAI's sign-in in your browser. No Codex needed.")}
            </div>
          </div>
          {account.signedIn ? (
            <>
              {d.draft.provider !== "chatgpt-account:" && (
                <button className="btn sm" onClick={() => d.set("provider", "chatgpt-account:")}>
                  Use it
                </button>
              )}
              <button className="btn ghost sm" disabled={account.busy} onClick={account.signOut}>
                Sign out
              </button>
            </>
          ) : (
            <button
              className="btn primary sm"
              disabled={account.busy}
              onClick={async () => {
                if (await account.signIn()) d.set("provider", "chatgpt-account:");
              }}
            >
              {account.busy ? "Waiting for the browser…" : "Sign in with ChatGPT"}
            </button>
          )}
        </div>
        <div className="row">
          <div className="grow">
            <div className="row-title">Through Codex</div>
            <div className="row-sub">{codexNote ?? codex?.text ?? "Checking…"}</div>
          </div>
          <button
            className="btn sm"
            onClick={async () => {
              if (codex?.state === "ChatGpt") d.set("provider", "chatgpt:");
              else setCodexNote(await host.call<string>("codex.login"));
            }}
          >
            {codex?.state === "ChatGpt" ? "Use Codex" : "Sign in to Codex"}
          </button>
        </div>
      </Card>

      <Card icon={<ChipIcon />} title="Brain" sub="The local program that talks to the model. Leave it as it is unless you know you need to change it.">
        <div className="row">
          <div className="grow">
            <div className="row-title">Start the brain for me</div>
            <div className="row-sub">Off means Nosedive connects to a brain you started yourself on the port below.</div>
          </div>
          <Toggle on={d.draft.manageBrain} onChange={(v) => d.set("manageBrain", v)} label="Start the brain for me" />
        </div>
        <div className="grid-2" style={{ marginTop: 6 }}>
          <div className="field">
            <label>Command</label>
            <input className="input" value={d.draft.brainExecutable} onChange={(e) => d.set("brainExecutable", e.target.value)} spellCheck={false} />
          </div>
          <div className="field">
            <label>Port</label>
            <input className="input" inputMode="numeric" value={String(d.draft.brainPort)} onChange={(e) => d.set("brainPort", Number(e.target.value.replace(/\D/g, "")) || 0)} />
          </div>
        </div>
        <div className="field" style={{ marginTop: 14 }}>
          <label>Folder</label>
          <input
            className="input"
            value={d.draft.brainWorkingDirectory ?? ""}
            onChange={(e) => d.set("brainWorkingDirectory", e.target.value || null)}
            placeholder="The Nosedive checkout (the folder with pyproject.toml)"
            spellCheck={false}
          />
        </div>
      </Card>
      <SaveBar d={d} />
    </Page>
  );
}

// ------------------------------------------------------------------ voice

export function useSpeech(spec: string) {
  const [state, setState] = useState<SpeechState | null>(null);
  const [progress, setProgress] = useState<{ text: string; fraction: number | null } | null>(null);
  const [message, setMessage] = useState<string | null>(null);
  const refresh = useCallback(() => {
    void host.call<SpeechState>("speech.status", { spec }).then(setState);
  }, [spec]);
  useEffect(() => {
    setMessage(null);
    refresh();
  }, [refresh]);
  useEffect(() => host.on("speechProgress", setProgress), []);
  const download = async () => {
    setMessage(null);
    setProgress({ text: "Starting…", fraction: null });
    try {
      const error = await host.call<string | null>("speech.download", { spec });
      setMessage(error ?? "Voice is ready. Saved.");
      if (!error) setState((s) => (s ? { ...s, ready: true } : s));
      return !error;
    } catch (e) {
      setMessage((e as Error).message);
      return false;
    } finally {
      setProgress(null);
      refresh();
    }
  };
  const cancel = () => host.call("speech.cancel");
  return { state, progress, message, download, cancel };
}

const modifierBits = { ctrl: 0x2, alt: 0x1, shift: 0x4, win: 0x8 };

export function Voice({ settings }: { settings: Settings }) {
  const d = useDraft(settings);
  const speech = useSpeech(d.draft.speechToText);
  const [hotkeys, setHotkeys] = useState<Hotkey[]>([]);
  const [recording, setRecording] = useState(false);
  const [hotkeyNote, setHotkeyNote] = useState<string | null>(null);
  const recorder = useRef<HTMLButtonElement>(null);

  const loadHotkeys = useCallback((modifiers: number, key: number) => {
    void host.call<Hotkey[]>("hotkey.list", { modifiers, key }).then(setHotkeys);
  }, []);
  useEffect(() => loadHotkeys(settings.pushToTalkModifiers, settings.pushToTalkKey), [settings, loadHotkeys]);

  const selected = hotkeys.find((h) => h.modifiers === d.draft.pushToTalkModifiers && h.key === d.draft.pushToTalkKey);

  const onRecordKey = async (e: React.KeyboardEvent) => {
    if (e.key === "Tab" && !e.ctrlKey && !e.altKey && !e.shiftKey && !e.metaKey) return;
    e.preventDefault();
    if (["Control", "Alt", "Shift", "Meta"].includes(e.key)) return; // wait for the key that goes with them
    let modifiers = 0;
    if (e.ctrlKey) modifiers |= modifierBits.ctrl;
    if (e.altKey) modifiers |= modifierBits.alt;
    if (e.shiftKey) modifiers |= modifierBits.shift;
    if (e.metaKey) modifiers |= modifierBits.win;
    const check = await host.call<{ label: string; free: boolean; problem: string | null }>("hotkey.check", { modifiers, key: e.keyCode });
    if (check.problem) setHotkeyNote(check.problem);
    else if (!check.free) setHotkeyNote(`${check.label} is taken by another app. Try another.`);
    else {
      d.set("pushToTalkModifiers", modifiers);
      d.set("pushToTalkKey", e.keyCode);
      loadHotkeys(modifiers, e.keyCode);
      setHotkeyNote(`${check.label} is free. Save to use it.`);
      setRecording(false);
      recorder.current?.blur();
    }
  };

  const local = !d.draft.speechToText.startsWith("openai:");

  return (
    <Page title="Voice" lede="Talk to it hands-free by name, or hold a shortcut. Speech can be turned into text on this PC, so your voice never leaves it.">
      <Card icon={<MicIcon />} title="Hands-free" sub="The microphone stays on while connected. Only what starts with its name is sent on.">
        <div className="row">
          <div className="grow">
            <div className="row-title">Listen for its name</div>
            <div className="row-sub">A clear follow-up within a minute needs no name. Needs a speech model on this PC.</div>
          </div>
          <Toggle on={d.draft.handsFree} onChange={(v) => d.set("handsFree", v)} label="Listen hands-free" />
        </div>
        <div className="field" style={{ marginTop: 4 }}>
          <label>Its name</label>
          <input className="input" value={d.draft.wakeWord} maxLength={40} onChange={(e) => d.set("wakeWord", e.target.value)} />
          <span className="hint">Names of 5 or more letters are heard more reliably. Say “{d.draft.wakeWord || "Nosedive"}, open Notepad”.</span>
        </div>
      </Card>

      <Card icon={<KeyIcon />} title="Push-to-talk" sub="Hold the keys and speak; let go to send.">
        <div className="grid-2">
          <div className="field">
            <label>Shortcut</label>
            <select
              className="select"
              value={selected ? `${selected.modifiers}:${selected.key}` : ""}
              onChange={(e) => {
                const [m, k] = e.target.value.split(":").map(Number);
                d.set("pushToTalkModifiers", m);
                d.set("pushToTalkKey", k);
                setHotkeyNote(null);
              }}
            >
              {hotkeys.map((h) => (
                <option key={`${h.modifiers}:${h.key}`} value={`${h.modifiers}:${h.key}`}>
                  {h.label}
                  {h.free ? "" : " (taken)"}
                </option>
              ))}
            </select>
          </div>
          <div className="field">
            <label>Or record your own</label>
            <button
              ref={recorder}
              className="input"
              style={{ textAlign: "left", cursor: "pointer", color: recording ? "var(--teal-3)" : "var(--text-3)" }}
              onFocus={() => setRecording(true)}
              onBlur={() => setRecording(false)}
              onKeyDown={onRecordKey}
            >
              {recording ? "Press the keys now…" : "Click here, then press the keys"}
            </button>
          </div>
        </div>
        <p className={`hint${selected && !selected.free ? " bad" : ""}`} style={{ margin: "10px 0 0" }}>
          {hotkeyNote ?? (selected && !selected.free ? "Another app uses these keys. Pick or record others." : selected ? `Hold ${selected.label} and speak.` : "")}
        </p>
      </Card>

      <Card icon={<LayersIcon />} title="Speech to text" sub="Parakeet and Whisper run on this PC: free, no key. OpenAI uses your API key.">
        <div className="field">
          <label>Speech model</label>
          <select className="select" value={d.draft.speechToText} onChange={(e) => d.set("speechToText", e.target.value)} disabled={!!speech.progress}>
            <option value="parakeet:v3">Parakeet v3 · on this PC · 25 European languages</option>
            <option value="whisper:turbo">Whisper Turbo · on this PC · 99 languages</option>
            <option value="whisper:small">Whisper Small · on this PC · smaller and faster</option>
            <option value="openai:gpt-4o-mini-transcribe">OpenAI transcribe · uses your API key</option>
            {!["parakeet:v3", "whisper:turbo", "whisper:small", "openai:gpt-4o-mini-transcribe"].includes(d.draft.speechToText) && (
              <option value={d.draft.speechToText}>{d.draft.speechToText}</option>
            )}
          </select>
        </div>
        {local && (
          <div className="row" style={{ marginTop: 14, borderTop: 0, paddingTop: 0 }}>
            <div className="grow">
              <div className={`row-sub${speech.state?.ready ? "" : ""}`} style={{ color: speech.state?.ready ? "var(--teal-3)" : undefined }}>
                {speech.progress?.text ?? speech.message ?? speech.state?.text ?? "Checking…"}
              </div>
              {speech.progress && (
                <div className={`progress${speech.progress.fraction == null ? " indeterminate" : ""}`} style={{ marginTop: 8 }}>
                  <i style={{ width: speech.progress.fraction != null ? `${speech.progress.fraction * 100}%` : undefined }} />
                </div>
              )}
            </div>
            {speech.progress ? (
              <button className="btn sm" onClick={speech.cancel}>
                Cancel
              </button>
            ) : (
              speech.state?.known &&
              !speech.state.ready && (
                <button className="btn primary sm" onClick={speech.download}>
                  <DownloadIcon size={15} /> Download
                </button>
              )
            )}
          </div>
        )}
      </Card>
      <SaveBar d={d} />
    </Page>
  );
}

// ------------------------------------------------------------------ what it sees

const scopes: { kind: ScopeKind; title: string; sub: string; icon: ReactNode }[] = [
  { kind: "PrimaryMonitor", title: "Main monitor", sub: "Your primary display.", icon: <MonitorIcon /> },
  { kind: "Monitor", title: "One monitor", sub: "Pick a display by number.", icon: <MonitorIcon /> },
  { kind: "AllMonitors", title: "All monitors", sub: "Every display, side by side.", icon: <LayersIcon /> },
  { kind: "AppWindow", title: "One app only", sub: "Private mode: only that window is shared.", icon: <WindowIcon /> },
];

export function Vision({ settings }: { settings: Settings }) {
  const d = useDraft(settings);
  return (
    <Page title="What it sees" lede="Only this is shared with the model, and a frame on your screen always shows it while connected.">
      <section className="card">
        <div className="grid-2">
          {scopes.map((s) => (
            <button key={s.kind} className={`choice${d.draft.captureScope === s.kind ? " on" : ""}`} onClick={() => d.set("captureScope", s.kind)}>
              <span className="card-icon">{s.icon}</span>
              <span>
                <div className="choice-title">{s.title}</div>
                <div className="choice-sub">{s.sub}</div>
              </span>
              <span className="radio" />
            </button>
          ))}
        </div>
        {d.draft.captureScope === "Monitor" && (
          <div className="field" style={{ marginTop: 16, maxWidth: 220 }}>
            <label>Monitor number</label>
            <input className="input" inputMode="numeric" value={String(d.draft.monitorId)} onChange={(e) => d.set("monitorId", Number(e.target.value.replace(/\D/g, "")) || 0)} />
            <span className="hint">1 is your primary display.</span>
          </div>
        )}
        {d.draft.captureScope === "AppWindow" && (
          <div className="field" style={{ marginTop: 16, maxWidth: 320 }}>
            <label>App</label>
            <input className="input" value={d.draft.appProcessName ?? ""} onChange={(e) => d.set("appProcessName", e.target.value || null)} placeholder="Process name, for example notepad" spellCheck={false} />
          </div>
        )}
      </section>
      <Card icon={<CursorIcon />} title="Frame rate" sub="How often it may look at the screen. Lower sends less.">
        <div className="row">
          <input
            type="range"
            min={0.5}
            max={5}
            step={0.5}
            value={d.draft.maxFramesPerSecond}
            onChange={(e) => d.set("maxFramesPerSecond", Number(e.target.value))}
            style={{ flex: 1, accentColor: "var(--teal)" }}
          />
          <span className="kbd">{d.draft.maxFramesPerSecond} / s</span>
        </div>
      </Card>
      <SaveBar d={d} />
    </Page>
  );
}

// ------------------------------------------------------------------ safety

export function Safety({ settings }: { settings: Settings }) {
  const d = useDraft(settings);
  return (
    <Page title="Safety" lede="These rules are built in. Some can be tuned; none can be turned off.">
      <Card icon={<ShieldIcon />} title="Always on">
        <div className="row">
          <div className="grow">
            <div className="row-title">Starts in dry run, every time</div>
            <div className="row-sub">It shows what it would do and never acts. A live mode is switched on for one run at a time.</div>
          </div>
        </div>
        <div className="row">
          <div className="grow">
            <div className="row-title">
              Press <span className="kbd">Esc</span> twice to stop everything
            </div>
            <div className="row-sub">Cancels every action, lets go of any held keys and disconnects, from anywhere.</div>
          </div>
          <StopIcon />
        </div>
        <div className="row">
          <div className="grow">
            <div className="row-title">Send, delete, buy and pay always ask you first</div>
            <div className="row-sub">A Windows dialog asks; only a real mouse click allows it. No answer means no.</div>
          </div>
          <AlertIcon />
        </div>
      </Card>
      <Card icon={<AlertIcon />} title="Confirmation time" sub="How long the dialog waits before it answers no for you.">
        <div className="row">
          <input
            type="range"
            min={5}
            max={60}
            step={1}
            value={d.draft.confirmTimeoutSeconds}
            onChange={(e) => d.set("confirmTimeoutSeconds", Number(e.target.value))}
            style={{ flex: 1, accentColor: "var(--teal)" }}
          />
          <span className="kbd">{d.draft.confirmTimeoutSeconds} s</span>
        </div>
      </Card>
      <SaveBar d={d} />
    </Page>
  );
}

// ------------------------------------------------------------------ about

export function About({ version }: { version: string }) {
  const [text, setText] = useState("");
  useEffect(() => {
    void host.call<string>("about.text").then(setText);
  }, []);
  return (
    <Page title="About" lede={`Nosedive for Windows ${version}`}>
      <section className="card">
        <p style={{ margin: 0, color: "var(--text-2)" }}>
          Nosedive is a fork of Freefall by walidboulanouar, used under the MIT License. Not affiliated with Freefall or OpenAI.
        </p>
      </section>
      <section className="card">
        <div className="label" style={{ marginBottom: 10 }}>
          License and open-source notices
        </div>
        <div className="licenses">{text}</div>
      </section>
    </Page>
  );
}
