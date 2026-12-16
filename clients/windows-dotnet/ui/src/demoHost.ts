// A stand-in for the Windows app, used only when the page runs in a normal browser (npm run dev).
// It never acts on anything: it just plays back plausible states so the interface can be designed.

import type { ActivityEntry, EventMap, FeedItem, Host, Hotkey, InitState, Mode, Settings, Status } from "./host";

export function createDemoHost(): Host {
  const params = new URLSearchParams(location.search);
  const handlers = new Map<string, Set<(data: unknown) => void>>();
  const emit = <K extends keyof EventMap>(event: K, data: EventMap[K]) => handlers.get(event)?.forEach((h) => h(data));
  let feedId = 1;
  const now = () => new Date().toTimeString().slice(0, 8);

  const settings: Settings = {
    provider: "chatgpt-account:",
    manageBrain: true,
    brainExecutable: "uv",
    brainWorkingDirectory: "C:\\PersonalProjects\\nosedive",
    brainPort: 8765,
    captureScope: "PrimaryMonitor",
    monitorId: 1,
    appProcessName: null,
    maxFramesPerSecond: 2,
    maxFrameLongEdge: 1920,
    dryRun: true,
    confirmTimeoutSeconds: 10,
    pushToTalkModifiers: 0x2 | 0x4,
    pushToTalkKey: 0x20,
    voice: true,
    speechToText: "parakeet:v3",
    handsFree: true,
    wakeWord: "Nova",
    nameChosen: true,
    setupDone: params.get("screen") !== "wizard",
  };

  const status: Status = {
    connected: false,
    connecting: false,
    label: "Not connected",
    mode: "dryRun",
    provider: settings.provider,
    sees: "Primary monitor",
    name: settings.wakeWord,
    listening: false,
    muted: false,
    pushToTalk: "Ctrl+Shift+Space",
    stopSwitch: true,
  };

  const feed: FeedItem[] = [];
  const activity: ActivityEntry[] = [];
  const push = (kind: FeedItem["kind"], text: string, dryRun?: boolean) => {
    const item = { id: feedId++, kind, text, time: now(), dryRun };
    feed.push(item);
    emit("feed", item);
  };
  const log = (direction: ActivityEntry["direction"], kind: string, summary: string, bytes = 0) => {
    const e = { time: now(), direction, kind, destination: direction === "toBrain" ? "ChatGPT (gpt-5.2)" : "", summary, bytes };
    activity.push(e);
    emit("activity", e);
  };
  const setStatus = (patch: Partial<Status>) => {
    Object.assign(status, patch);
    emit("status", { ...status });
  };
  const wait = (ms: number) => new Promise((r) => setTimeout(r, ms));

  if (params.get("screen") === "busy") {
    status.connected = true;
    status.listening = true;
    status.label = "Working";
    const seed: [FeedItem["kind"], string, boolean?][] = [
      ["note", "Connected to the brain: chatgpt-account:gpt-5.2."],
      ["user", "Open Notepad and write a short shopping list"],
      ["task", "Open Notepad and write a short shopping list"],
      ["action", "open notepad", true],
      ["action", "type \"Milk, eggs, bread, coffee\"", true],
      ["assistant", "Notepad is open. I'd type the list next: milk, eggs, bread and coffee."],
    ];
    for (const [k, t, d] of seed) feed.push({ id: feedId++, kind: k, text: t, time: now(), dryRun: d });
    for (let i = 0; i < 14; i++) {
      activity.push({
        time: now(),
        direction: i % 3 === 0 ? "toBrain" : i % 3 === 1 ? "fromBrain" : "local",
        kind: ["frame", "command", "say", "confirm"][i % 4],
        destination: i % 3 === 0 ? "ChatGPT (gpt-5.2)" : "",
        summary: ["1920×1080 JPEG of monitor 1", "c12: click 640 410", "\"Notepad is open.\"", "safety check passed"][i % 4],
        bytes: i % 4 === 0 ? 182_340 : 0,
      });
    }
  }

  const hotkeys: Hotkey[] = [
    { modifiers: 0x2 | 0x4, key: 0x20, label: "Ctrl+Shift+Space", free: true },
    { modifiers: 0x2 | 0x1, key: 0x20, label: "Ctrl+Alt+Space", free: false },
    { modifiers: 0x8, key: 0x48, label: "Win+H", free: false },
    { modifiers: 0x2 | 0x1, key: 0x56, label: "Ctrl+Alt+V", free: true },
  ];

  async function run(text: string) {
    push("user", text);
    log("toBrain", "task", JSON.stringify(text));
    setStatus({ label: "Thinking" });
    await wait(900);
    push("task", text);
    setStatus({ label: "Working" });
    await wait(700);
    log("toBrain", "frame", "1920×1080 JPEG of monitor 1", 176_220);
    push("action", "open notepad", status.mode === "dryRun");
    await wait(800);
    push("action", 'type "Hello from Nosedive"', status.mode === "dryRun");
    await wait(600);
    push("assistant", "Done. In dry run I only showed what I'd do.");
    setStatus({ label: "Listening" });
  }

  const methods: Record<string, (args: any) => unknown> = {
    "app.init": (): InitState => ({ version: "0.2.0", settings: { ...settings }, status: { ...status }, feed: [...feed] }),
    "session.connect": async () => {
      setStatus({ connecting: true, label: "Connecting" });
      await wait(900);
      push("note", "Connected to the brain: chatgpt-account:gpt-5.2.");
      setStatus({ connecting: false, connected: true, label: "Listening", listening: settings.handsFree });
    },
    "session.stop": () => {
      push("system", "Stopped: stopped from the app. Press Connect to start again.");
      setStatus({ connected: false, label: "Stopped", listening: false });
    },
    "session.send": ({ text }: { text: string }) => {
      if (!status.connected) {
        push("system", "Not connected. Press Connect first.");
        return;
      }
      void run(text);
    },
    "session.setMode": ({ mode }: { mode: Mode }) => {
      if (mode !== "dryRun" && !confirm(`Leave dry run for ${mode}? (In the app this is a native dialog.)`)) return status.mode;
      setStatus({ mode });
      return mode;
    },
    "session.mute": ({ muted }: { muted: boolean }) => setStatus({ muted }),
    "settings.save": ({ settings: s }: { settings: Settings }) => {
      Object.assign(settings, s);
      setStatus({ name: settings.wakeWord, provider: settings.provider });
      return { ...settings };
    },
    "settings.keyState": ({ provider }: { provider: string }) =>
      /^(openai|anthropic|gemini|openrouter):/.test(provider) ? "No key stored yet. It is saved in Windows Credential Manager, never in a file." : "This model needs no key.",
    "account.state": () => ({ signedIn: settings.provider.startsWith("chatgpt-account") }),
    "account.signIn": async () => {
      await wait(1200);
      return { signedIn: true };
    },
    "account.signOut": () => ({ signedIn: false }),
    "codex.status": () => ({ state: "SignedOut", text: "Not signed in. Uses your ChatGPT plan, no API key." }),
    "codex.login": () => "Finish the sign-in in your browser, then come back here.",
    "speech.status": ({ spec }: { spec: string }) =>
      spec.startsWith("openai:")
        ? { known: false, ready: false, text: "Uses your OpenAI API key." }
        : { known: true, ready: spec === "parakeet:v3", text: spec === "parakeet:v3" ? "Parakeet v3 is installed. Voice runs on this PC." : "About 600 MB. Not downloaded yet." },
    "speech.download": async () => {
      for (let i = 0; i <= 10; i++) {
        emit("speechProgress", { text: `Downloading the speech model… ${i * 10}%`, fraction: i / 10 });
        await wait(250);
      }
      return null;
    },
    "speech.cancel": () => null,
    "hotkey.list": () => hotkeys,
    "hotkey.check": ({ modifiers, key }: { modifiers: number; key: number }) => ({
      label: `${modifiers & 2 ? "Ctrl+" : ""}${modifiers & 1 ? "Alt+" : ""}${modifiers & 4 ? "Shift+" : ""}${String.fromCharCode(key)}`,
      free: true,
      problem: null,
    }),
    "activity.snapshot": () => [...activity],
    "about.text": () => "MIT License\n\nCopyright (c) 2026 Freefall contributors\nCopyright (c) 2026 Antonio Semaan\n\n(Licenses appear here in the app.)",
    "setup.finish": ({ name }: { name: string }) => {
      Object.assign(settings, { setupDone: true, nameChosen: true, wakeWord: name });
      setStatus({ name });
      return { ...settings };
    },
    "setup.test": async () => {
      if (!status.connected) await methods["session.connect"]({});
      await run("Open Notepad and type hello");
    },
    "window.minimize": () => null,
    "window.maximize": () => null,
    "window.close": () => null,
    "window.drag": () => null,
    "window.resize": () => null,
    "external.open": () => null,
  };

  return {
    native: false,
    async call<T>(method: string, args?: unknown) {
      const fn = methods[method];
      if (!fn) throw new Error(`Unknown method ${method}`);
      return (await fn(args ?? {})) as T;
    },
    on(event, handler) {
      const set = handlers.get(event) ?? new Set();
      set.add(handler as (data: unknown) => void);
      handlers.set(event, set);
      return () => set.delete(handler as (data: unknown) => void);
    },
  };
}
