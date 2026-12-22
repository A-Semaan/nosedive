// The bridge to the Windows app. In WebView2 every call is a message to C# (Ui/WebBridge.cs) and
// every push from C# is an event. In a plain browser (npm run dev) a small demo host answers, so
// the interface can be designed and screenshotted without Windows.

import { createDemoHost } from "./demoHost";

export type Mode = "dryRun" | "guide" | "background" | "drive";
export type FeedKind = "user" | "assistant" | "action" | "note" | "error" | "system" | "task";

export interface FeedItem {
  id: number;
  kind: FeedKind;
  text: string;
  time: string;
  dryRun?: boolean;
}

export interface Status {
  connected: boolean;
  connecting: boolean;
  label: string; // brain label: Listening, Thinking, Working, Waiting for you, Paused, Stopped, Not connected
  mode: Mode;
  provider: string;
  sees: string;
  name: string;
  listening: boolean;
  muted: boolean;
  pushToTalk: string;
  stopSwitch: boolean;
}

export type ScopeKind = "PrimaryMonitor" | "Monitor" | "AllMonitors" | "AppWindow";

export interface Settings {
  provider: string;
  manageBrain: boolean;
  brainExecutable: string;
  brainWorkingDirectory: string | null;
  brainPort: number;
  captureScope: ScopeKind;
  monitorId: number;
  appProcessName: string | null;
  maxFramesPerSecond: number;
  maxFrameLongEdge: number;
  dryRun: boolean;
  confirmTimeoutSeconds: number;
  pushToTalkModifiers: number;
  pushToTalkKey: number;
  voice: boolean;
  speechToText: string;
  handsFree: boolean;
  wakeWord: string;
  nameChosen: boolean;
  setupDone: boolean;
}

export interface ActivityEntry {
  time: string;
  direction: "toBrain" | "fromBrain" | "local";
  kind: string;
  destination: string;
  summary: string;
  bytes: number;
}

export interface Hotkey {
  modifiers: number;
  key: number;
  label: string;
  free: boolean;
}

export interface SpeechState {
  known: boolean;
  ready: boolean;
  text: string;
}

export interface InitState {
  version: string;
  settings: Settings;
  status: Status;
  feed: FeedItem[];
}

export interface EventMap {
  status: Status;
  feed: FeedItem;
  feedClear: null;
  activity: ActivityEntry;
  settings: Settings;
  level: number;
  speechProgress: { text: string; fraction: number | null };
  navigate: string;
}

export interface Host {
  call<T = unknown>(method: string, args?: unknown): Promise<T>;
  on<K extends keyof EventMap>(event: K, handler: (data: EventMap[K]) => void): () => void;
  readonly native: boolean;
}

interface WebView {
  postMessage(message: unknown): void;
  addEventListener(type: "message", listener: (e: { data: unknown }) => void): void;
}

declare global {
  interface Window {
    chrome?: { webview?: WebView };
  }
}

function createNativeHost(webview: WebView): Host {
  let next = 1;
  const pending = new Map<number, { resolve: (v: unknown) => void; reject: (e: Error) => void }>();
  const handlers = new Map<string, Set<(data: unknown) => void>>();

  webview.addEventListener("message", (e) => {
    const msg = e.data as { id?: number; ok?: boolean; result?: unknown; error?: string; event?: string; data?: unknown };
    if (typeof msg.id === "number") {
      const p = pending.get(msg.id);
      if (!p) return;
      pending.delete(msg.id);
      if (msg.ok) p.resolve(msg.result);
      else p.reject(new Error(msg.error ?? "Something went wrong"));
    } else if (msg.event) {
      handlers.get(msg.event)?.forEach((h) => h(msg.data));
    }
  });

  return {
    native: true,
    call<T>(method: string, args?: unknown) {
      const id = next++;
      return new Promise<T>((resolve, reject) => {
        pending.set(id, { resolve: resolve as (v: unknown) => void, reject });
        webview.postMessage({ id, method, args: args ?? null });
      });
    },
    on(event, handler) {
      const set = handlers.get(event) ?? new Set();
      set.add(handler as (data: unknown) => void);
      handlers.set(event, set);
      return () => set.delete(handler as (data: unknown) => void);
    },
  };
}

export const host: Host = window.chrome?.webview ? createNativeHost(window.chrome.webview) : createDemoHost();
