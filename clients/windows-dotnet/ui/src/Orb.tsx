import type { CSSProperties } from "react";
import type { OrbState } from "./store";

/** The status orb: dim when idle, ripples while listening, spins while thinking, red when stopped. */
export function Orb({ state, level = 0, small = false }: { state: OrbState; level?: number; small?: boolean }) {
  const style = { "--level": state === "listening" ? Math.min(1, level) : 0 } as CSSProperties;
  return (
    <div className={`orb ${state}${small ? " small" : ""}`} style={style} aria-hidden="true">
      <span className="halo" />
      <span className="halo2" />
      <span className="ring" />
      <span className="core" />
    </div>
  );
}
