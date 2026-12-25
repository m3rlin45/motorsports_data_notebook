import { useState } from "react";
import { SlidersHorizontal, Gauge } from "lucide-react";
import { type Desk, type Row, draft, keepDraft, draftKey } from "./sync";
import {
  find,
  live,
  when,
  now,
  localTime,
  instant,
  options,
  name,
  Panel,
  Notes,
  ref,
} from "./ui";

type Choice = { code: string; labelEn: string };
type Field = {
  id: string;
  key: string;
  labelEn: string;
  section: string;
  displayOrder: number;
  position: string;
  type: string;
  scope: string;
  choices: Choice[];
  canonicalUnit?: string | null;
  defaultUnit?: string | null;
  customUnitLabel?: string | null;
  minimum?: number | null;
  maximum?: number | null;
  step?: number | null;
};
const uuid = () => crypto.randomUUID();
const units: Record<string, string[]> = {
  kPa: ["kPa", "bar", "psi"],
  "°C": ["°C", "°F"],
  mm: ["mm"],
  kg: ["kg"],
  L: ["L"],
};
const scale = (u: string) =>
  u === "psi" ? 6.894757293168 : u === "bar" ? 100 : u === "°F" ? 5 / 9 : 1;
const offset = (u: string) => (u === "°F" ? 32 : 0);
const display = (n: number, u: string) =>
  Number((n / scale(u) + offset(u)).toPrecision(12));
export const canonical = (n: number, u: string) => (n - offset(u)) * scale(u);
function field(
  key: string,
  labelEn: string,
  section: string,
  unit?: string,
  choices?: string[],
  position = "corner",
  scope = "vehicle",
): Field {
  return {
    key,
    id: uuid(),
    labelEn,
    section,
    displayOrder: 0,
    type: choices ? "choice" : "number",
    canonicalUnit: unit,
    defaultUnit: unit,
    position,
    scope,
    choices:
      choices?.map((labelEn) => ({ code: labelEn.toLowerCase(), labelEn })) ??
      [],
  };
}
function starters(reading: boolean) {
  if (reading)
    return [
      field("pressure", "Pressure", "Tyres", "kPa"),
      ...["inner", "middle", "outer"].map((p) =>
        field("temperature_" + p, p + " temperature", "Tyres", "°C"),
      ),
      ...["track", "air"].map((p) =>
        field(
          p + "_temperature",
          p + " temperature",
          "Weather",
          "°C",
          undefined,
          "car",
          "environment",
        ),
      ),
    ];
  return [
    field("compound", "Compound", "Tyres", undefined, [
      "14c",
      "13c",
      "Soft",
      "Medium",
      "Hard",
      "Wet",
    ]),
    field("tyre_state", "Tyre state", "Tyres", undefined, ["New", "Used"]),
    {
      ...field("target_hot_pressure", "Target hot pressure", "Tyres", "kPa"),
      minimum: 190,
      maximum: 210,
      step: 5,
    },
    { ...field("damper", "Damper clicks", "Dampers"), step: 1 },
  ];
}
function definitions(rows: Row[], id: string | undefined) {
  return rows
    .filter((r) => r.templateId === id)
    .sort((a, b) => a.displayOrder - b.displayOrder) as unknown as Field[];
}
function newest(rows: Row[]) {
  return rows.filter(
    (t) =>
      !rows.some(
        (r) => t.templateKey === r.templateKey && r.version > t.version,
      ),
  );
}
type Props = {
  desk: Desk;
  reading: boolean;
  base?: Row;
  close: () => void;
  created?: (id: string) => void;
};
function Designer({ desk, reading, base, close, created }: Props) {
  const { state } = desk;
  const existing = definitions(
    reading ? state.measurementFields : state.fields,
    base?.id,
  );
  const [fields, set] = useState<Field[]>(base ? existing : starters(reading));
  const [title, rename] = useState(
    base?.name ?? (reading ? "Tyre check" : "Production"),
  );
  const [copy, duplicate] = useState(false);
  const [search, query] = useState("");
  const [issue, fail] = useState("");
  function start(preset: string) {
    const next = starters(reading);
    if (preset === "Touring")
      next.push(
        field(
          "custom_camber",
          "Camber",
          "Geometry",
          undefined,
          undefined,
          "axle",
        ),
      );
    if (preset === "Formula")
      next.push(
        field(
          "custom_wing",
          "Wing angle",
          "Aero",
          undefined,
          undefined,
          "axle",
        ),
      );
    set(preset === "Blank" ? [] : next);
    rename(preset);
  }
  function submit() {
    const version = copy ? 1 : (base?.version ?? 0) + 1;
    const templateKey =
      base && !copy ? base.templateKey : "custom_" + uuid().replaceAll("-", "");
    const rows = fields.map((f, displayOrder) => {
      const {
        key,
        labelEn,
        section,
        position,
        type,
        scope,
        choices,
        canonicalUnit,
        defaultUnit,
        minimum,
        maximum,
        step,
        customUnitLabel,
      } = f;
      return {
        id: uuid(),
        key,
        labelEn,
        section,
        position,
        type,
        scope,
        choices,
        canonicalUnit,
        defaultUnit,
        minimum,
        maximum,
        step,
        customUnitLabel,
        displayOrder,
      };
    });
    if (
      rows.some(
        (r) =>
          (r.type === "choice" && !r.choices.length) ||
          (r.minimum != null && r.maximum != null && r.minimum > r.maximum),
      )
    )
      return fail("Check choice lists and min/max order.");
    const id = desk.save(reading ? "measurementTemplate" : "template", {
      name: title.trim(),
      templateKey,
      version,
      fields: rows,
    });
    if (id) {
      close();
      created?.(id);
    }
  }
  return (
    <Panel title={base ? "Revise sheet" : "Create sheet"} close={close}>
      {!base && !reading && (
        <div className="actions">
          {["Production", "Touring", "Formula", "Blank"].map((t) => (
            <button key={t} onClick={() => start(t)}>
              {t}
            </button>
          ))}
        </div>
      )}
      <form
        onSubmit={(e) => {
          e.preventDefault();
          submit();
        }}
      >
        <label>
          Sheet name
          <input
            required
            value={title}
            onChange={(e) => rename(e.target.value)}
          />
        </label>
        {base && (
          <label>
            <input
              type="checkbox"
              checked={copy}
              onChange={(e) => duplicate(e.target.checked)}
            />{" "}
            Save as separate sheet
          </label>
        )}
        <div>
          {fields.map((f) => f.section + " / " + f.labelEn).join(" · ")}
        </div>
        <details>
          <summary>Edit sheet fields</summary>
          <input
            type="search"
            placeholder="Find a standard field"
            value={search}
            onChange={(e) => query(e.target.value)}
          />
          <div className="actions">
            {starters(reading)
              .filter(
                (f) =>
                  !fields.some((a) => a.key === f.key) &&
                  f.labelEn.toLowerCase().includes(search.toLowerCase()),
              )
              .map((f) => (
                <button
                  type="button"
                  key={f.key}
                  onClick={() => set([...fields, f])}
                >
                  + {f.labelEn}
                </button>
              ))}
          </div>
          {fields.map((f, i) => {
            const custom = f.key.startsWith("custom_");
            function update(patch: Partial<Field>) {
              set(fields.map((x) => (x === f ? { ...f, ...patch } : x)));
            }
            function move(dir: number) {
              const reordered = fields.slice();
              reordered.splice(i, 1);
              reordered.splice(i + dir, 0, f);
              set(reordered);
            }
            return (
              <article key={f.id}>
                <div className="actions">
                  <b>{f.labelEn}</b>
                  <button type="button" disabled={!i} onClick={() => move(-1)}>
                    Up
                  </button>
                  <button
                    type="button"
                    disabled={i === fields.length - 1}
                    onClick={() => move(1)}
                  >
                    Down
                  </button>
                  <button
                    type="button"
                    onClick={() => set(fields.filter((x) => x !== f))}
                  >
                    Remove
                  </button>
                </div>
                <div className="grid">
                  <label>
                    Label
                    <input
                      required
                      value={f.labelEn}
                      onChange={(e) => update({ labelEn: e.target.value })}
                    />
                  </label>
                  <label>
                    Section
                    <input
                      value={f.section}
                      onChange={(e) => update({ section: e.target.value })}
                    />
                  </label>
                  {custom && (
                    <>
                      {!reading && (
                        <label>
                          Type
                          <select
                            value={f.type}
                            onChange={(e) =>
                              update({
                                type: e.target.value,
                                choices: [],
                                canonicalUnit: null,
                                defaultUnit: null,
                                minimum: null,
                                maximum: null,
                                step: null,
                                customUnitLabel: null,
                              })
                            }
                          >
                            {["text", "number", "boolean", "choice"].map(
                              (t) => (
                                <option key={t}>{t}</option>
                              ),
                            )}
                          </select>
                        </label>
                      )}
                      {reading && (
                        <label>
                          Scope
                          <select
                            value={f.scope}
                            onChange={(e) =>
                              update({ scope: e.target.value, position: "car" })
                            }
                          >
                            <option>vehicle</option>
                            <option>environment</option>
                          </select>
                        </label>
                      )}
                      {f.scope !== "environment" && (
                        <label>
                          Positions
                          <select
                            value={f.position}
                            onChange={(e) =>
                              update({ position: e.target.value })
                            }
                          >
                            <option value="car">Whole car</option>
                            <option value="axle">Front / rear</option>
                            <option value="corner">Four corners</option>
                          </select>
                        </label>
                      )}
                    </>
                  )}
                  {f.type === "number" && (
                    <>
                      <label>
                        Entry unit
                        <select
                          value={f.defaultUnit ?? ""}
                          onChange={(e) => {
                            const u = e.target.value;
                            update({
                              defaultUnit: u || null,
                              canonicalUnit:
                                Object.keys(units).find((k) =>
                                  units[k].includes(u),
                                ) ?? null,
                              customUnitLabel: null,
                            });
                          }}
                        >
                          {custom && <option value="">No conversion</option>}
                          {(custom
                            ? Object.values(units).flat()
                            : (units[f.canonicalUnit ?? ""] ?? [""])
                          ).map((u) => (
                            <option key={u}>{u}</option>
                          ))}
                        </select>
                      </label>
                      {custom && !f.canonicalUnit && (
                        <label>
                          Unit label
                          <input
                            value={f.customUnitLabel ?? ""}
                            onChange={(e) =>
                              update({
                                customUnitLabel: e.target.value || null,
                              })
                            }
                          />
                        </label>
                      )}
                      {(["minimum", "maximum", "step"] as const).map((k) => (
                        <label key={k}>
                          {k} {f.canonicalUnit}
                          <input
                            type="number"
                            step="any"
                            min={k === "step" ? 0.0000001 : undefined}
                            value={f[k] ?? ""}
                            onChange={(e) =>
                              update({
                                [k]:
                                  e.target.value === ""
                                    ? null
                                    : e.target.valueAsNumber,
                              })
                            }
                          />
                        </label>
                      ))}
                    </>
                  )}
                </div>
                {f.type === "choice" && (
                  <>
                    {f.choices.map((c, index) => (
                      <div className="actions" key={c.code}>
                        <input
                          aria-label="Choice"
                          required
                          value={c.labelEn}
                          onChange={(e) =>
                            update({
                              choices: f.choices.map((a) =>
                                a === c ? { ...a, labelEn: e.target.value } : a,
                              ),
                            })
                          }
                        />
                        <button
                          type="button"
                          disabled={!index}
                          onClick={() => {
                            const choices = [...f.choices];
                            choices.splice(index, 1);
                            choices.splice(index - 1, 0, c);
                            update({ choices });
                          }}
                        >
                          Up
                        </button>
                        {f.key !== "tyre_state" && (
                          <button
                            type="button"
                            onClick={() =>
                              update({
                                choices: f.choices.filter((a) => a !== c),
                              })
                            }
                          >
                            Remove
                          </button>
                        )}
                      </div>
                    ))}
                    {f.key !== "tyre_state" && (
                      <button
                        type="button"
                        onClick={() =>
                          update({
                            choices: [
                              ...f.choices,
                              { code: "c" + uuid().slice(0, 8), labelEn: "" },
                            ],
                          })
                        }
                      >
                        Add choice
                      </button>
                    )}
                  </>
                )}
              </article>
            );
          })}
          <button
            type="button"
            onClick={() =>
              set([
                ...fields,
                field(
                  "custom_" + uuid().replaceAll("-", ""),
                  "New field",
                  "Custom",
                  undefined,
                  undefined,
                  "car",
                ),
              ])
            }
          >
            Add custom field
          </button>
        </details>
        {issue && <aside>{issue}</aside>}
        <div>
          <button
            className="primary"
            disabled={!title.trim() || !fields.length}
          >
            Save sheet
          </button>
        </div>
      </form>
    </Panel>
  );
}
export function Templates({ desk }: { desk: Desk }) {
  const [editing, set] = useState<{ reading: boolean; base?: Row }>();
  return (
    <>
      {editing && (
        <Designer desk={desk} {...editing} close={() => set(undefined)} />
      )}
      {[false, true].map((reading) => (
        <section key={String(reading)}>
          <div className="bar">
            <h3>{reading ? "Measurement sheets" : "Setup sheets"}</h3>
            {desk.edit && (
              <button className="primary" onClick={() => set({ reading })}>
                Create sheet
              </button>
            )}
          </div>
          {newest(
            reading ? desk.state.measurementTemplates : desk.state.templates,
          ).map((base) => (
            <article key={base.id}>
              <b>
                {base.name} · v{base.version}
              </b>
              <p>
                {definitions(
                  reading ? desk.state.measurementFields : desk.state.fields,
                  base.id,
                )
                  .map((f) => f.labelEn)
                  .join(" · ")}
              </p>
              {desk.edit && (
                <button onClick={() => set({ reading, base })}>
                  Edit sheet fields
                </button>
              )}
            </article>
          ))}
        </section>
      ))}
    </>
  );
}

const positions: Record<string, string[]> = {
  car: ["car"],
  axle: ["front", "rear"],
  corner: ["fl", "fr", "rl", "rr"],
};
const place: Record<string, string> = {
  car: "Whole car",
  front: "Front",
  rear: "Rear",
  fl: "FL",
  fr: "FR",
  rl: "RL",
  rr: "RR",
};
type Values = Record<string, string>;
const key = (f: Field, p: string) => f.id + ":" + p;
const initial = (desk: Desk, id: string | undefined) =>
  Object.fromEntries(
    desk.state.values
      .filter((v) => v.setupVersionId === id)
      .map((v) => [
        v.fieldId + ":" + v.position,
        String(v.numberValue ?? v.textValue),
      ]),
  );
const unitKey = (f: Field) => draftKey("unit." + f.key);
function unit(f: Field) {
  const u = localStorage.getItem(unitKey(f));
  if (u && units[f.canonicalUnit ?? ""]?.includes(u)) return u;
  return f.defaultUnit || f.canonicalUnit || f.customUnitLabel || "";
}
function Control({
  field: f,
  label,
  value,
  change,
  u,
}: {
  field: Field;
  label: string;
  value: string;
  change: (v: string) => void;
  u: string;
}) {
  if (f.type === "choice" || f.type === "boolean") {
    const choices =
      f.type === "choice"
        ? f.choices
        : [
            { code: "true", labelEn: "Yes" },
            { code: "false", labelEn: "No" },
          ];
    return (
      <label>
        {label}
        <select value={value} onChange={(e) => change(e.target.value)}>
          <option value="">—</option>
          {choices.map((c) => (
            <option key={c.code} value={c.code}>
              {c.labelEn}
            </option>
          ))}
        </select>
      </label>
    );
  }
  const numeric = f.type === "number";
  const n = Number(value);
  const warn =
    value !== "" &&
    ((f.minimum != null && n < f.minimum) ||
      (f.maximum != null && n > f.maximum));
  return (
    <label>
      {label} {u}
      <div className="cell">
        {f.step && (
          <button
            type="button"
            aria-label="Decrease"
            onClick={() => change(String(n - f.step!))}
          >
            −
          </button>
        )}
        <input
          type={numeric ? "number" : "text"}
          step="any"
          min={
            ["target_hot_pressure", "pressure"].includes(f.key)
              ? 0.000001
              : undefined
          }
          placeholder="—"
          value={numeric && value !== "" ? display(n, u) : value}
          onChange={(e) =>
            change(
              numeric && e.target.value !== ""
                ? String(canonical(e.target.valueAsNumber, u))
                : e.target.value,
            )
          }
        />
        {f.step && (
          <button
            type="button"
            aria-label="Increase"
            onClick={() => change(String(n + f.step!))}
          >
            +
          </button>
        )}
      </div>
      {warn && <em>Outside suggested range</em>}
    </label>
  );
}
function Cells({
  fields,
  values,
  update,
  baseline = {},
}: {
  fields: Field[];
  values: Values;
  update: (v: Values) => void;
  baseline?: Values;
}) {
  const [, render] = useState(0);
  return (
    <>
      {fields.map((f) => {
        const u = unit(f);
        const locations = positions[f.position];
        function apply(keys: string[], v: string) {
          if (
            keys.length > 1 &&
            keys.some((p) => values[key(f, p)]) &&
            !confirm(
              "Replace " +
                keys
                  .map((p) => place[p] + " " + (values[key(f, p)] || "—"))
                  .join(", ") +
                "?",
            )
          )
            return;
          update({
            ...values,
            ...Object.fromEntries(keys.map((p) => [key(f, p), v])),
          });
        }
        return (
          <section key={f.id}>
            <div className="bar">
              <b>
                {f.section} / {f.labelEn}
              </b>
              {units[f.canonicalUnit ?? ""]?.length > 1 && (
                <select
                  aria-label={"Unit for " + f.labelEn}
                  value={localStorage.getItem(unitKey(f)) ?? ""}
                  onChange={(e) => {
                    localStorage.setItem(unitKey(f), e.target.value);
                    render((n) => n + 1);
                  }}
                >
                  <option value="">Team · {f.defaultUnit}</option>
                  {units[f.canonicalUnit!].map((u) => (
                    <option key={u}>{u}</option>
                  ))}
                </select>
              )}
            </div>
            <div className="cells">
              {locations.map((p) => (
                <Control
                  key={p}
                  field={f}
                  label={place[p]}
                  value={values[key(f, p)] ?? ""}
                  change={(v) => apply([p], v)}
                  u={u}
                />
              ))}
            </div>
            {locations.length > 1 && (
              <div className="actions">
                {[
                  "All",
                  ...(f.position === "corner" ? ["Front", "Rear"] : []),
                ].map((g, i) => {
                  const targets = locations.filter(
                    (p) => !i || p[0] === g[0].toLowerCase(),
                  );
                  const distinct = new Set(
                    targets.map((p) => values[key(f, p)]),
                  );
                  return (
                    <button
                      type="button"
                      key={g}
                      onClick={() =>
                        apply(targets, values[key(f, targets[0])] ?? "")
                      }
                    >
                      Copy {place[targets[0]]} to {g}
                      {distinct.size > 1 ? " · mixed" : ""}
                    </button>
                  );
                })}
              </div>
            )}
            {locations.map((p) => {
              const k = key(f, p);
              return (
                (values[k] ?? "") !== (baseline[k] ?? "") && (
                  <small key={p}>
                    {place[p]} · {baseline[k] || "—"} → {values[k] || "—"}{" "}
                    {f.canonicalUnit}
                  </small>
                )
              );
            })}
          </section>
        );
      })}
    </>
  );
}
type Draft = {
  carId: string;
  templateId: string;
  forkedFromId?: string;
  label: string;
  reason: string;
  values: Values;
  updated: string;
};
function caption(v: Row) {
  return [v.label || ref(v), when(v.recordedAt, "UTC") + " UTC"].join(" · ");
}
export function Setups({
  desk,
  car,
  stint,
}: {
  desk: Desk;
  car: Row;
  stint?: Row;
}) {
  const { state, save } = desk;
  const [mode, set] = useState("");
  const [temp, choose] = useState("");
  const [work, load] = useState<Draft | null>(null);
  const [target, select] = useState(stint?.id ?? "");
  const [show, setShow] = useState("");
  const versions = state.versions
    .filter((v) => v.carId === car.id)
    .sort((a, b) => b.recordedAt.localeCompare(a.recordedAt));
  const assigned = find(versions, stint?.setupVersionId);
  const focus = find(versions, show);
  const pinned = find(state.templates, work?.templateId ?? focus?.templateId);
  const sheets = newest(state.templates);
  const runs = live(state.stints).filter(
    (s) => s.carId === car.id && s.state !== "cancelled",
  );
  const run = find(runs, target);
  const saved = draft(car.id) as Draft | null;
  const base = find(state.versions, work?.forkedFromId);
  function begin(templateId: string, parent?: Row) {
    if (saved && !confirm("Replace the private draft on this car?")) return;
    const next = {
      carId: car.id,
      templateId,
      forkedFromId: parent?.id,
      label: "",
      reason: "",
      values: initial(desk, parent?.id),
      updated: now(),
    };
    if (keepDraft(car.id, next)) {
      load(next);
      set("");
    }
  }
  function change(patch: Partial<Draft>) {
    const next = { ...work!, ...patch, updated: now() };
    keepDraft(car.id, next);
    load(next);
  }
  function commit(assign: boolean) {
    if (!work || !pinned) return;
    if (work.forkedFromId && !base)
      return desk.notify("Starting version unavailable. Recheck your access.");
    const before: Values = initial(desk, work.forkedFromId ?? "");
    const values = Object.keys({ ...before, ...work.values })
      .filter((k) => (before[k] ?? "") !== (work.values[k] ?? ""))
      .map((k) => {
        const [fieldId, position] = k.split(":");
        const field = find(state.fields, fieldId)!;
        const value = work.values[k];
        return {
          fieldId,
          position,
          ...(field.type === "number"
            ? {
                numberValue: value ? Number(value) : null,
                unit: field.canonicalUnit,
              }
            : { textValue: value || null }),
        };
      });
    if (
      assign &&
      (!run ||
        !confirm(
          "Save and assign to " +
            name(state.sessions, run.sessionId) +
            " S" +
            run.ord +
            " replacing " +
            (find(versions, run.setupVersionId)?.label ??
              "current assignment") +
            "?",
        ))
    )
      return;
    const id = save(
      "setup",
      {
        carId: car.id,
        templateId: pinned.id,
        label: work.label || null,
        reason: work.reason || null,
        recordedAt: now(),
        forkedFromId: work.forkedFromId,
        stintId: assign ? run?.id : null,
        values,
      },
      assign ? { rowVersion: run!.rowVersion } : undefined,
    );
    if (id) {
      keepDraft(car.id, null);
      load(null);
      setShow(id);
    }
  }
  const writable = desk.write && !car.retiredAt && (!state.scoped || !!stint);
  return (
    <section>
      <div className="bar">
        <h3>
          <SlidersHorizontal /> Setups · {car.name}
        </h3>
        {writable && !work && (
          <button onClick={() => set("start")}>New setup</button>
        )}
      </div>
      {stint && (
        <label>
          Assigned setup
          <select
            disabled={!desk.write || stint.state === "cancelled"}
            value={stint.setupVersionId ?? ""}
            onChange={(e) => {
              const setupVersionId = e.target.value || null;
              if (
                confirm(
                  "Change S" +
                    stint.ord +
                    " from " +
                    (assigned ? caption(assigned) : "unassigned") +
                    " to " +
                    (setupVersionId
                      ? caption(find(versions, setupVersionId)!)
                      : "unassigned") +
                    "?",
                )
              )
                save("assign", { setupVersionId }, stint);
            }}
          >
            <option value="">No setup assigned</option>
            {versions.map((v) => (
              <option key={v.id} value={v.id}>
                {caption(v)}
              </option>
            ))}
          </select>
        </label>
      )}
      {saved && !work && writable && (
        <aside>
          Draft on this device · {saved.label || "Untitled"} ·{" "}
          {when(saved.updated, "UTC")} UTC · from{" "}
          {find(state.versions, saved.forkedFromId ?? "")?.label || "blank"}
          <button
            onClick={() => {
              load(saved);
              set("");
            }}
          >
            Resume
          </button>
          <button
            onClick={() => {
              if (confirm("Discard local draft?")) {
                keepDraft(car.id, null);
                set("discarded");
              }
            }}
          >
            Discard
          </button>
        </aside>
      )}
      {mode === "design" && (
        <Designer
          desk={desk}
          reading={false}
          close={() => set("start")}
          created={(id) => begin(id)}
        />
      )}
      {mode === "start" && (
        <Panel title="Choose starting version" close={() => set("")}>
          {state.versions
            .filter((v) => !state.scoped || v.id === assigned?.id)
            .map((v) => (
              <button
                className="row"
                key={v.id}
                onClick={() => begin(v.templateId, v)}
              >
                <b>{name(state.cars, v.carId)}</b> {caption(v)} ·{" "}
                {name(state.people, v.authorId)}{" "}
                {v.carId !== car.id && " · Copy to " + car.name}
              </button>
            ))}
          {desk.edit && (
            <>
              <label>
                Start blank from a team sheet
                <select value={temp} onChange={(e) => choose(e.target.value)}>
                  <option value="">Select sheet</option>
                  {options(sheets)}
                </select>
              </label>
              <div className="actions">
                <button disabled={!temp} onClick={() => begin(temp)}>
                  Start draft
                </button>
                <button onClick={() => set("design")}>Create sheet</button>
              </div>
            </>
          )}
        </Panel>
      )}
      {work && pinned && (
        <Panel
          title={"Private draft · " + pinned.name + " v" + pinned.version}
          close={() => load(null)}
        >
          <form
            onSubmit={(e) => {
              e.preventDefault();
              commit(
                (e.nativeEvent as SubmitEvent).submitter?.getAttribute(
                  "value",
                ) === "assign",
              );
            }}
          >
            <div className="grid">
              <label>
                Label
                <input
                  value={work.label}
                  onChange={(e) => change({ label: e.target.value })}
                />
              </label>
              <label>
                Reason
                <input
                  value={work.reason}
                  onChange={(e) => change({ reason: e.target.value })}
                />
              </label>
            </div>
            <p>
              Changes from {base ? caption(base) : "blank"} · empty cells stay
              unknown
            </p>
            <Cells
              fields={definitions(state.fields, pinned.id)}
              values={work.values}
              baseline={initial(desk, base?.id)}
              update={(values) => change({ values })}
            />
            <label>
              Stint
              <select value={target} onChange={(e) => select(e.target.value)}>
                <option value="">No assignment</option>
                {runs.map((r) => (
                  <option value={r.id} key={r.id}>
                    {name(state.sessions, r.sessionId)} S{r.ord} ·{" "}
                    {find(versions, r.setupVersionId)?.label ?? "unassigned"}
                  </option>
                ))}
              </select>
            </label>
            <div className="actions">
              {desk.edit && <button>Save only</button>}
              {run && (
                <button className="primary" value="assign">
                  Save and assign to S{run.ord}
                </button>
              )}
            </div>
          </form>
        </Panel>
      )}
      {!!versions.length && (
        <details open={!stint}>
          <summary>Version history · {versions.length}</summary>
          {versions.map((v) => (
            <button
              className="row"
              key={v.id}
              onClick={() => {
                load(null);
                setShow(v.id);
              }}
            >
              {caption(v)} · {name(state.people, v.authorId)} · {ref(v)}
            </button>
          ))}
        </details>
      )}
      {focus && pinned && !work && (
        <Panel title={caption(focus)} close={() => setShow("")}>
          <p>
            {pinned.name} · v{pinned.version} ·{" "}
            {name(state.people, focus.authorId)}
          </p>
          <Compare desk={desk} version={focus} />
          <Notes desk={desk} kind="setupVersion" row={focus} />
        </Panel>
      )}
    </section>
  );
}
function Compare({ desk, version }: { desk: Desk; version: Row }) {
  const [against, select] = useState(version.forkedFromId ?? "");
  const [all, toggle] = useState(!version.forkedFromId);
  const state = desk.state;
  const before = initial(desk, against),
    after = initial(desk, version.id);
  const fields = definitions(state.fields, version.templateId);
  function describe(f: Field, v: string) {
    if (!v) return "Unknown";
    if (f.type === "number") return display(Number(v), unit(f)) + " " + unit(f);
    return f.choices.find((c) => c.code === v)?.labelEn ?? v;
  }
  return (
    <>
      <label>
        Compare with
        <select value={against} onChange={(e) => select(e.target.value)}>
          <option value="">Blank</option>
          {state.versions
            .filter(
              (v) => v.templateId === version.templateId && v.id !== version.id,
            )
            .map((v) => (
              <option value={v.id} key={v.id}>
                {name(state.cars, v.carId)} · {caption(v)}
              </option>
            ))}
        </select>
      </label>
      <label>
        <input
          type="checkbox"
          checked={all}
          onChange={(e) => toggle(e.target.checked)}
        />{" "}
        All settings
      </label>
      {fields.map((f) =>
        positions[f.position].map((p) => {
          const k = key(f, p);
          if (!all && before[k] === after[k]) return null;
          return (
            <div key={k} className="row">
              <b>
                {f.labelEn} · {place[p]}
              </b>
              <span>
                {describe(f, before[k])} → {describe(f, after[k])}
              </span>
            </div>
          );
        }),
      )}
    </>
  );
}
function Reading({ desk, row }: { desk: Desk; row: Row }) {
  const { state } = desk;
  const f = find(state.measurementFields, row.fieldId)!;
  const prior = find(state.measurements, row.supersedesId);
  const u = unit(f as unknown as Field);
  return (
    <div className="row">
      <b>
        {f.labelEn} · {place[row.position]}
      </b>
      {display(row.value, u)} {u}
      <small>
        {name(state.people, row.enteredBy)} · {when(row.clientAt, "UTC")} UTC
      </small>
      {desk.write && !row.pending && (
        <button
          onClick={() => {
            const value = prompt(
              "Correct " +
                f.labelEn +
                " · " +
                place[row.position] +
                " (" +
                u +
                ")",
              String(display(row.value, u)),
            );
            if (value?.trim() && Number.isFinite(Number(value)))
              desk.save("correction", {
                supersedesId: row.id,
                value: canonical(Number(value), u),
                unit: row.unit,
              });
          }}
        >
          Correct
        </button>
      )}
      {prior && (
        <details>
          <summary>History</summary>
          <Reading desk={{ ...desk, write: false }} row={prior} />
        </details>
      )}
    </div>
  );
}
export function Checks({
  desk,
  row,
  zone,
  stint = false,
}: {
  desk: Desk;
  row: Row;
  zone: string;
  stint?: boolean;
}) {
  const { state, save } = desk;
  const [mode, open] = useState("");
  const [temp, pick] = useState("");
  const [values, set] = useState<Values>({});
  const [at, time] = useState(() => localTime(now(), zone));
  const [issue, fail] = useState("");
  const templates = newest(state.measurementTemplates);
  const fields = definitions(state.measurementFields, temp).filter(
    (f) => stint || f.scope === "environment",
  );
  const groups = state.groups
    .filter((g) => (stint ? g.stintId === row.id : g.sessionId === row.id))
    .sort((a, b) => b.measuredAt.localeCompare(a.measuredAt));
  const latest = state.measurements.filter(
    (m) => !state.measurements.some((next) => next.supersedesId === m.id),
  );
  const fallback = new Map<string, { reading: Row; group: Row }>();
  if (stint && row.pitOutAt) {
    const distance = (g: Row) =>
      Math.abs(Date.parse(g.measuredAt) - Date.parse(row.pitOutAt));
    const sources = state.groups
      .filter((g) => g.stintId === row.id || g.sessionId === row.sessionId)
      .sort(
        (a, b) =>
          Number(!!b.stintId) - Number(!!a.stintId) ||
          distance(a) - distance(b) ||
          a.id.localeCompare(b.id),
      );
    for (const group of sources)
      for (const reading of latest.filter((m) => m.groupId === group.id)) {
        const f = find(state.measurementFields, reading.fieldId)!;
        if (f.scope === "environment" && !fallback.has(f.key))
          fallback.set(f.key, { reading, group });
      }
  }
  return (
    <section>
      <h3>
        <Gauge /> {stint ? "Measurements" : "Weather and track"}
      </h3>
      {[...fallback.values()].map(({ reading, group }) => (
        <p key={reading.id}>
          {find(state.measurementFields, reading.fieldId)?.labelEn} ·{" "}
          {reading.value} {reading.unit} ·{" "}
          {group.stintId ? "Stint" : name(state.sessions, row.sessionId)} ·{" "}
          {when(group.measuredAt, zone)}
        </p>
      ))}
      {desk.write && (
        <div className="actions">
          <button
            onClick={() => {
              open("check");
              pick(templates[0]?.id ?? "");
              time(localTime(now(), zone));
            }}
          >
            Add check
          </button>
          {desk.edit && (
            <button onClick={() => open("design")}>Create sheet</button>
          )}
        </div>
      )}
      {mode === "design" && (
        <Designer
          desk={desk}
          reading
          close={() => open("")}
          created={(id) => {
            pick(id);
            open("check");
          }}
        />
      )}
      {mode === "check" && (
        <Panel title="Add check" close={() => open("")}>
          <form
            onSubmit={(e) => {
              e.preventDefault();
              const measurements = fields.flatMap((f) =>
                positions[f.position]
                  .filter((p) => values[key(f, p)])
                  .map((position) => ({
                    fieldId: f.id,
                    position,
                    value: Number(values[key(f, position)]),
                    unit: f.canonicalUnit ?? "",
                  })),
              );
              if (!measurements.length)
                return fail("Enter at least one reading.");
              let measuredAt;
              try {
                measuredAt = instant(at, zone);
              } catch {
                return fail("Check observation time.");
              }
              const phase = new FormData(e.currentTarget).get("phase");
              if (
                save("group", {
                  templateId: temp,
                  measuredAt,
                  measurements,
                  ...(stint
                    ? { stintId: row.id, phase }
                    : { sessionId: row.id }),
                })
              ) {
                set({});
                open("");
              }
            }}
          >
            <label>
              Sheet
              <select
                required
                value={temp}
                onChange={(e) => {
                  pick(e.target.value);
                  set({});
                }}
              >
                <option value="">Choose sheet</option>
                {options(templates)}
              </select>
            </label>
            <label>
              Observed · {zone}
              <input
                required
                type="datetime-local"
                step="any"
                value={at}
                onChange={(e) => time(e.target.value)}
              />
            </label>
            {stint && (
              <label>
                Phase
                <select name="phase">
                  <option value="before_run">Before run</option>
                  <option value="after_run">After run</option>
                  <option value="other">Other</option>
                </select>
              </label>
            )}
            <Cells fields={fields} values={values} update={set} />
            {issue && <aside>{issue}</aside>}
            <div>
              <button className="primary" disabled={!fields.length}>
                Save check
              </button>
            </div>
          </form>
        </Panel>
      )}
      {groups.map((g) => (
        <article key={g.id}>
          <b>
            {when(g.measuredAt, zone)} ·{" "}
            {g.phase?.replaceAll("_", " ") ?? "Session"}
          </b>
          <p>{name(state.people, g.authorId)}</p>
          {latest
            .filter((m) => m.groupId === g.id)
            .map((m) => (
              <Reading key={m.id} desk={desk} row={m} />
            ))}
        </article>
      ))}
    </section>
  );
}
