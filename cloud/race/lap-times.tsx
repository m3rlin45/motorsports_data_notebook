import { createContext, useEffect, useState, type ReactNode } from "react";
import { type Desk, type Row, lapQuery } from "./sync";
import { live } from "./ui";

type Lap = { stintId: string; number: number; durationMs: number };
type Result = { rows?: Lap[]; status?: string; retry?: () => void };
export const LapTimes = createContext<Result>({});
const columns = ["stint_uuid", "lap_num", "start_ms", "end_ms"];
const sql =
  "SELECT stint_uuid, lap_num, start_ms, end_ms FROM laps " +
  "WHERE lap_type = 'full' ORDER BY start_ms LIMIT 2001";

// Require the final line: a revoked grant can end the stream between pages.
function decode(text: string, allowed: Set<string>): Lap[] {
  const lines = text.trim().split("\n");
  const header = JSON.parse(lines.shift()!);
  if (
    !header.revision ||
    JSON.stringify(header.columns) !== JSON.stringify(columns) ||
    lines.length > 2001 ||
    JSON.parse(lines.pop()!).complete !== true
  )
    throw Error();
  const seen = new Set<string>();
  return lines.map((line) => {
    const [stintId, num, start, end] = JSON.parse(line);
    if (
      !allowed.has(stintId) ||
      seen.has(stintId + "/" + num) ||
      ![num, start, end].every(
        (v) =>
          typeof v === "string" &&
          /^-?\d+$/.test(v) &&
          Number.isSafeInteger(+v),
      ) ||
      +num < 0 ||
      +end <= +start
    )
      throw Error();
    seen.add(stintId + "/" + num);
    return { stintId, number: +num, durationMs: +end - +start };
  });
}

// One read per open event. Lap responses never enter the offline snapshot
// or the outbox. A changed selection drops old rows before the next paint.
export function EventLaps({
  desk,
  sessions,
  children,
}: {
  desk: Desk;
  sessions: Row[];
  children: ReactNode;
}) {
  const { state, online, edit, queue } = desk;
  const d = state.review;
  const runs = live(state.stints).filter(
    (r) =>
      edit &&
      d &&
      !d.laps &&
      r.state !== "cancelled" &&
      r.carId &&
      sessions.some((s) => s.id === r.sessionId) &&
      d.windows.some((w) => w.stintId === r.id),
  );

  const pending = queue.some(
    (e) =>
      e.op.kind.startsWith("review.") || runs.some((r) => r.id === e.op.id),
  );
  const [attempt, again] = useState(0);
  const key =
    online && !pending && runs.length
      ? JSON.stringify({
          access: [
            state.teamId,
            state.membershipId,
            state.personId,
            state.role,
          ],
          windows: d!.digest,
          selection: [...new Set(runs.map((r) => r.sessionId + "_" + r.carId))],
          ids: runs.map((r) => r.id),
          attempt,
        })
      : "";
  const [reply, set] = useState<{ key: string; rows?: Lap[] | null }>();
  useEffect(() => {
    if (!key) {
      set(undefined);
      return;
    }
    const { selection, ids } = JSON.parse(key);
    const request = new AbortController();
    const abort = () => request.abort();
    const signal = AbortSignal.any([
      request.signal,
      AbortSignal.timeout(55000),
    ]);
    lapQuery({ sql, sessions: selection, channels: null }, signal)
      .then((text) => (text === null ? null : decode(text, new Set(ids))))
      .then((rows) => {
        if (!request.signal.aborted) set({ key, rows });
      })
      .catch(() => {
        if (!request.signal.aborted) set({ key });
      });
    window.addEventListener("access-ended", abort);
    return () => {
      window.removeEventListener("access-ended", abort);
      abort();
    };
  }, [key]);
  const result: Result = !key
    ? {
        status: pending
          ? "Sync changes to load lap times"
          : "Open online to load lap times",
      }
    : reply?.key !== key
      ? { status: "Loading lap times…" }
      : reply.rows === null
        ? {}
        : reply.rows
          ? { rows: reply.rows, status: "No full laps in this stint" }
          : {
              status: "Lap times unavailable. ",
              retry: () => again((i) => i + 1),
            };
  return <LapTimes.Provider value={result}>{children}</LapTimes.Provider>;
}
