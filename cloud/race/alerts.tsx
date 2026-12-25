import { createPortal } from "react-dom";
import { useState, useRef, useEffect } from "react";
import {
  NotebookPen,
  AlertCircle,
  Bell,
  Settings as Gear,
  X,
  ArrowLeft,
} from "lucide-react";
import {
  activeAlerts,
  requestAlerts,
  stopAlerts,
  markRead,
  type Desk,
} from "./sync";
import { Issue, find, operationName } from "./ui";
import "./alerts.css";

function Settings() {
  const [on, setOn] = useState(activeAlerts);
  const [busy, setBusy] = useState(false);
  const [status, setStatus] = useState("");
  const [online, setOnline] = useState(navigator.onLine);
  useEffect(() => {
    const update = () => setOnline(navigator.onLine);
    window.addEventListener("online", update);
    window.addEventListener("offline", update);
    return () => {
      window.removeEventListener("online", update);
      window.removeEventListener("offline", update);
    };
  }, []);
  async function change() {
    setBusy(true);
    try {
      if (on) {
        await stopAlerts();
        setOn(false);
        setStatus("Alerts off.");
      } else {
        await requestAlerts();
        setOn(true);
        setStatus("Alerts enabled.");
      }
    } catch {
      setOn(activeAlerts());
      setStatus(
        "Alerts unavailable. Check permissions or open the installed app. Pending edits will appear under Unsaved changes.",
      );
    } finally {
      setBusy(false);
    }
  }
  const blocked =
    typeof Notification !== "undefined" && Notification.permission === "denied";
  return (
    <section>
      <p>
        If you and a teammate edit the same entry, you may need to choose which
        version to keep. Get an alert on this device when that happens.
      </p>
      <small>
        The alert leaves out team details. Anyone using this device can see it.
      </small>
      <blockquote>
        <b>Inferno Racing</b>
        <br />
        An unsaved change needs your attention.
      </blockquote>
      {blocked ? (
        <p>
          Notifications are blocked. Allow them in your device settings or check
          Unsaved changes here.
        </p>
      ) : !online && !on ? (
        <p>Reconnect to turn on notifications.</p>
      ) : (
        <small>On iPhone, open Inferno Racing from the Home Screen.</small>
      )}
      {(on || (!blocked && online)) && (
        <button className="primary" disabled={busy} onClick={change}>
          {on ? "Turn off notifications" : "Notify me"}
        </button>
      )}
      <p role="status">{status}</p>
    </section>
  );
}

let persistence: Promise<boolean> | undefined;
export function StorageWarning({ offline }: { offline: boolean }) {
  const [risk, setRisk] = useState(false);
  useEffect(() => {
    persistence ??= (async () =>
      (await navigator.storage?.persisted?.()) ||
      (await navigator.storage?.persist?.()) ||
      false)().catch(() => false);
    persistence.then((ok) => setRisk(!ok));
  }, []);
  return risk ? (
    <p className="storage-risk">
      This device may delete unsent changes if space runs low.{" "}
      {offline
        ? "Reconnect soon to share them."
        : "Check Unsaved changes soon."}
    </p>
  ) : null;
}
export function Alerts({
  desk,
  review,
}: {
  desk: Desk;
  review: (id: string) => void;
}) {
  const panel = useRef<HTMLDialogElement>(null);
  const [view, setView] = useState("list");
  const [onlyUnread, filter] = useState(false);
  const entries = desk.queue.filter((e) => e.error).reverse();
  const unread = entries.filter((e) => !e.read);
  const selected = entries.find((e) => e.op.operationId === view);
  const settings = view === "settings";
  useEffect(() => {
    if (!settings && view !== "list" && !selected) {
      panel.current?.close();
      setView("list");
    }
    if (panel.current?.open) panel.current.querySelector("h2")?.focus();
  }, [view, !!selected]);
  return (
    <>
      <button
        className="bell"
        aria-label={`Notifications, ${unread.length} unread`}
        onClick={() => {
          filter(false);
          setView("list");
          panel.current?.showModal();
        }}
      >
        <Bell />
        {!!unread.length && <em>{unread.length}</em>}
      </button>
      {createPortal(
        <dialog
          className="notifications"
          aria-labelledby="notification-title"
          ref={panel}
          onClick={(event) => {
            const dialog = event.currentTarget;
            if (event.target === dialog) {
              const r = dialog.getBoundingClientRect();
              if (
                event.clientX < r.left ||
                event.clientX > r.right ||
                event.clientY < r.top ||
                event.clientY > r.bottom
              )
                dialog.close();
            }
          }}
        >
          <div className="bar">
            {view !== "list" && (
              <button
                aria-label="Back to notifications"
                onClick={() => setView("list")}
              >
                <ArrowLeft />
              </button>
            )}
            <h2 id="notification-title" tabIndex={-1}>
              {settings
                ? "Notification settings"
                : selected
                  ? "Unsaved changes"
                  : "Notifications"}
            </h2>
            {view === "list" && (
              <button
                aria-label="Notification settings"
                onClick={() => setView("settings")}
              >
                <Gear />
              </button>
            )}
            <button aria-label="Close" onClick={() => panel.current?.close()}>
              <X />
            </button>
          </div>
          {settings ? (
            <Settings />
          ) : selected ? (
            <>
              <p>{reason(selected.error)}</p>
              <Issue key={view} entry={selected} desk={desk} />
            </>
          ) : (
            <>
              <div className="filters">
                <button
                  aria-pressed={!onlyUnread}
                  onClick={() => filter(false)}
                >
                  All
                </button>
                <button aria-pressed={onlyUnread} onClick={() => filter(true)}>
                  Unread
                </button>
                <button
                  disabled={!unread.length}
                  onClick={() => markRead(unread)}
                >
                  Mark all as read
                </button>
              </div>
              {(onlyUnread ? unread : entries).map((entry) => {
                const { op, error } = entry;
                const note =
                  op.kind === "note" &&
                  error === "conflict" &&
                  op.expectedVersion &&
                  find(desk.state.notes, op.id);
                const editorId = note && (note.enteredBy ?? note.authorId);
                const editor =
                  editorId &&
                  editorId !== desk.state.personId &&
                  find(desk.state.people, editorId)?.name;
                const stint = note && find(desk.state.stints, note.stintId);
                const car = stint && find(desk.state.cars, stint.carId);
                return (
                  <button
                    key={op.operationId}
                    className="notice"
                    data-unread={!entry.read}
                    onClick={() => {
                      markRead([entry]);
                      if (note) setView(op.operationId);
                      else {
                        panel.current?.close();
                        review(op.operationId);
                      }
                    }}
                  >
                    <i>{note ? <NotebookPen /> : <AlertCircle />}</i>
                    <b>
                      {!entry.read && <span aria-label="Unread">● </span>}
                      {note
                        ? `${editor ? editor + " also edited" : "Another edit to"} your ${stint ? "S" + stint.ord + " " : ""}note`
                        : operationName(op.kind) +
                          (error === "conflict"
                            ? " conflict"
                            : " needs review")}
                    </b>
                    <small>
                      {new Date(op.clientAt).toLocaleTimeString([], {
                        hour: "2-digit",
                        minute: "2-digit",
                      })}
                    </small>
                    <span>
                      {car && car.name + " · "}
                      {reason(error)}
                    </span>
                    <strong>{note ? "Compare notes" : "Review entry"} →</strong>
                  </button>
                );
              })}
              {!(onlyUnread ? unread : entries).length && (
                <p>
                  {onlyUnread
                    ? "No unread notifications"
                    : "Nothing needs your attention"}
                  <small>
                    {entries.length
                      ? "Open All to review earlier notifications."
                      : "Changes that need a decision will appear here."}
                  </small>
                </p>
              )}
            </>
          )}
        </dialog>,
        document.body,
      )}
    </>
  );
}
function reason(error?: string) {
  if (error === "conflict")
    return "The team record changed. Choose which version to keep.";
  if (error === "denied") return "Access changed. Review the rejected entry.";
  return "The team couldn’t accept this entry. Check your changes.";
}
