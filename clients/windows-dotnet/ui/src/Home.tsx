import { useEffect, useRef, useState } from "react";
import { host, type FeedItem, type Mode, type Status } from "./host";
import { AlertIcon, CursorIcon, EyeIcon, MicIcon, MicOffIcon, PlayIcon, SendIcon, ShieldIcon, StopIcon } from "./icons";
import { Orb } from "./Orb";
import { describeState, modeLabels, orbState } from "./store";

const suggestions = ["Open Notepad and type a shopping list", "What's on my screen?", "Find the weather for tomorrow", "Rename this file to report-final"];

export function Home({ status, feed, level }: { status: Status; feed: FeedItem[]; level: number }) {
  const [text, setText] = useState("");
  const feedRef = useRef<HTMLDivElement>(null);
  const inputRef = useRef<HTMLInputElement>(null);
  const orb = orbState(status);
  const live = status.mode !== "dryRun";
  const conversation = feed.length > 0;

  useEffect(() => {
    const el = feedRef.current;
    if (el) el.scrollTo({ top: el.scrollHeight, behavior: "smooth" });
  }, [feed.length]);

  const send = (value = text) => {
    const t = value.trim();
    if (!t) return;
    setText("");
    void host.call("session.send", { text: t });
    inputRef.current?.focus();
  };

  return (
    <div className="home">
      <div className="home-top">
        <div className="who">
          {conversation && <Orb state={orb} level={level} small />}
          {conversation && (
            <div>
              <div className="who-name">{status.name}</div>
              <div className="who-state">{describeState(status)}</div>
            </div>
          )}
        </div>
        <ModeSwitch mode={status.mode} stopSwitch={status.stopSwitch} />
        <div style={{ display: "flex", gap: 8 }}>
          {status.connected && (
            <button className="btn ghost sm" onClick={() => host.call("session.mute", { muted: !status.muted })} title={status.muted ? "Unmute listening" : "Mute listening"}>
              {status.muted ? <MicOffIcon size={16} /> : <MicIcon size={16} />}
              {status.muted ? "Muted" : "Mute"}
            </button>
          )}
          {status.connected || status.connecting ? (
            <button className="btn danger sm" onClick={() => host.call("session.stop")}>
              <StopIcon size={15} /> Stop
            </button>
          ) : (
            conversation && (
              <button className="btn primary sm" onClick={() => host.call("session.connect")}>
                <PlayIcon size={14} /> Connect
              </button>
            )
          )}
        </div>
      </div>

      {conversation ? (
        <div className="feed" ref={feedRef}>
          <div className="feed-inner">
            {feed.map((item) => (
              <FeedRow key={item.id} item={item} />
            ))}
          </div>
        </div>
      ) : (
        <div className="hero">
          <Orb state={orb} level={level} />
          <h2>
            Hi, I'm <em>{status.name}</em>.
          </h2>
          <p>{heroLine(status)}</p>
          {!status.connected && (
            <div className="hero-actions">
              <button className="btn primary lg" onClick={() => host.call("session.connect")} disabled={status.connecting}>
                <PlayIcon size={16} /> {status.connecting ? "Connecting…" : "Connect"}
              </button>
            </div>
          )}
          {status.connected && (
            <div className="suggestions">
              {suggestions.map((s) => (
                <button key={s} className="suggestion" onClick={() => send(s)}>
                  {s}
                </button>
              ))}
            </div>
          )}
        </div>
      )}

      <div className="composer-wrap">
        <form
          className="composer"
          onSubmit={(e) => {
            e.preventDefault();
            send();
          }}
        >
          <input
            ref={inputRef}
            value={text}
            onChange={(e) => setText(e.target.value)}
            placeholder={status.connected ? `Ask ${status.name} to do something…` : "Connect first, then type a task…"}
            spellCheck
          />
          <button className="send" type="submit" disabled={!text.trim()} aria-label="Send">
            <SendIcon size={18} />
          </button>
        </form>
        <div className="composer-meta">
          <span>
            <MicIcon size={13} /> Hold <span className="kbd">{status.pushToTalk}</span> to talk
            {status.listening && !status.muted ? ` · or say “${status.name}, …”` : ""}
          </span>
          <span>
            <EyeIcon size={13} /> {status.sees} · <span className="kbd">Esc</span> <span className="kbd">Esc</span> stops everything
          </span>
        </div>
      </div>
      {live && <div className="live-edge" />}
    </div>
  );
}

function heroLine(status: Status) {
  if (status.connecting) return "Starting the brain and connecting…";
  if (!status.connected)
    return status.mode === "dryRun"
      ? "Connect to start. I begin in dry run: I show what I would do and never touch your computer."
      : `Connect to start in ${modeLabels[status.mode].toLowerCase()} mode.`;
  return status.listening && !status.muted
    ? `Say “${status.name}, …” or hold ${status.pushToTalk}, or type below.`
    : `Type a task below, or hold ${status.pushToTalk} and speak.`;
}

function ModeSwitch({ mode, stopSwitch }: { mode: Mode; stopSwitch: boolean }) {
  const modes: Mode[] = ["dryRun", "guide", "background", "drive"];
  return (
    <div className="segmented" role="radiogroup" aria-label="Mode">
      {modes.map((m) => (
        <button
          key={m}
          role="radio"
          aria-checked={mode === m}
          className={`${mode === m ? "on" : ""} ${m === "dryRun" ? "dry" : "live"}`}
          onClick={() => mode !== m && host.call("session.setMode", { mode: m })}
          disabled={m !== "dryRun" && !stopSwitch}
          title={m !== "dryRun" && !stopSwitch ? "The Esc-twice stop switch isn't working, so live modes are off." : modeHelp[m]}
        >
          {m === "dryRun" ? <ShieldIcon size={14} /> : m === "drive" ? <CursorIcon size={14} /> : null}
          {modeLabels[m]}
        </button>
      ))}
    </div>
  );
}

const modeHelp: Record<Mode, string> = {
  dryRun: "Shows what it would do. Never acts.",
  guide: "Points at things on your screen without clicking or typing.",
  background: "Acts inside the one app you picked, through its accessibility controls.",
  drive: "Moves your mouse and types on your desktop.",
};

export function FeedRow({ item }: { item: FeedItem }) {
  switch (item.kind) {
    case "user":
      return <div className="msg user">{item.text}</div>;
    case "assistant":
      return (
        <div className="msg assistant">
          <span className="avatar" />
          <div className="bubble">{item.text}</div>
        </div>
      );
    case "action":
      return (
        <div className={`msg action${item.dryRun ? "" : " live"}`}>
          <CursorIcon size={14} />
          <span className={`tag${item.dryRun ? "" : " live"}`}>{item.dryRun ? "WOULD DO" : "DOING"}</span>
          {item.text}
        </div>
      );
    case "task":
      return <div className="msg task">Task · {item.text}</div>;
    case "error":
      return (
        <div className="msg error">
          <AlertIcon size={16} />
          <span>{item.text}</span>
        </div>
      );
    default:
      return <div className={`msg ${item.kind}`}>{item.text}</div>;
  }
}
