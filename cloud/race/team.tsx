import { Alerts } from "./alerts";
import { useState } from "react";
import type { Desk, Row } from "./sync";
import { live, options, Remove } from "./ui";
function Scope({ member, desk }: { member: Row; desk: Desk }) {
  const { state } = desk;
  const [rules, set] = useState(() =>
    state.scopes
      .filter((s) => s.memberId === member.id)
      .map(({ carId, eventId, expiresAt }) => ({ carId, eventId, expiresAt })),
  );
  return (
    <form
      onSubmit={(e) => {
        e.preventDefault();
        if (confirm("Replace access rules for " + member.name + "?"))
          desk.save("scope", { scoped: true, scopes: rules }, member);
      }}
    >
      <p>
        Each rule grants access to matching stints. Empty rules grant no access.
      </p>
      {rules.map((rule, index) => {
        const update = (values: Partial<typeof rule>) =>
          set(rules.map((r, i) => (i === index ? { ...r, ...values } : r)));
        return (
          <div key={index} className="grid">
            <label>
              Car
              <select
                value={rule.carId ?? ""}
                onChange={(e) => update({ carId: e.target.value || null })}
              >
                <option value="">Any</option>
                {options(live(state.cars))}
              </select>
            </label>
            <label>
              Event
              <select
                value={rule.eventId ?? ""}
                onChange={(e) => update({ eventId: e.target.value || null })}
              >
                <option value="">Any</option>
                {options(live(state.events))}
              </select>
            </label>
            <label>
              Expires · device time
              <input
                type="datetime-local"
                value={
                  rule.expiresAt
                    ? new Date(
                        Date.parse(rule.expiresAt) -
                          new Date(rule.expiresAt).getTimezoneOffset() * 60000,
                      )
                        .toISOString()
                        .slice(0, 16)
                    : ""
                }
                onChange={(e) =>
                  update({
                    expiresAt: e.target.value
                      ? new Date(e.target.value).toISOString()
                      : null,
                  })
                }
              />
            </label>
            <button
              type="button"
              onClick={() => set(rules.filter((_, i) => i !== index))}
            >
              Remove
            </button>
          </div>
        );
      })}
      <div className="actions">
        <button
          type="button"
          onClick={() =>
            set([...rules, { carId: null, eventId: null, expiresAt: null }])
          }
        >
          Add rule
        </button>
        <button
          className="primary"
          disabled={rules.some((r) => !r.carId && !r.eventId)}
        >
          Save access
        </button>
      </div>
    </form>
  );
}
export function Team({ desk }: { desk: Desk }) {
  const { state, edit, admin, save } = desk;
  return (
    <>
      <Alerts />
      {desk.write && <a href="/#open=team">Manage team membership ↗</a>}
      {admin && (
        <section>
          <h3>Members</h3>
          {state.members.map((m) => (
            <article key={m.id}>
              <b>{m.name}</b> · {m.role} · {m.scoped ? "Scoped" : "All"}
              {m.scoped && (
                <details>
                  <summary>Edit scopes</summary>
                  <Scope member={m} desk={desk} />
                </details>
              )}
            </article>
          ))}
        </section>
      )}
      <div className="bar">
        <h3>People</h3>
        {edit && (
          <button
            className="primary"
            onClick={() => {
              const name = prompt("Person name")?.trim();
              if (name) save("person", { name });
            }}
          >
            Add person
          </button>
        )}
      </div>
      {live(state.people).map((p) => (
        <div className="row" key={p.id}>
          <strong>{p.name}</strong>
          <small>{p.id.slice(-6)}</small>
          {edit && !state.members.some((m) => m.personId === p.id) && (
            <button
              onClick={() => {
                const name = prompt("Rename person", p.name)?.trim();
                if (name) save("person", { name }, p);
              }}
            >
              Rename
            </button>
          )}
          {admin && state.members.some((m) => m.personId === p.id) ? (
            <small>
              Remove membership on the sign-in site first. Transfer ownership
              before removing the owner.
            </small>
          ) : (
            <Remove desk={desk} kind="person" row={p} />
          )}
        </div>
      ))}
      {admin && (
        <section>
          <h3>Recently deleted</h3>
          <p>
            Restore for 14 days. Permanent deletion removes linked data during
            the hourly sweep. Original logger files may still contain names.
          </p>
          {Object.entries({
            car: state.cars,
            event: state.events,
            session: state.sessions,
            stint: state.stints,
            note: state.notes,
            person: state.people,
          }).map(([type, rows]) =>
            rows
              .filter((r) => r.deletedAt)
              .map((r) => (
                <div className="row" key={r.id}>
                  {type} · {r.name ?? r.body ?? "S" + r.ord}
                  <small>{r.deletedAt}</small>
                  {Date.parse(r.deletedAt) <= Date.now() - 14 * 86400000 ? (
                    <small>Awaiting purge</small>
                  ) : (
                    <>
                      <button onClick={() => save("restore", { type }, r)}>
                        Restore
                      </button>
                      <button
                        className="danger"
                        onClick={() => {
                          const subject =
                            r.name ?? r.body ?? type + " " + r.id.slice(-6);
                          if (
                            confirm(
                              "Permanently delete " +
                                subject +
                                " and its dependent records? This ends the restore window immediately after sync.",
                            )
                          )
                            save("purge", { type }, r);
                        }}
                      >
                        Delete permanently
                      </button>
                    </>
                  )}
                </div>
              )),
          )}
        </section>
      )}
    </>
  );
}
