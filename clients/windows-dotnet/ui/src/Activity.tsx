import { useEffect, useMemo, useState } from "react";
import { host, type ActivityEntry } from "./host";
import { ActivityIcon, ArrowDownLeftIcon, ArrowUpRightIcon, DotIcon } from "./icons";

type Filter = "all" | ActivityEntry["direction"];

/** Everything sent to the brain, and which model it went to. Keys are never logged; frames are listed by size. */
export function Activity() {
  const [entries, setEntries] = useState<ActivityEntry[]>([]);
  const [filter, setFilter] = useState<Filter>("all");

  useEffect(() => {
    void host.call<ActivityEntry[]>("activity.snapshot").then(setEntries);
    return host.on("activity", (e) => setEntries((list) => [...list, e].slice(-2000)));
  }, []);

  const shown = useMemo(() => (filter === "all" ? entries : entries.filter((e) => e.direction === filter)).slice(-400).reverse(), [entries, filter]);
  const sent = useMemo(() => entries.filter((e) => e.direction === "toBrain").reduce((n, e) => n + e.bytes, 0), [entries]);

  return (
    <div className="page">
      <div className="page-head">
        <div>
          <h1>Activity</h1>
          <p className="lede">
            Everything Nosedive sent to the brain and which model it went to. Keys are never logged; screenshots and audio are listed by size, not content.
            {sent > 0 && ` ${formatBytes(sent)} sent this session.`}
          </p>
        </div>
        <div className="filters">
          {(
            [
              ["all", "All"],
              ["toBrain", "Sent"],
              ["fromBrain", "Received"],
              ["local", "On this PC"],
            ] as [Filter, string][]
          ).map(([f, label]) => (
            <button key={f} className={`chip${filter === f ? " on" : ""}`} onClick={() => setFilter(f)}>
              {label}
            </button>
          ))}
        </div>
      </div>

      {shown.length === 0 ? (
        <div className="empty">
          <ActivityIcon size={40} />
          <div>Nothing yet. Connect and give it a task, and every message shows up here.</div>
        </div>
      ) : (
        <div className="timeline">
          {shown.map((e, i) => (
            <div className="event" key={`${e.time}-${i}-${e.kind}`}>
              <span className="t">{e.time}</span>
              <span className={`dir ${e.direction}`}>
                {e.direction === "toBrain" ? <ArrowUpRightIcon size={15} /> : e.direction === "fromBrain" ? <ArrowDownLeftIcon size={15} /> : <DotIcon size={15} />}
              </span>
              <div className="what">
                <div className="k">
                  {e.kind}
                  {e.destination && <small>to {e.destination}</small>}
                </div>
                <div className="s" title={e.summary}>
                  {e.summary}
                </div>
              </div>
              <span className="size">{e.bytes > 0 ? formatBytes(e.bytes) : ""}</span>
            </div>
          ))}
        </div>
      )}
    </div>
  );
}

function formatBytes(n: number) {
  if (n < 1024) return `${n} B`;
  if (n < 1024 * 1024) return `${(n / 1024).toFixed(0)} KB`;
  return `${(n / 1024 / 1024).toFixed(1)} MB`;
}
