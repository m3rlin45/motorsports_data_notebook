import { Alerts, StorageWarning } from "./alerts";
import { Recordings } from "./recordings";
import { useState, useEffect } from "react";
import { createRoot } from "react-dom/client";
import {
  CarFront,
  CalendarDays,
  Users,
  ClipboardList,
  CloudOff,
  RefreshCw,
  RadioTower,
  Files,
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
  { title: "Files", Icon: Files, Page: null },
  { title: "Team", Icon: Users, Page: Team },
];
function route(title: string) {
  if (title === "Schedule") return "";
  return title === "Files" ? "#uploads" : "#" + title.toLowerCase();
}
function currentPage() {
  if (location.hash === "#team/restore-files") return "Files";
  return (
    pages.find((page) => route(page.title) === location.hash)?.title ??
    "Schedule"
  );
}
const home = document.getElementById("signed-in")!;
const files = document.getElementById("files")!;
const profile = document.getElementById("profile") as HTMLDetailsElement;
const parking = profile.parentElement!;
const uploads = document.getElementById("uploads")!;
const teamFiles = document.getElementById("team-files")!;
function attachProfile(node: HTMLDivElement | null) {
  (node ?? parking).append(profile);
}
document.addEventListener("click", (event) => {
  if (!profile.contains(event.target as Node)) profile.open = false;
});
document.addEventListener("keydown", (event) => {
  if (profile.open && event.key === "Escape") {
    profile.open = false;
    profile.querySelector("summary")!.focus();
  }
});
function App() {
  const { state, status, message, queue } = useRace();
  const [section, set] = useState(currentPage);
  useEffect(() => {
    function navigate() {
      select(location.hash === "#outbox" ? "push" : "");
      set(currentPage());
      scrollTo(0, 0);
    }
    window.addEventListener("hashchange", navigate);
    return () => window.removeEventListener("hashchange", navigate);
  }, []);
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
  const activeSection =
    section === "Recordings" && state && (!state.canEdit || state.scoped)
      ? "Schedule"
      : section;
  const { Page, title } = reviewing
    ? { Page: Inbox, title: "Unsaved changes" }
    : pages.find((p) => p.title === activeSection)!;
  const desk =
    state &&
    ({
      state,
      save,
      refresh,
      queue,
      notify,
      edit: state.canEdit && !state.scoped,
      online: status === "Online",
      write: state.canEdit,
      admin: state.admin,
    } satisfies Desk | null);
  useEffect(() => {
    files.hidden = title !== "Files";
    if (state && !home.dataset.team) {
      document.getElementById("person")!.textContent = name(
        state.people,
        state.personId,
      );
      document.getElementById("role")!.textContent = state.role;
    }
  }, [state, title]);
  return (
    <>
      <header>
        <div className="wrap bar">
          <div className="brand">
            <img src="/logo.svg" alt="" width="44" /> Inferno Racing
          </div>
          <strong id="team">{state?.teamName ?? home.dataset.team}</strong>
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
          <div ref={attachProfile} />
        </div>
      </header>
      <main className="wrap">
        <div>
          <nav>
            {pages
              .filter((p) => p.title !== "Recordings" || desk?.edit)
              .map(({ title, Icon }) => (
                <button
                  className={
                    !reviewing && title === activeSection ? "active" : ""
                  }
                  aria-current={
                    !reviewing && title === activeSection ? "page" : undefined
                  }
                  key={title}
                  onClick={() => {
                    setReviewing(false);
                    window.navigateHome(route(title));
                  }}
                >
                  <Icon />
                  {title}
                </button>
              ))}
          </nav>
          <h1>{title}</h1>
          {message && (
            <aside role="status">
              <span>{message}</span>
              <button onClick={() => notify("")}>Dismiss</button>
            </aside>
          )}
          {queue.length > 0 && (
            <StorageWarning offline={status === "Offline"} />
          )}
          {!Page ? (
            uploads.hidden && teamFiles.hidden ? (
              <p>
                {home.dataset.team
                  ? "Files are unavailable for this team or role."
                  : "Reconnect to view and upload team files."}
              </p>
            ) : null
          ) : !desk ? (
            <p>{status}</p>
          ) : reviewing ? (
            <Inbox desk={desk} selected={selected} />
          ) : (
            <Page key={desk.state.membershipId} desk={desk} />
          )}
        </div>
      </main>
    </>
  );
}
let root: ReturnType<typeof createRoot> | undefined;
declare global {
  interface Window {
    navigateHome: (hash: string) => void;
    openHome?: () => void;
    closeHome?: () => void;
  }
}
window.closeHome = () => {
  profile.open = false;
  root?.unmount();
  root = undefined;
  files.hidden = true;
};
window.openHome = () => {
  if (root && home.dataset.team) refresh();
  root ??= createRoot(document.getElementById("root")!);
  root.render(<App />);
  if ("serviceWorker" in navigator)
    navigator.serviceWorker
      .register("/race/worker.js", { scope: "/race/" })
      .catch(() =>
        notify(
          "Open online before leaving for the circuit. Offline restart unavailable.",
        ),
      );
};
if (!home.hidden) window.openHome();
