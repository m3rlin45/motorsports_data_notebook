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
export function Inbox({ desk }: { desk: Desk }) {
  return (
    <>
      {!desk.queue.length && <p>All entries synced.</p>}
      {desk.queue.map((e) => (
        <Issue key={e.op.operationId} desk={desk} entry={e} />
      ))}
    </>
  );
}
function Issue({ desk, entry }: { desk: Desk; entry: Entry }) {
  const { op, error } = entry;
  const { kind, data, id } = op;
  const [text, setText] = useState(data.body);
  const list = lists[kind] ?? lists[data.type];
  const current = list
    ? find((desk.state as any)[list], id)
    : kind === "setup"
      ? find(desk.state.stints, data.stintId)
      : undefined;
  const visible = error !== "denied" && (!op.expectedVersion || current);
  return (
    <article>
      <h3>
        {kind} · {error ?? "Pending"}
      </h3>
      <small>{new Date(op.clientAt).toLocaleString()}</small>
      {visible ? (
        <div className="grid">
          <section>
            <h4>Your entry</h4>
            {kind === "note" ? (
              <textarea
                value={text}
                onChange={(e) => setText(e.target.value)}
              />
            ) : (
              <pre>{JSON.stringify(data, null, 2)}</pre>
            )}
          </section>
          {current && (
            <section>
              <h4>Team record</h4>
              {current.body ?? <pre>{JSON.stringify(current, null, 2)}</pre>}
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
              onClick={() =>
                desk.save(
                  kind,
                  kind === "note" ? { body: text } : data,
                  current,
                  entry,
                )
              }
            >
              Save mine against current version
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
            Discard entry
          </button>
        </div>
      )}
    </article>
  );
}
