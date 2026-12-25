import type { Entry, Row, Snapshot } from "./sync";
type List = {
  [K in keyof Snapshot]: Snapshot[K] extends Row[] ? K : never;
}[keyof Snapshot];
const tables: Record<string, List> = {
  car: "cars",
  retire: "cars",
  reactivate: "cars",
  person: "people",
  event: "events",
  session: "sessions",
  stint: "stints",
  note: "notes",
  template: "templates",
  measurementTemplate: "measurementTemplates",
  assign: "stints",
  group: "groups",
  setup: "versions",
  correction: "measurements",
};

// Replay durable entries over the last whole server snapshot. Never advance a
// version past a remote edit: its comparison belongs in the outbox.
export function project(snapshot: Snapshot, queue: Entry[]) {
  const state = { ...snapshot };
  for (const { op, error } of queue) {
    if (error) continue;
    const { kind, data, id, expectedVersion, clientAt, personId } = op;
    const list = tables[kind] ?? tables[data.type];
    if (!list) continue;
    const target = kind === "setup" ? data.stintId : id;
    const current = (kind === "setup" ? state.stints : state[list]).find(
      (r) => r.id === target,
    );
    if ((current?.rowVersion ?? 0) !== expectedVersion) continue;
    function patch(collection: List, item: string, props: Record<string, any>) {
      if(!collection)return;
      const rows = state[collection];
      const old = rows.find((r) => r.id === item);
      state[collection] = [
        ...rows.filter((r) => r.id !== item),
        {
          ...old,
          ...props,
          id: item,
          rowVersion: (old?.rowVersion ?? 0) + 1,
          pending: true,
          enteredBy: personId,
          clientAt,
        },
      ];
    }
    if (kind === "purge")
      patch(list, id, { deletedAt: "1970-01-01T00:00:00Z" });
    else if (kind === "delete" || kind === "restore")
      patch(list, id, { deletedAt: kind === "delete" ? clientAt : null });
    else if (kind === "retire" || kind === "reactivate")
      patch(list, id, { retiredAt: kind === "retire" ? clientAt : null });
    else if (kind === "template" || kind === "measurementTemplate") {
      patch(list, id, data);
      const fields = kind === "template" ? "fields" : "measurementFields";
      state[fields] = state[fields].concat(
        data.fields.map((f: Row) => ({ ...f, templateId: id })),
      );
    } else if (kind === "setup") {
      patch(list, id, { ...data, authorId: personId });
      const cells = new Map(
        state.values
          .filter((v) => v.setupVersionId === data.forkedFromId)
          .map((v) => [v.fieldId + v.position, v]),
      );
      for (const v of data.values) {
        const key = v.fieldId + v.position;
        if (v.numberValue == null && v.textValue == null) cells.delete(key);
        else cells.set(key, v);
      }
      for (const v of cells.values())
        state.values = state.values.concat({ ...v, setupVersionId: id });
      if (data.stintId) patch("stints", data.stintId, { setupVersionId: id });
    } else if (kind === "group") {
      patch(list, id, { ...data, authorId: personId });
      for (const m of data.measurements)
        patch("measurements", id + m.fieldId + m.position, {
          ...m,
          groupId: id,
          templateId: data.templateId,
        });
    } else if (kind === "correction") {
      const previous = state.measurements.find(
        (m) => m.id === data.supersedesId,
      );
      if (previous) patch(list, id, { ...previous, ...data });
    } else if (kind === "note")
      patch(list, id, { authorId: current?.authorId ?? personId, ...data });
    else patch(list, id, data);
  }
  return state;
}
