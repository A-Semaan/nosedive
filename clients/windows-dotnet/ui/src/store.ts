import { useEffect, useState } from "react";
import { host, type FeedItem, type InitState, type Settings, type Status } from "./host";

export interface AppState {
  ready: boolean;
  version: string;
  status: Status | null;
  settings: Settings | null;
  feed: FeedItem[];
  level: number;
}

/** Everything the window shows, kept in step with the app through host events. */
export function useAppState() {
  const [state, setState] = useState<AppState>({ ready: false, version: "", status: null, settings: null, feed: [], level: 0 });

  useEffect(() => {
    const offs = [
      host.on("status", (status) => setState((s) => ({ ...s, status }))),
      host.on("settings", (settings) => setState((s) => ({ ...s, settings }))),
      host.on("feed", (item) => setState((s) => ({ ...s, feed: [...s.feed, item].slice(-300) }))),
      host.on("feedClear", () => setState((s) => ({ ...s, feed: [] }))),
      host.on("level", (level) => setState((s) => ({ ...s, level }))),
    ];
    host.call<InitState>("app.init").then((init) =>
      setState((s) => ({ ...s, ready: true, version: init.version, status: init.status, settings: init.settings, feed: init.feed })),
    );
    return () => offs.forEach((off) => off());
  }, []);

  return [state, setState] as const;
}

export type OrbState = "idle" | "listening" | "thinking" | "working" | "waiting" | "stopped";

export function orbState(status: Status | null): OrbState {
  if (!status) return "idle";
  if (status.label === "Stopped") return "stopped";
  if (!status.connected) return status.connecting ? "thinking" : "idle";
  switch (status.label) {
    case "Thinking":
    case "Connecting":
      return "thinking";
    case "Working":
      return "working";
    case "Waiting for you":
      return "waiting";
    default:
      return "listening";
  }
}

export function describeState(status: Status | null): string {
  if (!status) return "";
  if (status.connecting) return "Connecting to the brain…";
  if (!status.connected) return status.label === "Stopped" ? "Stopped. Connect to start again." : "Not connected";
  switch (status.label) {
    case "Thinking":
      return "Thinking…";
    case "Working":
      return "Working on it…";
    case "Waiting for you":
      return "Waiting for you";
    case "Paused":
      return "Paused";
    default:
      if (status.muted) return "Ready · listening muted";
      return status.listening ? `Listening for “${status.name}”` : "Ready";
  }
}

export const modeLabels: Record<string, string> = {
  dryRun: "Dry run",
  guide: "Guide",
  background: "Background",
  drive: "Drive",
};
