import { Alerts, StorageWarning } from "./alerts";
import { Recordings } from "./recordings";
import { RadioTower } from "lucide-react";
import { useState } from "react";
import { createRoot } from "react-dom/client";
import {
  CarFront,
  CalendarDays,
  Users,
  ClipboardList,
  CloudOff,
  RefreshCw,
  ArrowLeft,
  SlidersHorizontal,
} from "lucide-react";
import { Events, Cars } from "./planning";
import { Team } from "./team";
import { Templates } from "./sheets";
import { Inbox, name } from "./ui";
import { useRace, save, refresh, notify, type Desk } from "./sync";
import "./style.css";

const pages = [
  { title: "Schedule", Icon: CalendarDays, Page: Events },
  { title: "Cars", Icon: CarFront, Page: Cars },
  { title: "Sheets", Icon: SlidersHorizontal, Page: Templates },
  { title: "Recordings", Icon: RadioTower, Page: Recordings },
  { title: "Team", Icon: Users, Page: Team },
];
function App() {
  const { state, status, message, queue } = useRace();
  const [section, set] = useState("Schedule");
  // Notification links arrive before the first membership-specific queue read.
  const [selected, select] = useState(
    location.hash === "#outbox" ? "push" : "",
  );
  const reviewRequested = !!selected;
  const setReviewing = (open: boolean) => select(open ? "all" : "");
  const reviewing =
    reviewRequested &&
    queue.some(
      (e) =>
        selected === "all" ||
        (selected === "push"
          ? e.error === "conflict"
          : selected === e.op.operationId),
    );
  if (reviewRequested && !reviewing && status !== "Connecting")
    setReviewing(false);
  const { Page, title } = reviewing
    ? { Page: Inbox, title: "Unsaved changes" }
    : pages.find((p) => p.title === section)!;
  const desk =
    state &&
    ({
      state,
      save,
      refresh,
      queue,
      notify,
      edit: state.canEdit && !state.scoped,
      write: state.canEdit,
      admin: state.admin,
    } satisfies Desk | null);
  return (
    <>
      <header>
        <div className="wrap bar">
          <a href="/">
            <ArrowLeft /> Inferno Racing
          </a>
          {desk && queue.length > 0 && (
            <button
              className="unsaved"
              aria-pressed={reviewing}
              onClick={() => setReviewing(!reviewing)}
            >
              <ClipboardList /> Unsaved changes <em>{queue.length}</em>
            </button>
          )}
          {desk && (
            <Alerts key={desk.state.membershipId} desk={desk} review={select} />
          )}
          <button onClick={() => refresh()}>
            {status === "Online" ? <RefreshCw /> : <CloudOff />}
            {desk ? status : "Retry"}
          </button>
        </div>
      </header>
      <main className="wrap">
        {desk ? (
          <div key={desk.state.membershipId}>
            <div className="bar">
              <div>
                <small>{desk.state.teamName} / Race day</small>
                <h1>{title}</h1>
              </div>
              <span>
                {name(desk.state.people, desk.state.personId)} ·{" "}
                {desk.state.role}
              </span>
            </div>
            <nav>
              {pages
                .filter((p) => p.title !== "Recordings" || desk.edit)
                .map(({ title, Icon }) => (
                  <button
                    className={!reviewing && title === section ? "active" : ""}
                    key={title}
                    onClick={() => {
                      setReviewing(false);
                      set(title);
                    }}
                  >
                    <Icon />
                    {title}
                  </button>
                ))}
            </nav>
            {message && (
              <aside role="status">
                <span>{message}</span>
                <button onClick={() => notify("")}>Dismiss</button>
              </aside>
            )}
            {queue.length > 0 && (
              <StorageWarning offline={status === "Offline"} />
            )}
            {reviewing ? (
              <Inbox desk={desk} selected={selected} />
            ) : (
              <Page desk={desk} />
            )}
          </div>
        ) : (
          <article>
            <h1>Race day</h1>
            <p>{status}</p>
            <a href="/">Go to sign-in</a>
          </article>
        )}
      </main>
    </>
  );
}
createRoot(document.getElementById("root")!).render(<App />);
if ("serviceWorker" in navigator)
  navigator.serviceWorker
    .register("/race/worker.js", { scope: "/race/" })
    .catch(() =>
      notify(
        "Open online before leaving for the circuit. Offline restart unavailable.",
      ),
    );
