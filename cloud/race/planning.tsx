import { useState } from "react";
import {
  Plus,
  ChevronRight,
  CalendarDays,
  Flag,
  UserRound,
  CarFront,
} from "lucide-react";
import { type Desk, type Row } from "./sync";
import {
  find,
  live,
  byOrder,
  ref,
  name,
  localTime,
  instant,
  when,
  options,
  Panel,
  Remove,
  Notes,
} from "./ui";
import { StintData } from "./stint-data";
import { Checks, Setups } from "./sheets";

type EditorProps = { desk: Desk; row?: Row; close: () => void };
export function Register({
  desk,
  row,
  close,
  after,
}: { after?: (id: string) => void } & EditorProps) {
  const [query, setQuery] = useState(row?.name ?? "");
  const [model, setModel] = useState(row?.model ?? "");
  const matches = live(desk.state.cars).filter(
    (c) =>
      c.id !== row?.id &&
      [c.name, c.model].some(
        (v, i) =>
          v && v.toLowerCase() === (i ? model : query).trim().toLowerCase(),
      ),
  );
  return (
    <Panel title={row ? "Edit car" : "Add car"} close={close}>
      <form
        onSubmit={(e) => {
          e.preventDefault();
          const data = Object.fromEntries(
            new FormData(e.currentTarget).entries(),
          );
          const year = String(data.modelYear);
          const id = desk.save(
            "car",
            {
              name: query.trim(),
              model: model.trim() || null,
              manufacturer: String(data.manufacturer).trim() || null,
              chassisNumber: String(data.chassisNumber).trim() || null,
              modelYear: year ? Number(year) : null,
            },
            row,
          );
          if (id) {
            close();
            after?.(id);
          }
        }}
      >
        <label>
          Name
          <input
            autoFocus
            required
            value={query}
            onChange={(e) => setQuery(e.target.value)}
          />
        </label>
        <details open={!!row}>
          <summary>Optional details</summary>
          <div className="grid">
            <label>
              Manufacturer
              <input name="manufacturer" defaultValue={row?.manufacturer} />
            </label>
            <label>
              Model
              <input value={model} onChange={(e) => setModel(e.target.value)} />
            </label>
            <label>
              Model year
              <input
                name="modelYear"
                type="number"
                min="1885"
                max="9999"
                defaultValue={row?.modelYear}
              />
            </label>
            <label>
              Chassis number
              <input name="chassisNumber" defaultValue={row?.chassisNumber} />
            </label>
          </div>
        </details>
        {!!matches.length && (
          <aside>
            Possible matches{" "}
            {matches.map((c) => (
              <p key={c.id}>
                {name(desk.state.cars, c.id)} · {c.chassisNumber || ref(c)}{" "}
                <button
                  type="button"
                  onClick={() => {
                    close();
                    after?.(c.id);
                  }}
                >
                  Open existing
                </button>
              </p>
            ))}
          </aside>
        )}
        <div>
          <button className="primary" disabled={!query.trim()}>
            {matches.length && !row ? "Create separate car" : "Save"}
          </button>
        </div>
      </form>
    </Panel>
  );
}
export function Cars({ desk }: { desk: Desk }) {
  const { state, edit, admin, save } = desk;
  const [selection, select] = useState("");
  const [editing, setEdit] = useState(false);
  const [search, query] = useState("");
  const car = find(live(state.cars), selection);
  const runs = live(state.stints).filter((s) => s.carId === selection);
  const details = (c: Row) =>
    [c.manufacturer, c.model, c.modelYear, c.chassisNumber]
      .filter(Boolean)
      .join(" · ");
  const matches = live(state.cars).filter((c) =>
    (c.name + " " + details(c)).toLowerCase().includes(search.toLowerCase()),
  );
  if (car)
    return (
      <>
        <button
          onClick={() => {
            select("");
            setEdit(false);
          }}
        >
          ‹ All cars
        </button>
        <article>
          <small>
            {car.retiredAt ? "Retired" : "Active"} · {ref(car)}
          </small>
          <h2>{car.name}</h2>
          <p>{details(car)}</p>
          <div className="actions">
            {edit && <button onClick={() => setEdit(true)}>Edit car</button>}
            {admin && (
              <button
                onClick={() => {
                  if (car.retiredAt) save("reactivate", {}, car);
                  else if (
                    confirm(
                      "Retire " +
                        car.name +
                        "? Existing plans stay linked. Planned stints: " +
                        runs
                          .filter((r) => r.state === "planned")
                          .map(
                            (r) =>
                              name(state.sessions, r.sessionId) + " S" + r.ord,
                          )
                          .join(", "),
                    )
                  )
                    save("retire", {}, car);
                }}
              >
                {car.retiredAt ? "Reactivate" : "Retire car"}
              </button>
            )}
            <Remove desk={desk} row={car} kind="car" />
          </div>
        </article>
        {editing && (
          <Register desk={desk} row={car} close={() => setEdit(false)} />
        )}
        <Setups key={car.id} desk={desk} car={car} />
        <Notes desk={desk} kind="car" row={car} />
      </>
    );
  return (
    <>
      <div className="bar">
        <input
          type="search"
          aria-label="Search cars"
          placeholder="Search cars or chassis"
          value={search}
          onChange={(e) => query(e.target.value)}
        />
        {edit && (
          <button className="primary" onClick={() => setEdit(true)}>
            <Plus /> Add car
          </button>
        )}
      </div>
      {editing && (
        <Register desk={desk} close={() => setEdit(false)} after={select} />
      )}
      {[false, true].map((retired) => (
        <section key={String(retired)}>
          <h3>{retired ? "Retired" : "Active"}</h3>
          {matches
            .filter((c) => !!c.retiredAt === retired)
            .map((c) => (
              <button className="row" key={c.id} onClick={() => select(c.id)}>
                <CarFront />
                <strong>{name(state.cars, c.id)}</strong>
                <span>{details(c)}</span>
                <ChevronRight />
              </button>
            ))}
          {!matches.some((c) => !!c.retiredAt === retired) && (
            <p>No {retired ? "retired" : "active"} cars.</p>
          )}
        </section>
      ))}
    </>
  );
}
type PlanType = "event" | "session" | "stint";
function PlanForm({
  desk,
  kind,
  row: initialRow,
  close,
  event,
  session,
  focusPlans = false,
}: {
  kind: PlanType;
  event?: Row;
  session?: Row;
  focusPlans?: boolean;
} & EditorProps) {
  // Keep the version that supplied the form defaults across background syncs.
  const [original] = useState(initialRow);
  const row = kind === "session" ? original : initialRow;
  const { state } = desk;
  const [issue, report] = useState("");
  const [adding, add] = useState(false);
  const [car, setCar] = useState(row?.carId ?? "");
  const [driver, setDriver] = useState(row?.driverId ?? "");
  const zone =
    event?.timeZone ?? Intl.DateTimeFormat().resolvedOptions().timeZone;
  const stint = kind === "stint";
  const title = row ? "Edit " + kind : "Add " + kind;
  const fields = stint ? ["pitOutAt", "pitInAt"] : ["actualStart", "actualEnd"];
  const count =
    (stint
      ? state.stints.filter((s) => s.sessionId === session?.id)
      : state.sessions.filter((s) => s.eventId === event?.id)
    ).reduce((n, s) => Math.max(n, s.ord), 0) + 1;
  function submit(form: HTMLFormElement) {
    const values = new FormData(form);
    const get = (key: string) => String(values.get(key) ?? "").trim();
    const data: Record<string, any> = {};
    if (!stint) {
      data.name = get("name");
      data.kind = get("kind");
    }
    if (kind === "event") {
      Object.assign(data, {
        timeZone: get("timeZone"),
        venue: get("venue") || null,
        startsOn: get("startsOn"),
        endsOn: get("endsOn") || get("startsOn"),
      });
      try {
        new Intl.DateTimeFormat("en", { timeZone: data.timeZone });
      } catch {
        return report("Choose a venue time zone.");
      }
      if (data.endsOn < data.startsOn)
        return report("End date must be on or after start date.");
    } else {
      data.ord = Number(get("ord"));
      data.trackCondition = get("trackCondition") || null;
      for (const [start, end] of [["plannedStart", "plannedEnd"], fields]) {
        for (const k of [start, end]) {
          try {
            data[k] = instant(get(k), zone);
          } catch {
            form.elements.namedItem(k) instanceof HTMLElement &&
              (form.elements.namedItem(k) as HTMLElement).focus();
            return report("Time is ambiguous or invalid in " + zone);
          }
        }
        if (data[start] && data[end] && data[start] >= data[end]) {
          (form.elements.namedItem(end) as HTMLElement).focus();
          return report("End time must follow start time.");
        }
      }
      if (stint) {
        Object.assign(data, {
          carId: car || null,
          driverId: driver || null,
          sessionId: session!.id,
          state: get("state"),
        });
        if (data.state === "driven" && (!data.carId || !data.pitOutAt))
          return report("Driven stints require a car and pit-out time.");
        if (
          data.state === "cancelled" &&
          !confirm(
            "Cancel S" + data.ord + " for " + name(state.people, driver) + "?",
          )
        )
          return;
        if (row?.setupVersionId && car !== row.carId) {
          if (!confirm("Changing cars clears the assigned setup. Continue?"))
            return;
          data.setupVersionId = null;
        }
      } else
        Object.assign(data, {
          eventId: event!.id,
          venueDay: get("venueDay") || null,
          plans: get("plans") || null,
          goals: get("goals") || null,
        });
    }
    const id = desk.save(kind, data, row);
    if (id) {
      if (kind === "event") localStorage.setItem("inferno.race.event", id);
      close();
    }
  }
  return (
    <Panel title={title} close={close}>
      <form
        onSubmit={(e) => {
          e.preventDefault();
          submit(e.currentTarget);
        }}
      >
        {!stint && (
          <div className="grid">
            <label>
              Name
              <input
                required
                autoFocus={!focusPlans}
                name="name"
                pattern=".*\S.*"
                defaultValue={row?.name}
              />
            </label>
            <label>
              Type
              <select name="kind" defaultValue={row?.kind}>
                {(event
                  ? ["practice", "qualifying", "race"]
                  : ["practice", "race", "test", "other"]
                ).map((t) => (
                  <option key={t}>{t}</option>
                ))}
              </select>
            </label>
          </div>
        )}
        {!event ? (
          <div className="grid">
            <label>
              Venue
              <input name="venue" defaultValue={row?.venue} />
            </label>
            <label>
              Start date
              <input
                required
                type="date"
                name="startsOn"
                defaultValue={row?.startsOn}
              />
            </label>
            <label>
              End date · defaults to start
              <input type="date" name="endsOn" defaultValue={row?.endsOn} />
            </label>
            <label>
              Venue time zone
              <input
                list="zones"
                required
                name="timeZone"
                defaultValue={row?.timeZone ?? zone}
              />
            </label>
            <datalist id="zones">
              {["UTC", ...Intl.supportedValuesOf("timeZone")].map((z) => (
                <option key={z}>{z}</option>
              ))}
            </datalist>
          </div>
        ) : (
          <>
            <div className="grid">
              <label>
                Order
                <input
                  type="number"
                  min="1"
                  name="ord"
                  required
                  defaultValue={row?.ord ?? count}
                />
              </label>
              <label>
                Track condition
                <input
                  name="trackCondition"
                  defaultValue={row?.trackCondition}
                  placeholder={session?.trackCondition ?? "Dry, wet…"}
                />
              </label>
              {stint ? (
                <>
                  <label>
                    Car
                    <select
                      value={car}
                      onChange={(e) => setCar(e.target.value)}
                    >
                      <option value="">Unassigned</option>
                      {options(
                        live(state.cars).filter(
                          (c) => !c.retiredAt || c.id === row?.carId,
                        ),
                      )}
                    </select>
                  </label>
                  <label>
                    Driver
                    <select
                      value={driver}
                      onChange={(e) => setDriver(e.target.value)}
                    >
                      <option value="">Unassigned</option>
                      {options(live(state.people))}
                    </select>
                  </label>
                  <label>
                    Status
                    <select name="state" defaultValue={row?.state}>
                      {["planned", "driven", "cancelled"].map((t) => (
                        <option key={t}>{t}</option>
                      ))}
                    </select>
                  </label>
                </>
              ) : (
                <label>
                  Venue day
                  <input
                    type="date"
                    name="venueDay"
                    defaultValue={row?.venueDay ?? event.startsOn}
                  />
                </label>
              )}
            </div>
            {stint && desk.edit && (
              <div className="actions">
                <button type="button" onClick={() => add(true)}>
                  Add car
                </button>
                <button
                  type="button"
                  onClick={() => {
                    const name = prompt("Driver name")?.trim();
                    if (name) setDriver(desk.save("person", { name }) ?? "");
                  }}
                >
                  Add driver
                </button>
              </div>
            )}
            <strong>{zone}</strong>
            <div className="grid">
              {["plannedStart", "plannedEnd", ...fields].map((k, i) => (
                <label key={k}>
                  {
                    [
                      "Planned start",
                      "Planned end",
                      stint ? "Pit out" : "Actual start",
                      stint ? "Pit in" : "Actual end",
                    ][i]
                  }
                  <input
                    name={k}
                    type="datetime-local"
                    step="any"
                    defaultValue={localTime(row?.[k], zone)}
                  />
                </label>
              ))}
            </div>
          </>
        )}
        {kind === "session" && (
          <fieldset className="session-brief">
            <legend>Plans and goals</legend>
            <div className="grid">
              <label>
                Plans
                <textarea
                  autoFocus={focusPlans}
                  name="plans"
                  defaultValue={row?.plans ?? ""}
                  placeholder="Run five laps, pit, then try the softer rear springs."
                />
              </label>
              <label>
                Goals
                <textarea
                  name="goals"
                  defaultValue={row?.goals ?? ""}
                  placeholder="Keep three clean laps within 0.5 s of each other."
                />
              </label>
            </div>
          </fieldset>
        )}
        {issue && <aside role="alert">{issue}</aside>}
        <div>
          <button className="primary">Save {kind}</button>
        </div>
      </form>
      {adding && (
        <Register desk={desk} close={() => add(false)} after={setCar} />
      )}
    </Panel>
  );
}
function Run({
  desk,
  run,
  event,
  session,
}: {
  desk: Desk;
  run: Row;
  event: Row;
  session: Row;
}) {
  const { state, write } = desk;
  const zone = event.timeZone;
  const [editing, edit] = useState(false);
  const car = find(live(state.cars), run.carId);
  const version = find(state.versions, run.setupVersionId);
  const display = (t: string) => when(t, zone).slice(11) || "—";
  const pending = desk.queue.filter(
    (e) => e.op.id === run.id || e.op.data.stintId === run.id,
  );
  return (
    <div className="stint-row">
      <details className="run">
        <summary>
          <strong>S{run.ord}</strong>
          <div>
            <b>
              Plan · {display(run.plannedStart)} – {display(run.plannedEnd)}
            </b>
            <small>
              {when(run.plannedStart, zone).slice(0, 10)}{" "}
              {run.pitOutAt &&
                !(
                  desk.edit &&
                  state.review &&
                  car &&
                  run.state !== "cancelled"
                ) &&
                " · Actual " +
                  display(run.pitOutAt) +
                  " – " +
                  display(run.pitInAt)}
            </small>
          </div>
          <div>
            {name(state.cars, run.carId)}
            <small>{name(state.people, run.driverId)}</small>
          </div>
          <div>
            {version?.label || (version ? "V" + ref(version) : "No setup")}
            <small>{run.trackCondition ?? session.trackCondition}</small>
          </div>
          <span className={run.state}>{run.state}</span>
          {!!pending.length && <em>{pending.length} pending</em>}
        </summary>

        <section>
          {write && <button onClick={() => edit(true)}>Edit stint</button>}{" "}
          <Remove desk={desk} row={run} kind="stint" />
          {editing && (
            <PlanForm
              desk={desk}
              event={event}
              session={session}
              kind="stint"
              row={run}
              close={() => edit(false)}
            />
          )}
          {car && <Setups desk={desk} key={car.id} car={car} stint={run} />}
          <div className="grid">
            <Notes desk={desk} kind="stint" row={run} zone={zone} />
            <Checks desk={desk} row={run} zone={zone} stint />
          </div>
        </section>
      </details>
      {desk.edit && state.review && car && run.state !== "cancelled" && (
        <StintData desk={desk} d={state.review} run={run} zone={zone} />
      )}
    </div>
  );
}
function Session({ desk, event, row }: { desk: Desk; event: Row; row: Row }) {
  const [mode, set] = useState("");
  const editingSession = mode === "session" || mode === "brief";
  const hasBrief = row.plans || row.goals;
  const runs = live(desk.state.stints)
    .filter((s) => s.sessionId === row.id)
    .sort(byOrder);
  return (
    <article>
      <div className="bar">
        <div>
          <small>
            {row.kind} · {row.venueDay} {row.trackCondition}
          </small>
          <h2>
            <Flag />
            {row.name}
          </h2>
        </div>
        <div className="actions">
          {desk.edit && (
            <button onClick={() => set("session")}>Edit session</button>
          )}
          {desk.edit && (
            <button className="primary" onClick={() => set("stint")}>
              <Plus /> Add stint
            </button>
          )}
        </div>
      </div>
      <p>
        {when(row.plannedStart, event.timeZone)}{" "}
        {row.plannedEnd && " – " + when(row.plannedEnd, event.timeZone)}{" "}
        {row.actualStart &&
          " · Actual " +
            when(row.actualStart, event.timeZone) +
            " – " +
            when(row.actualEnd, event.timeZone)}
      </p>
      {mode && (
        <PlanForm
          key={mode}
          desk={desk}
          kind={editingSession ? "session" : "stint"}
          focusPlans={mode === "brief"}
          row={editingSession ? row : undefined}
          close={() => set("")}
          event={event}
          session={row}
        />
      )}
      {!editingSession && ((!mode && desk.edit) || hasBrief) && (
        <section className="session-brief">
          <div className="bar">
            <h3>Plans and goals</h3>
            {!mode && desk.edit && (
              <button
                aria-label={
                  hasBrief ? "Edit plans and goals" : "Add plans and goals"
                }
                onClick={() => set("brief")}
              >
                {hasBrief ? "Edit" : "Add"}
              </button>
            )}
          </div>
          {hasBrief && (
            <div className="grid">
              {row.plans && (
                <div>
                  <strong>Plans</strong>
                  <p className="body">{row.plans}</p>
                </div>
              )}
              {row.goals && (
                <div>
                  <strong>Goals</strong>
                  <p className="body">{row.goals}</p>
                </div>
              )}
            </div>
          )}
        </section>
      )}
      {runs.map((run) => (
        <Run desk={desk} key={run.id} event={event} session={row} run={run} />
      ))}
      {!runs.length && <p>No stints planned.</p>}
      <details>
        <summary>Session notes and conditions</summary>
        <div className="grid">
          <Notes desk={desk} kind="session" row={row} zone={event.timeZone} />
          <Checks desk={desk} row={row} zone={event.timeZone} />
        </div>
      </details>
      {editingSession && <Remove desk={desk} kind="session" row={row} />}
    </article>
  );
}
export function Events({ desk }: { desk: Desk }) {
  const events = live(desk.state.events).sort((a, b) =>
    b.startsOn.localeCompare(a.startsOn),
  );
  const [id, select] = useState(
    () => localStorage.getItem("inferno.race.event") ?? events[0]?.id,
  );
  const [mode, set] = useState("");
  const event = find(events, id);
  const sessions = live(desk.state.sessions)
    .filter((s) => s.eventId === id)
    .sort(byOrder);
  return (
    <>
      <div className="bar">
        <label className="pick">
          <CalendarDays />
          <select
            aria-label="Event"
            value={id ?? ""}
            onChange={(e) => {
              select(e.target.value);
              localStorage.setItem("inferno.race.event", e.target.value);
              set("");
            }}
          >
            <option value="">Choose event</option>
            {options(events)}
          </select>
        </label>
        {desk.edit && (
          <button className="primary" onClick={() => set("new")}>
            <Plus /> New event
          </button>
        )}
      </div>
      {mode === "new" && (
        <PlanForm
          desk={desk}
          kind="event"
          close={() => {
            select(localStorage.getItem("inferno.race.event") ?? id);
            set("");
          }}
        />
      )}
      {!event && !mode && (
        <article>
          <h2>{events.length ? "Choose an event" : "No events yet"}</h2>
          <p>
            {desk.edit
              ? "Create an event to start planning sessions and stints."
              : "Your available sessions will appear here."}
          </p>
        </article>
      )}
      {event && (
        <div key={event.id}>
          <div className="event">
            <small>
              {event.kind} · {event.timeZone}
            </small>
            <h2>{event.name}</h2>
            <p>
              {event.venue && event.venue + " · "}
              {event.startsOn}{" "}
              {event.endsOn !== event.startsOn && " – " + event.endsOn}
            </p>
            <div className="actions">
              {desk.edit && (
                <>
                  <button onClick={() => set("session")}>
                    <Plus /> Add session
                  </button>
                  <button onClick={() => set("edit")}>Edit event</button>
                </>
              )}
              {mode === "edit" && (
                <Remove desk={desk} kind="event" row={event} />
              )}
            </div>
          </div>
          {mode === "edit" && (
            <PlanForm
              desk={desk}
              kind="event"
              row={event}
              close={() => set("")}
            />
          )}
          {mode === "session" && (
            <PlanForm
              desk={desk}
              kind="session"
              event={event}
              close={() => set("")}
            />
          )}
          {sessions.map((s) => (
            <Session key={s.id} desk={desk} row={s} event={event} />
          ))}
          <details>
            <summary>Event notes</summary>
            <Notes desk={desk} kind="event" row={event} zone={event.timeZone} />
          </details>
        </div>
      )}
    </>
  );
}
