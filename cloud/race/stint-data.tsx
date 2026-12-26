import { useContext, useRef, useState } from "react";
import { LapTimes } from "./lap-times";
import { X, Pencil, Upload, Link2 } from "lucide-react";
import type { Desk, Row } from "./sync";
import { find, name, when, localTime, instant, ref } from "./ui";
import {
  answer,
  parts,
  corrected,
  RunReview,
  type Evidence,
} from "./recordings";
import "./recordings.css";

type Context = { d: Evidence; run: Row; zone: string; desk: Desk };

function vehicleClaims(d: Evidence, id: string) {
  const ids = parts(d, id).map((f) => f.recordingId);
  return d.sources
    .filter((c) => ids.includes(c.recordingId) && c.vehicle?.trim())
    .map((c) => c.vehicle.trim());
}
function mismatch(d: Evidence, id: string, car: string) {
  return vehicleClaims(d, id).some(
    (v) => v.toLowerCase() !== car.trim().toLowerCase(),
  );
}

// Merge touching and overlapping fragments. The outer bounds alone hide gaps between files.
function gaps(d: Evidence, fragments: Row[], start: string, end: string) {
  const intervals = fragments
    .map((f) => {
      const file = find(d.recordings, f.recordingId);
      return file
        ? [
            Date.parse(corrected(d, file, f.firstMs ?? f.startMs)),
            Date.parse(corrected(d, file, f.limitMs ?? f.endMs)),
          ]
        : [NaN, NaN];
    })
    .sort((a, b) => a[0] - b[0]);
  const missing: number[][] = [];
  let cursor = Date.parse(start);
  const stop = Date.parse(end);
  for (const [a, b] of intervals) {
    if (!Number.isFinite(a) || !Number.isFinite(b) || a >= stop || b <= cursor)
      continue;
    if (cursor < a) missing.push([cursor, a]);
    cursor = Math.max(cursor, b);
  }
  if (cursor < stop) missing.push([cursor, stop]);
  return missing;
}
function MissingCoverage({
  missing,
  zone,
}: {
  missing: number[][];
  zone: string;
}) {
  if (!missing.length) return null;
  const display = (tick: number) =>
    localTime(new Date(tick).toISOString(), zone).slice(11);
  return (
    <aside>
      Partial coverage · Missing{" "}
      {missing.map(([a, b]) => display(a) + " – " + display(b)).join(", ")}
    </aside>
  );
}
export function Coverage({
  d,
  run,
  proposal,
  zone,
  car,
  change,
}: {
  d: Evidence;
  run: Row;
  proposal: Row;
  zone: string;
  car: string;
  change: boolean;
}) {
  const start = change || !run.pitOutAt ? proposal.start : run.pitOutAt;
  const end = change || !run.pitInAt ? proposal.end : run.pitInAt;
  const missing = gaps(d, parts(d, proposal.id), start, end);
  return (
    <>
      {mismatch(d, proposal.id, car) && (
        <aside>
          Vehicle mismatch · File says{" "}
          {vehicleClaims(d, proposal.id).join(", ")}. Confirm {car} for S
          {run.ord} only.
        </aside>
      )}
      {start && end && (
        <p>
          After confirmation · {when(start, zone)} – {when(end, zone)} {zone}
        </p>
      )}
      <MissingCoverage missing={missing} zone={zone} />
    </>
  );
}

function LinkFiles({
  desk,
  d,
  run,
  zone,
  current,
  done,
}: Context & { current?: Row; done: () => void }) {
  const [stamp] = useState({ digest: d.digest, version: run.rowVersion });
  const [replaceTimes, replace] = useState(false);
  const [selected, choose] = useState<string[]>([]);
  const [out, setOut] = useState(localTime(run.pitOutAt, zone));
  const [inside, setIn] = useState(localTime(run.pitInAt, zone));
  const car = name(desk.state.cars, run.carId);
  const existing = current ? parts(d, current.id) : [];
  const files = d.recordings.filter(
    (f) => !existing.some((x) => x.recordingId === f.id),
  );
  const chosen = files.filter((f) => selected.includes(f.id));
  const fragments = [
    ...existing,
    ...chosen.map((f) => ({
      id: f.id,
      rowVersion: 0,
      recordingId: f.id,
      startMs: 0,
      endMs: f.durationMs + 1,
    })),
  ];
  const vehicles = d.sources.filter(
    (s) =>
      selected.includes(s.recordingId) &&
      s.vehicle?.trim() &&
      s.vehicle.trim().toLowerCase() !== car.trim().toLowerCase(),
  );
  let start = null,
    end = null;
  try {
    start = run.pitOutAt && !replaceTimes ? run.pitOutAt : instant(out, zone);
    end = run.pitInAt && !replaceTimes ? run.pitInAt : instant(inside, zone);
  } catch {
    /* The user may be editing an ambiguous local time. */
  }
  const serials = new Set(
    [...chosen.map((f) => f.deviceSerial), current?.serial].filter(Boolean),
  );
  const missing = start && end ? gaps(d, fragments, start, end) : [];
  const conflict =
    start &&
    end &&
    d.windows.some(
      (w) =>
        w.stintId !== run.id &&
        (w.carId === run.carId || selected.includes(w.recordingId)) &&
        Date.parse(w.start) < Date.parse(end!) &&
        Date.parse(w.end) > Date.parse(start!),
    );
  const stale =
    stamp.digest !== d.digest ||
    stamp.version !== run.rowVersion ||
    chosen.length !== selected.length;
  if (stale)
    return (
      <aside role="alert">
        The plan or recordings changed. Reopen this form to check the new times.
      </aside>
    );
  const problem =
    !start || !end
      ? "Enter both valid pit times."
      : Date.parse(start) >= Date.parse(end)
        ? "Pit in must follow pit out."
        : !selected.length
          ? "Select at least one recording."
          : serials.size !== 1
            ? "Select files from one logger."
            : conflict
              ? "Another linked stint overlaps these times."
              : fragments.some((f) => {
                    const file = find(d.recordings, f.recordingId);
                    if (!file || !file.t0Utc) return true;
                    return (
                      Date.parse(corrected(d, file, f.startMs)) >=
                        Date.parse(end!) ||
                      Date.parse(corrected(d, file, f.endMs)) <=
                        Date.parse(start!)
                    );
                  })
                ? "Each recording must overlap the pit times."
                : "";
  return (
    <form
      onSubmit={(e) => {
        e.preventDefault();
        if (problem) return;
        const explanation = String(
          new FormData(e.currentTarget).get("reason") ?? "",
        ).trim();
        if (!explanation) return;
        if (
          desk.save(
            "review.link",
            {
              digest: d.digest,
              carId: run.carId,
              stintId: run.id,
              start,
              end,
              replaceTimes,
              recordingIds: selected,
              explanation,
            },
            current
              ? { id: current.id, rowVersion: answer(d, current.id)?.revision }
              : undefined,
          )
        )
          done();
      }}
    >
      {(run.pitOutAt || run.pitInAt) && (
        <label>
          <input
            type="checkbox"
            checked={replaceTimes}
            onChange={(e) => {
              replace(e.target.checked);
              if (!e.target.checked) {
                setOut(localTime(run.pitOutAt, zone));
                setIn(localTime(run.pitInAt, zone));
              }
            }}
          />{" "}
          Replace saved pit times
        </label>
      )}
      <div className="grid">
        <label>
          Pit out ({zone})
          <input
            type="datetime-local"
            required
            step="any"
            readOnly={!!run.pitOutAt && !replaceTimes}
            value={out}
            onChange={(e) => setOut(e.target.value)}
          />
        </label>
        <label>
          Pit in ({zone})
          <input
            type="datetime-local"
            required
            step="any"
            readOnly={!!run.pitInAt && !replaceTimes}
            value={inside}
            onChange={(e) => setIn(e.target.value)}
          />
        </label>
      </div>
      {existing.map((f) => (
        <p key={f.id}>Already linked · {f.recordingId.slice(-6)}</p>
      ))}
      {files.map((f) => {
        const used = d.windows.filter((w) => w.recordingId === f.id);
        return (
          <label className="file-choice" key={f.id}>
            <input
              type="checkbox"
              disabled={!f.t0Utc || !f.deviceSerial}
              checked={selected.includes(f.id)}
              onChange={(e) =>
                choose(
                  e.target.checked
                    ? [...selected, f.id]
                    : selected.filter((id) => id !== f.id),
                )
              }
            />
            <div>
              {ref(f)} · {f.deviceSerial || "Missing serial"} ·{" "}
              {d.sources
                .filter((s) => s.recordingId === f.id)
                .map((c) => c.vehicle)
                .join(", ")}
              <small>
                {f.t0Utc
                  ? when(corrected(d, f, 0), zone) +
                    " – " +
                    when(corrected(d, f, f.durationMs), zone)
                  : "Clock unknown"}
              </small>
              <small>
                {used
                  .map(
                    (w) =>
                      "Linked to S" +
                      find(desk.state.stints, w.stintId)?.ord +
                      " · " +
                      when(w.start, zone) +
                      " – " +
                      when(w.end, zone),
                  )
                  .join(", ") || "Unlinked recording"}
              </small>
            </div>
          </label>
        );
      })}
      {problem ? (
        <p role="status">{problem}</p>
      ) : missing.length ? (
        <MissingCoverage missing={missing} zone={zone} />
      ) : (
        <p className="confirmed">Covers pit times</p>
      )}
      {!!vehicles.length && (
        <aside>
          Vehicle mismatch · File says{" "}
          {vehicles.map((c) => c.vehicle).join(", ")}. Confirm {car} for S
          {run.ord} only.
        </aside>
      )}
      <label>
        Decision reason
        <input name="reason" required pattern=".*\S.*" />
      </label>
      <button className="primary" disabled={!!problem}>
        Confirm logger data
      </button>
    </form>
  );
}
function Manual({ desk, run, zone, done }: Context & { done: () => void }) {
  const [error, report] = useState("");
  const [version] = useState(run.rowVersion);
  if (version !== run.rowVersion)
    return <aside>The stint changed. Reopen to check pit times.</aside>;
  return (
    <form
      onSubmit={(e) => {
        e.preventDefault();
        const fields = new FormData(e.currentTarget);
        try {
          const pitOutAt = instant(String(fields.get("out")), zone);
          const pitInAt = instant(String(fields.get("in")), zone);
          if (
            !pitOutAt ||
            !pitInAt ||
            Date.parse(pitOutAt) >= Date.parse(pitInAt)
          )
            return report("Pit in must follow pit out.");
          const {
            carId,
            driverId,
            sessionId,
            ord,
            plannedStart,
            plannedEnd,
            trackCondition,
            setupVersionId,
          } = run;
          if (
            desk.save(
              "stint",
              {
                carId,
                driverId,
                sessionId,
                ord,
                plannedStart,
                plannedEnd,
                trackCondition,
                setupVersionId,
                state: "driven",
                pitOutAt,
                pitInAt,
              },
              run,
            )
          )
            done();
        } catch {
          report("Check both times in " + zone);
        }
      }}
    >
      <div className="grid">
        <label>
          Pit out ({zone})
          <input
            type="datetime-local"
            required
            step="any"
            name="out"
            defaultValue={localTime(run.pitOutAt, zone)}
          />
        </label>
        <label>
          Pit in ({zone})
          <input
            type="datetime-local"
            required
            step="any"
            name="in"
            defaultValue={localTime(run.pitInAt, zone)}
          />
        </label>
      </div>
      {error && <aside role="alert">{error}</aside>}
      <button className="primary">Save pit times</button>
    </form>
  );
}
function lapTime(ms: number) {
  return (
    Math.floor(ms / 60000) +
    ":" +
    ((ms % 60000) / 1000).toFixed(3).padStart(6, "0")
  );
}

export function StintData(props: Context) {
  const { desk, d, run, zone } = props;
  const dialog = useRef<HTMLDialogElement>(null);
  const [page, set] = useState("");
  const [selected, pick] = useState("");
  const car = name(desk.state.cars, run.carId);
  const linked = d.windows.filter((w) => w.stintId === run.id);
  const current = d.proposals.find((p) => answer(d, p.id)?.stintId === run.id);
  const available = d.proposals.filter(
    (p) => p.status !== "retired" && !answer(d, p.id)?.stintId,
  );
  const suggestions = available.filter((p) => p.candidates.includes(run.id));
  const suggested =
    current ?? (suggestions.length === 1 ? suggestions[0] : undefined);
  const proposal = find(d.proposals, selected);
  const missing = linked.length
    ? gaps(d, linked, run.pitOutAt, run.pitInAt)
    : [];
  const partial = missing.length > 0;
  const viewing =
    page === "Confirm logger data" &&
    current &&
    !current.disputed &&
    linked.length > 0;
  const label = current
    ? current.disputed
      ? "Review logger data"
      : partial
        ? "Check coverage"
        : linked.length === 1
          ? "View linked file"
          : "View linked files"
    : suggested
      ? mismatch(d, suggested.id, car)
        ? "Check car"
        : "Confirm logger data"
      : "Add stint data";
  const { rows, status, retry } = useContext(LapTimes);
  const laps =
    (d.laps ?? rows)
      ?.filter((l) => l.stintId === run.id && l.durationMs > 0)
      .sort((a, b) => a.number - b.number) ?? [];
  const best = laps.reduce(
    (a, b) => (a.durationMs <= b.durationMs ? a : b),
    laps[0],
  );
  const renderLap = (l: typeof best) => (
    <div
      key={l.number}
      className={l === best ? "lap-tile lap-fast" : "lap-tile"}
    >
      <div>
        Lap {l.number}
        {l === best && " · Best"}
      </div>
      {lapTime(l.durationMs)}
    </div>
  );
  const show = (view: string, id = "") => {
    pick(id);
    set(view);
    dialog.current?.showModal();
    dialog.current?.scrollTo(0, 0);
  };
  const done = () => dialog.current?.close();
  const periodName = (p: Row) => find(d.periods, p.id)?.periodKey;
  const busy = desk.queue.some(
    (e) => e.op.kind.startsWith("review.") || e.op.id === run.id,
  );
  return (
    <div className="stint-data">
      <div className="data-bar">
        <div>
          <small>{run.pitOutAt ? "Pit out – Pit in" : "Planned only"}</small>
          <b>
            {run.pitOutAt
              ? localTime(run.pitOutAt, zone).slice(11) +
                " – " +
                (localTime(run.pitInAt, zone).slice(11) || "In progress")
              : "Needs pit times"}
          </b>
        </div>
        <div>
          {linked.length ? (
            <>
              <b className={partial ? "warning" : "confirmed"}>
                {partial ? "Partial coverage" : "Logger data confirmed"} ·{" "}
                {current?.serial}
              </b>
              <small>
                {linked.map((w) => w.recordingId.slice(-6)).join(" + ")}
              </small>
            </>
          ) : suggested ? (
            <>
              <b>
                {periodName(suggested)} · {suggested.serial}
              </b>
              <small>
                {mismatch(d, suggested.id, car)
                  ? "Vehicle mismatch"
                  : suggested.disputed
                    ? "Needs review"
                    : "Awaiting confirmation"}
              </small>
            </>
          ) : run.pitOutAt ? (
            "No logger linked"
          ) : suggestions.length ? (
            suggestions.length + " possible matches"
          ) : (
            "No stint data"
          )}
        </div>
        <button
          className="primary"
          aria-label={label + " for S" + run.ord}
          onClick={() =>
            show(
              suggested ? "Confirm logger data" : "Add stint data",
              suggested?.id,
            )
          }
        >
          {label}
        </button>
      </div>
      {linked.length > 0 &&
        (best ? (
          <div className="lap-panel">
            <div className="lap-heading">
              {laps.length} {laps.length === 1 ? "lap" : "laps"}
              <strong>
                Best L{best.number} · {lapTime(best.durationMs)}
              </strong>
            </div>
            <div className="lap-grid">{laps.slice(0, 6).map(renderLap)}</div>
            {laps.length > 6 && (
              <details>
                <summary>
                  Show {laps.length - 6} more{" "}
                  {laps.length === 7 ? "lap" : "laps"}
                </summary>
                <div className="lap-grid">{laps.slice(6).map(renderLap)}</div>
              </details>
            )}
          </div>
        ) : (
          status && (
            <small role="status">
              {status}
              {retry && <button onClick={retry}>Retry lap times</button>}
            </small>
          )
        ))}
      <dialog
        ref={dialog}
        aria-label={viewing ? label : page}
        onClose={() => set("")}
      >
        <div className="bar">
          <div>
            <small>
              S{run.ord} · {car} · {name(desk.state.people, run.driverId)}
            </small>
            <h2>{viewing ? label : page}</h2>
          </div>
          <button aria-label="Close dialog" onClick={done}>
            <X />
          </button>
        </div>
        <p>
          Planned · {when(run.plannedStart, zone)} –{" "}
          {when(run.plannedEnd, zone)} {zone}
        </p>
        {busy && <aside>Sync pending changes before editing stint data.</aside>}
        {page === "Add stint data" && (
          <>
            {!current && (
              <button
                className="path"
                disabled={busy}
                onClick={() => show("Manual entry")}
              >
                <Pencil />
                Manual entry
                <small>Save pit out and pit in without a recording</small>
              </button>
            )}
            <button
              className="path"
              onClick={() => {
                done();
                window.navigateHome("#uploads");
              }}
            >
              <Upload />
              Upload logger data
              <small>Open Files to upload an XRK or XRZ file</small>
            </button>
            <button
              className="path"
              onClick={() => show("Link an existing upload")}
            >
              <Link2 />
              Link an existing upload
              <small>
                Choose an unmatched recording or an unused part of one
              </small>
            </button>
          </>
        )}
        {page === "Manual entry" && !busy && <Manual {...props} done={done} />}
        {page === "Link an existing upload" && (
          <>
            {!current &&
              available.map((p) => (
                <button
                  className="path"
                  key={p.id}
                  onClick={() => show("Confirm logger data", p.id)}
                >
                  {periodName(p)} · {p.serial}
                  <small>
                    {when(p.start, zone)} – {when(p.end, zone)} ·{" "}
                    {vehicleClaims(d, p.id).join(", ") || "Unknown vehicle"}
                  </small>
                </button>
              ))}
            {!d.recordings.length ? (
              <p>No uploads yet.</p>
            ) : (
              !busy && <LinkFiles {...props} current={current} done={done} />
            )}
          </>
        )}
        {page === "Confirm logger data" && proposal && (
          <>
            {!current && (
              <button onClick={() => show("Add stint data")}>
                Add stint data
              </button>
            )}
            {viewing ? (
              <>
                {linked.map((w) => {
                  const file = find(d.recordings, w.recordingId);
                  return (
                    <p key={w.recordingId + ":" + w.firstMs}>
                      <b>
                        {current.serial} · {w.recordingId.slice(-6)}
                      </b>
                      <br />
                      {when(
                        file ? corrected(d, file, w.firstMs) : w.start,
                        zone,
                      )}{" "}
                      –{" "}
                      {when(file ? corrected(d, file, w.limitMs) : w.end, zone)}
                    </p>
                  );
                })}
                <MissingCoverage missing={missing} zone={zone} />
              </>
            ) : (
              !busy && (
                <RunReview
                  key={proposal.id + d.digest}
                  desk={desk}
                  d={d}
                  p={proposal}
                  stintId={run.id}
                  done={done}
                />
              )
            )}

            {current && (
              <button onClick={() => show("Link an existing upload")}>
                Add another file
              </button>
            )}
          </>
        )}
        {page &&
          page !== "Add stint data" &&
          page !== "Confirm logger data" && (
            <button
              onClick={() =>
                show(
                  current ? "Confirm logger data" : "Add stint data",
                  current?.id,
                )
              }
            >
              Back
            </button>
          )}
      </dialog>
    </div>
  );
}
