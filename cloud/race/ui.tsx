import { useState, type ReactNode } from "react";
import { Temporal } from "@js-temporal/polyfill";
import { X, ClipboardPen, ChevronRight } from "lucide-react";
import {
  draft,
  keepDraft,
  type Desk,
  type Row,
  type Entry,
  discard,
} from "./sync";

export const find = (rows: Row[], id: string | undefined) =>
  rows.find((r) => r.id === id);
export const live = (rows: Row[]) => rows.filter((r) => !r.deletedAt);
export const byOrder = (a: Row, b: Row) =>
  a.ord - b.ord || a.id.localeCompare(b.id);
export const ref = (r: Row) => r.id.slice(-6);
export function name(rows: Row[], id: string) {
  const row = find(rows, id);
  if (!row) return "Unassigned";
  return (
    row.name +
    (rows.some((r) => r.name === row.name && r !== row)
      ? " · " + ref(row)
      : "") +
    (row.retiredAt ? " · retired" : "")
  );
}
export function localTime(time: string, zone: string) {
  return time
    ? Temporal.Instant.from(time)
        .toZonedDateTimeISO(zone)
        .toPlainDateTime()
        .toString({ smallestUnit: "second" })
    : "";
}
export function instant(value: string, zone: string) {
  return value
    ? Temporal.PlainDateTime.from(value)
        .toZonedDateTime(zone, { disambiguation: "reject" })
        .toInstant()
        .toString()
    : null;
}
export const when = (value: string, zone: string) =>
  localTime(value, zone).replace("T", " ").slice(0, 16);
export const now = () => new Date().toISOString();
export function options(rows: Row[]) {
  return rows.map((r) => (
    <option key={r.id} value={r.id}>
      {name(rows, r.id)}
    </option>
  ));
}
export function Panel({
  title,
  children,
  close,
}: {
  title: string;
  children: ReactNode;
  close: () => void;
}) {
  return (
    <section className="panel">
      <div className="bar">
        <h2>{title}</h2>
        <button aria-label="Close" onClick={close}>
          <X />
        </button>
      </div>
      {children}
    </section>
  );
}
export function Remove({
  desk,
  kind,
  row,
}: {
  desk: Desk;
  kind: string;
  row: Row;
}) {
  if (!desk.admin) return null;
  return (
    <button
      className="danger"
      onClick={() => {
        if (
          confirm(
            "Delete this " + kind + "? Existing links may become unavailable.",
          )
        )
          desk.save("delete", { type: kind }, row);
      }}
    >
      Delete {kind}
    </button>
  );
}
type Subject = "event" | "session" | "stint" | "car" | "setupVersion";
export function Notes({
  desk,
  kind,
  row,
  zone = "UTC",
}: {
  desk: Desk;
  kind: Subject;
  row: Row;
  zone?: string;
}) {
  const { state, save } = desk;
  const [editing, setEditing] = useState<Row | null>(null);
  const noteKey = "note." + row.id;
  const [body, setBody] = useState(() => draft(noteKey)?.body ?? "");
  const [time, setTime] = useState(now);
  const key = kind + "Id";
  const notes = live(state.notes).filter((n) => n[key] === row.id);
  const runs = state.stints.filter((s) =>
    kind === "car"
      ? s.carId === row.id
      : kind === "event" &&
        state.sessions.some(
          (t) => t.id === s.sessionId && t.eventId === row.id,
        ),
  );
  const related = live(state.notes).filter((n) =>
    runs.some((s) => s.id === n.stintId),
  );
  function author(id: string) {
    return name(state.people, id);
  }
  const allowed =
    desk.edit ||
    (kind === "stint" &&
      (desk.write ||
        (state.role === "driver" && row.driverId === state.personId)));
  return (
    <section>
      <h3>
        <ClipboardPen /> Notes
      </h3>
      {[...notes, ...related].map((n) => {
        const stint = find(state.stints, n.stintId);
        return (
          <article key={n.id}>
            <small>
              {author(n.authorId)} · {when(n.recordedAt, zone)}{" "}
              {stint && " · S" + stint.ord + " / " + author(stint.driverId)}
            </small>
            <p className="body">{n.body}</p>
            {allowed && (desk.write || n.authorId === state.personId) && (
              <button
                onClick={() => {
                  setEditing(n);
                  setBody(n.body);
                }}
              >
                Edit note
              </button>
            )}{" "}
            <Remove desk={desk} kind="note" row={n} />
          </article>
        );
      })}
      {allowed && (
        <form
          onSubmit={(e) => {
            e.preventDefault();
            if (
              save(
                "note",
                editing ? { body } : { body, [key]: row.id, recordedAt: time },
                editing ?? undefined,
              )
            ) {
              if (!editing) keepDraft(noteKey, null);
              setEditing(null);
              setBody(draft(noteKey)?.body ?? "");
              setTime(now());
            }
          }}
        >
          <label>
            {editing ? "Edit note" : "Add note"} · {author(state.personId)}
            {kind === "stint" && " / Driver " + author(row.driverId)}
            <textarea
              required
              value={body}
              placeholder="Feedback or observations · no medical details"
              onChange={(e) => {
                const body = e.target.value;
                setBody(body);
                if (!editing)
                  keepDraft(
                    noteKey,
                    body
                      ? {
                          body,
                          subject: row.id,
                          collection:
                            kind === "setupVersion" ? "versions" : kind + "s",
                        }
                      : null,
                  );
              }}
            />
          </label>
          {!editing && (
            <label>
              Observed · {zone}
              <input
                required
                type="datetime-local"
                step="any"
                value={localTime(time, zone)}
                onChange={(e) => {
                  try {
                    setTime(instant(e.target.value, zone) ?? "");
                  } catch {
                    setTime("");
                  }
                }}
              />
            </label>
          )}
          <div>
            <button className="primary" disabled={!body.trim()}>
              Save note
            </button>{" "}
            {editing && (
              <button
                type="button"
                onClick={() => {
                  setEditing(null);
                  setBody("");
                }}
              >
                Cancel
              </button>
            )}
          </div>
        </form>
      )}
    </section>
  );
}

const lists: Record<string, string> = {
  scope: "members",
  car: "cars",
  retire: "cars",
  reactivate: "cars",
  event: "events",
  session: "sessions",
  stint: "stints",
  person: "people",
  assign: "stints",
  note: "notes",
};
export function Inbox({ desk, selected }: { desk: Desk; selected?: string }) {
  function matches(e: Entry) {
    return selected === "push"
      ? e.error === "conflict"
      : e.op.operationId === selected;
  }
  return (
    <>
      {!desk.queue.length && <p>All entries synced.</p>}
      {[...desk.queue]
        .sort((a, b) => Number(matches(b)) - Number(matches(a)))
        .map((e) => (
          <Issue key={e.op.operationId} desk={desk} entry={e} />
        ))}
    </>
  );
}
export function Issue({ desk, entry }: { desk: Desk; entry: Entry }) {
  const { op, error } = entry;
  const { kind, data, id } = op;
  const [text, setText] = useState(data.body ?? "");
  const list = lists[kind] ?? lists[data.type];
  const current = list
    ? find((desk.state as any)[list], id)
    : kind === "setup"
      ? find(desk.state.stints, data.stintId)
      : undefined;
  const visible = error !== "denied" && (!op.expectedVersion || current);
  const stint =
    visible &&
    kind === "note" &&
    current &&
    find(desk.state.stints, current.stintId);
  return (
    <article>
      <h3>
        {stint && error === "conflict" ? (
          <>
            S{stint.ord} · {name(desk.state.cars, stint.carId)} ·{" "}
            {name(desk.state.people, stint.driverId)}
          </>
        ) : (
          <>
            {operationName(kind)} · {error ?? "Pending"}
          </>
        )}
      </h3>
      <small>{new Date(op.clientAt).toLocaleString()}</small>
      {visible ? (
        <div className="grid">
          <section>
            {kind !== "note" && <h4>Your entry</h4>}
            {kind === "note" ? (
              <label>
                Your note
                <textarea
                  rows={3}
                  readOnly={!error}
                  value={text}
                  onChange={(e) => setText(e.target.value)}
                />
              </label>
            ) : (
              <Fields data={data} desk={desk} />
            )}
          </section>
          {current && (
            <section>
              <h4>
                {kind === "note"
                  ? "Team note · " +
                    (find(
                      desk.state.people,
                      current.enteredBy ?? current.authorId,
                    )?.name ?? "Team")
                  : "Team record"}
              </h4>
              {kind === "note" ? (
                <p className="body">{current.body}</p>
              ) : (
                <Fields data={current} desk={desk} />
              )}
            </section>
          )}
        </div>
      ) : (
        <p>Access changed or entry unavailable.</p>
      )}
      {error && (
        <div className="actions">
          {visible && error === "conflict" && current && list && (
            <button
              className="primary"
              disabled={kind === "note" && !text.trim()}
              onClick={() =>
                desk.save(
                  kind,
                  kind === "note" ? { body: text } : data,
                  current,
                  entry,
                )
              }
            >
              {kind === "note"
                ? "Replace team note with mine"
                : "Save mine against current version"}
            </button>
          )}
          {visible && kind === "setup" && data.stintId && (
            <button
              onClick={() =>
                desk.save(kind, { ...data, stintId: null }, { id }, entry)
              }
            >
              Save only
            </button>
          )}
          <button
            onClick={() => {
              if (confirm("Discard this local entry?")) discard(entry);
            }}
          >
            {kind === "note" && current && visible && error === "conflict"
              ? "Keep team note and discard mine"
              : "Discard entry"}
          </button>
        </div>
      )}
    </article>
  );
}

function Fields({ data, desk }: { data: Record<string, unknown>; desk: Desk }) {
  const { state } = desk;
  function display(value: unknown): ReactNode {
    if (typeof value === "boolean") return value ? "Yes" : "No";
    if (Array.isArray(value))
      return value.map((v, i) => <div key={i}>{display(v)}</div>);
    if (value && typeof value === "object")
      return <Fields desk={desk} data={value as Record<string, unknown>} />;
    if (typeof value === "string" && /^[\da-f]{8}-[\da-f-]{27}$/i.test(value)) {
      const row = [
        ...state.people,
        ...state.cars,
        ...state.events,
        ...state.sessions,
        ...state.stints,
        ...state.fields,
        ...state.versions,
      ].find((r) => r.id === value);
      return (
        row?.name ?? row?.label ?? (row?.ord ? "S" + row.ord : "Linked record")
      );
    }
    return String(value ?? "—");
  }
  return (
    <dl>
      {Object.entries(data)
        .filter(
          ([key]) =>
            ![
              "id",
              "rowVersion",
              "digest",
              "snapshot",
              "pending",
              "clientAt",
              "enteredBy",
            ].includes(key) && !/digest|hash|token|signature/i.test(key),
        )
        .map(([key, value]) => (
          <div key={key}>
            <dt>
              {key
                .replace(/Id$/, "")
                .replace(/[A-Z]/g, (c) => " " + c.toLowerCase())}
            </dt>
            <dd>{display(value)}</dd>
          </div>
        ))}
    </dl>
  );
}

export function operationName(kind: string) {
  const labels: Record<string, string> = {
    "review.observe": "Recording observation",
    "review.decide": "Recording match",
    "review.link": "Logger data",
    "review.clock": "Clock adjustment",
    "review.pin": "Profile selection",
    "review.override": "Channel mapping",
    "review.profile": "Channel profile",
    "review.default": "Default profile",
    "review.logger": "Logger pairing",
    measurementTemplate: "Measurement template",
    group: "Readings",
    assign: "Setup assignment",
  };
  return labels[kind] ?? kind.charAt(0).toUpperCase() + kind.slice(1);
}
