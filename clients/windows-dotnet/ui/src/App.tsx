import { useEffect, useState, type ReactNode } from "react";
import { Activity } from "./Activity";
import { Home } from "./Home";
import { host } from "./host";
import { ActivityIcon, EyeIcon, HomeIcon, InfoIcon, MicIcon, ShieldIcon, SparkIcon } from "./icons";
import { About, Models, Safety, Vision, Voice } from "./SettingsPages";
import { describeState, modeLabels, useAppState } from "./store";
import { Wizard } from "./Wizard";

type PageId = "home" | "activity" | "voice" | "models" | "vision" | "safety" | "about";

const nav: { id: PageId; label: string; icon: ReactNode; group?: string }[] = [
  { id: "home", label: "Home", icon: <HomeIcon /> },
  { id: "activity", label: "Activity", icon: <ActivityIcon /> },
  { id: "voice", label: "Voice", icon: <MicIcon />, group: "Settings" },
  { id: "models", label: "Models", icon: <SparkIcon /> },
  { id: "vision", label: "What it sees", icon: <EyeIcon /> },
  { id: "safety", label: "Safety", icon: <ShieldIcon /> },
  { id: "about", label: "About", icon: <InfoIcon /> },
];

export function App() {
  const [state] = useAppState();
  const [page, setPage] = useState<PageId>("home");
  const [wizardClosed, setWizardClosed] = useState(false);

  useEffect(() => host.on("navigate", (p) => setPage(p as PageId)), []);

  const { status, settings, feed, level } = state;
  const live = status && status.mode !== "dryRun";
  const showWizard = !!settings && !settings.setupDone && !wizardClosed;

  return (
    <div className="app">
      <TitleBar live={!!live} mode={status ? modeLabels[status.mode] : ""} />
      {state.ready && status && settings && (
        <div className="body">
          <aside className="sidebar">
            {nav.map((n) => (
              <div key={n.id} style={{ display: "contents" }}>
                {n.group && <div className="nav-label">{n.group}</div>}
                <button className={`nav${page === n.id ? " active" : ""}`} onClick={() => setPage(n.id)} title={n.label}>
                  {n.icon}
                  <span>{n.label}</span>
                </button>
              </div>
            ))}
            <div className="spacer" />
            <div className="conn-card">
              <div className="conn-row">
                <span
                  className={`conn-dot${status.label === "Stopped" ? " stopped" : status.connecting || status.label === "Thinking" || status.label === "Working" ? " busy" : status.connected ? " on" : ""}`}
                />
                <div className="conn-text" style={{ minWidth: 0 }}>
                  <div className="conn-title">{status.connected ? "Connected" : status.connecting ? "Connecting" : "Offline"}</div>
                  <div className="conn-sub" title={status.provider}>
                    {status.connected ? describeState(status) : status.provider}
                  </div>
                </div>
              </div>
            </div>
          </aside>
          <main className="main">
            {page === "home" && <Home status={status} feed={feed} level={level} />}
            {page === "activity" && <Activity />}
            {page === "voice" && <Voice settings={settings} />}
            {page === "models" && <Models settings={settings} />}
            {page === "vision" && <Vision settings={settings} />}
            {page === "safety" && <Safety settings={settings} />}
            {page === "about" && <About version={state.version} />}
          </main>
        </div>
      )}
      {showWizard && status && settings && <Wizard settings={settings} status={status} feed={feed} onDone={() => setWizardClosed(true)} />}
      <ResizeEdges />
    </div>
  );
}

function TitleBar({ live, mode }: { live: boolean; mode: string }) {
  const drag = (e: React.MouseEvent) => {
    if (e.button === 0) void host.call("window.drag");
  };
  return (
    <header className="titlebar" onMouseDown={(e) => e.target === e.currentTarget && drag(e)} onDoubleClick={(e) => e.target === e.currentTarget && host.call("window.maximize")}>
      <div className="brand" onMouseDown={drag}>
        <span className="brand-mark" />
        Nosedive
      </div>
      {mode && <span className={`title-chip${live ? " live" : ""}`}>{mode.toUpperCase()}</span>}
      <div className="drag" onMouseDown={drag} onDoubleClick={() => host.call("window.maximize")} />
      <div className="winbtns">
        <button className="winbtn" aria-label="Minimize" onClick={() => host.call("window.minimize")}>
          <svg width="10" height="10" viewBox="0 0 10 10">
            <path d="M0 5h10" stroke="currentColor" strokeWidth="1" />
          </svg>
        </button>
        <button className="winbtn" aria-label="Maximize" onClick={() => host.call("window.maximize")}>
          <svg width="10" height="10" viewBox="0 0 10 10">
            <rect x="0.5" y="0.5" width="9" height="9" rx="1.5" fill="none" stroke="currentColor" strokeWidth="1" />
          </svg>
        </button>
        <button className="winbtn close" aria-label="Close" onClick={() => host.call("window.close")}>
          <svg width="10" height="10" viewBox="0 0 10 10">
            <path d="M0 0l10 10M10 0 0 10" stroke="currentColor" strokeWidth="1" />
          </svg>
        </button>
      </div>
    </header>
  );
}

function ResizeEdges() {
  const edges = ["n", "s", "w", "e", "nw", "ne", "sw", "se"];
  return (
    <>
      {edges.map((edge) => (
        <div key={edge} className={`resize ${edge}`} onMouseDown={(e) => e.button === 0 && host.call("window.resize", { edge })} />
      ))}
    </>
  );
}
