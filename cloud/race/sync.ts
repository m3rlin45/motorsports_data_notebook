import { project } from "./projection";
import { useEffect, useSyncExternalStore } from "react";

declare function post(
  path: string,
  data: unknown,
  mark: string,
  signal?: AbortSignal,
): Promise<{ status: number; body: any }>;
declare function keptMark(): string | null;
declare function watchMark(get: () => string | null, clear: () => void): void;

export type Row = { id: string; rowVersion: number; [key: string]: any };
export type Snapshot = {
  review: import("./recordings").Evidence | null;
  teamId: string;
  teamName: string;
  personId: string;
  membershipId: string;
  role: string;
  scoped: boolean;
  admin: boolean;
  canEdit: boolean;
  cars: Row[];
  people: Row[];
  members: Row[];
  scopes: Row[];
  events: Row[];
  sessions: Row[];
  stints: Row[];
  templates: Row[];
  fields: Row[];
  versions: Row[];
  values: Row[];
  notes: Row[];
  measurementTemplates: Row[];
  measurementFields: Row[];
  groups: Row[];
  measurements: Row[];
};
export type Operation = {
  kind: string;
  data: Record<string, any>;
  id: string;
  operationId: string;
  expectedVersion: number;
  teamId: string;
  membershipId: string;
  personId: string;
  clientAt: string;
};
export type Entry = { op: Operation; error?: string; read?: boolean };
export type Desk = {
  state: Snapshot;
  queue: Entry[];
  save: typeof save;
  refresh: typeof refresh;
  admin: boolean;
  edit: boolean;
  online: boolean;
  write: boolean;
  notify: typeof notify;
};
const mark = keptMark();
const prefix = "inferno.race.";
const cache = prefix + "snapshot";
const owner = (s: Pick<Snapshot, "teamId" | "personId" | "membershipId">) =>
  [s.teamId, s.membershipId, s.personId].join(".");
function readLocal(key: string) {
  try {
    return JSON.parse(localStorage.getItem(key) ?? "null");
  } catch {
    return null;
  }
}
const accessKey = prefix + "access";
const generation = () => localStorage.getItem(accessKey);
const opening = mark && generation();
const active = () => mark && mark === keptMark() && opening === generation();
const keyFor = (op: Operation) => prefix + "op." + op.operationId;
const readKey = (op: Operation) =>
  prefix + "read." + owner(op) + "." + op.operationId;
const pending = () =>
  Object.keys(localStorage)
    .filter((k) => k.startsWith(prefix + "op."))
    .map((k) => readLocal(k) as Entry)
    .filter(Boolean)
    .map((entry) => ({
      ...entry,
      read: !!entry.error && localStorage.getItem(readKey(entry.op)) === "1",
    }))
    .sort((a, b) => a.op.clientAt.localeCompare(b.op.clientAt));
const stored = readLocal(cache);
let baseline: Snapshot | null =
  active() && stored?.mark === mark ? stored.state : null;
let view: {
  state: Snapshot | null;
  queue: Entry[];
  status: string;
  message: string;
} = {
  state: baseline,
  queue: [],
  status: "Connecting",
  message: "",
};
const listeners = new Set<() => void>();
function publish(update: Partial<typeof view>) {
  view = { ...view, ...update };
  listeners.forEach((fn) => fn());
}
export function notify(message: string) {
  publish({ message });
}
function current() {
  if (!view.state || !active()) throw Error("Sign in again to continue.");
  return view.state;
}
export function draftKey(car: string) {
  return prefix + "draft." + owner(current()) + "." + car;
}
export function draft(car: string) {
  return readLocal(draftKey(car));
}
export function keepDraft(car: string, value: unknown) {
  try {
    if (value) localStorage.setItem(draftKey(car), JSON.stringify(value));
    else localStorage.removeItem(draftKey(car));
    return true;
  } catch {
    notify("Draft not saved. Check device storage.");
    return false;
  }
}
function reviewQueue() {
  if (!active() || !baseline) return;
  const queue = pending().filter((e) => owner(e.op) === owner(baseline!));
  publish({ queue, state: project(baseline, queue) });
  if (view.message === "Needs your input" && !queue.some((e) => e.error))
    notify("");
}
// Fence late replies and other open tabs even when the session cookie
// expires without a new sign-in mark.
window.addEventListener("storage", (e) => {
  if (e.key?.startsWith(prefix + "op.") || e.key?.startsWith(prefix + "read."))
    reviewQueue();
  if (mark && e.key === accessKey && opening !== generation()) clearRead(false);
});
function clearRead(revoke = true) {
  baseline = null;
  if (revoke) {
    localStorage.removeItem(cache);
    localStorage.setItem(accessKey, crypto.randomUUID());
  }
  window.dispatchEvent(new Event("access-ended"));
  publish({
    state: null,
    queue: [],
    status:
      "Sign in again to verify access. Pending work stays on this device.",
  });
}
watchMark(
  () => mark,
  () => publish({ state: null, queue: [], message: "" }),
);
window.addEventListener("pagehide", () => publish({ state: null, queue: [] }));
window.addEventListener("pageshow", (e) => {
  if (e.persisted) location.reload();
});

export function save(
  kind: string,
  data: Record<string, any>,
  row?: Partial<Row>,
  replace?: Entry,
) {
  const { teamId, membershipId, personId } = current();
  const op: Operation = {
    kind,
    data,
    id: row?.id ?? crypto.randomUUID(),
    expectedVersion: row?.rowVersion ?? 0,
    teamId,
    membershipId,
    personId,
    operationId: crypto.randomUUID(),
    clientAt: new Date(
      Math.max(
        Date.now(),
        ...view.queue.map((e) => Date.parse(e.op.clientAt) + 1),
      ),
    ).toISOString(),
  };
  try {
    localStorage.setItem(keyFor(op), JSON.stringify({ op }));
  } catch {
    notify("Not saved. Free device storage and try again.");
    return null;
  }
  if (replace) {
    localStorage.removeItem(keyFor(replace.op));
    localStorage.removeItem(readKey(replace.op));
  }
  reviewQueue();
  notify("");
  void refresh();
  return op.id;
}
export function markRead(entries: Entry[]) {
  if (!active() || !baseline) return;
  for (const { op } of entries) {
    const entry: Entry = readLocal(keyFor(op));
    if (entry?.error && owner(entry.op) === owner(baseline)) {
      try {
        localStorage.setItem(readKey(op), "1");
      } catch {
        notify("Free device storage to remember read notifications.");
      }
    }
  }
  reviewQueue();
}
export function discard(e: Entry) {
  if (active() && e.error) {
    localStorage.removeItem(keyFor(e.op));
    localStorage.removeItem(readKey(e.op));
    reviewQueue();
  }
}
export async function lapQuery(
  data: unknown,
  signal: AbortSignal,
): Promise<string | null> {
  return request("telemetry", data, signal);
}
async function request(route: string, data: unknown, signal?: AbortSignal) {
  if (!active()) throw Error();
  const result = await post(
    route === "telemetry" ? "/api/telemetry" : "/api/race/" + route,
    data,
    mark!,
    signal ?? AbortSignal.timeout(30000),
  );
  if (!active() || signal?.aborted) throw Error();

  if (route === "telemetry" && result.status === 404) return null;
  if (result.status === 401 || result.status === 403) {
    clearRead();
    throw Error();
  }
  if (result.status !== 200) throw Error();
  return result.body;
}
// Keep only the membership that opted in, never an endpoint or key in
// the outbox, cached snapshot or operation identity. Recheck before send.
const pushOwner = prefix + "alerts";
export function activeAlerts() {
  return !!(
    active() &&
    baseline &&
    localStorage.getItem(pushOwner) === owner(baseline)
  );
}
export async function requestAlerts() {
  const member = owner(current());
  if ((await Notification.requestPermission()) !== "granted") throw Error();
  const { publicKey } = await request("push-key", {});
  if (!publicKey || owner(current()) !== member) throw Error();
  const key = Uint8Array.from(
    atob(publicKey.replaceAll("-", "+").replaceAll("_", "/") + "="),
    (c) => c.charCodeAt(0),
  );
  const reg = await navigator.serviceWorker.getRegistration("/race/");
  if (!reg?.active || owner(current()) !== member) throw Error();
  await reg.pushManager.subscribe({
    userVisibleOnly: true,
    applicationServerKey: key,
  });
  if (owner(current()) !== member) throw Error();
  localStorage.setItem(pushOwner, member);
}
export async function stopAlerts() {
  if (!activeAlerts()) throw Error();
  localStorage.removeItem(pushOwner);
  const reg = await navigator.serviceWorker?.getRegistration("/race/");
  await (await reg?.pushManager?.getSubscription())?.unsubscribe();
}
async function withAlerts(op: Operation) {
  try {
    if (activeAlerts() && Notification.permission === "granted") {
      const subscription = await Promise.race([
        navigator.serviceWorker
          .getRegistration("/race/")
          .then((reg) => reg?.pushManager?.getSubscription()),
        new Promise<null>((resolve) => setTimeout(() => resolve(null), 400)),
      ]);
      if (subscription && activeAlerts() && owner(op) === owner(current()))
        return { ...op, alertEndpoint: subscription.endpoint };
    }
  } catch {}
  return op;
}

async function read() {
  const state: Snapshot = await request("read", {});
  if (!active()) throw Error();
  const previous = readLocal(cache)?.state;
  if (
    previous &&
    (owner(previous) !== owner(state) ||
      previous.role !== state.role ||
      previous.scoped !== state.scoped)
  ) {
    publish({
      state: null,
      queue: [],
      message: "Access changed. Check any pending entries.",
    });
  }
  for (const key of Object.keys(localStorage)) {
    if (
      !key.startsWith(prefix + "draft." + owner(state) + ".") ||
      key.includes(".unit.")
    )
      continue;
    const d = readLocal(key);
    if (key.includes(".note.")) {
      if (
        !d ||
        !(state[d.collection as "cars"] ?? []).some(
          (r) => r.id === d.subject && !r.deletedAt,
        )
      )
        localStorage.removeItem(key);
      continue;
    }
    if (
      !d ||
      !state.canEdit ||
      (!state.cars.some((c) => c.id === d.carId) &&
        !pending().some(
          (e) =>
            e.op.kind === "car" &&
            e.op.id === d.carId &&
            owner(e.op) === owner(state),
        ))
    )
      localStorage.removeItem(key);
  }
  baseline = state;
  reviewQueue();
  publish({ status: "Online" });
  try {
    localStorage.setItem(cache, JSON.stringify({ state, mark }));
  } catch {
    localStorage.removeItem(cache);
    notify("Not available after offline restart. Check device storage.");
  }
}
async function sync() {
  if (!mark) {
    publish({ status: "Sign in to open Inferno Racing." });
    return;
  }
  try {
    await read();
    for (const entry of pending()) {
      const { op, error } = entry;
      if (
        error ||
        owner(op) !== owner(current()) ||
        !localStorage.getItem(keyFor(op))
      )
        continue;
      const result = await request("write", await withAlerts(op));
      if (result.status === "stored") {
        localStorage.removeItem(keyFor(op));
      } else if (["denied", "invalid", "conflict"].includes(result.status)) {
        if (result.status === "denied") op.data = {};
        localStorage.setItem(
          keyFor(op),
          JSON.stringify({ op, error: result.status }),
        );
        reviewQueue();
        notify("Needs your input");
      } else throw Error();
      await read();
    }
    // Only a current, unscoped planner can reconcile imported evidence.
    // A failed automatic write is recomputed from the next authoritative
    // snapshot. It never leaves a stale command in the offline queue.
    const evidence = current().review;
    if (!pending().length && evidence?.nextDetection) {
      const { teamId, membershipId, personId } = current();
      const result = await request("write", {
        teamId,
        membershipId,
        personId,
        operationId: crypto.randomUUID(),
        kind: "review.detect",
        id: evidence.nextDetection,
        expectedVersion: 0,
        data: { digest: evidence.digest },
      });
      if (result.status === "stored" || result.status === "conflict")
        await read();
    }
  } catch {
    if (active() && view.state && !view.status.includes("expired"))
      publish({
        status: navigator.onLine ? "Sync unavailable · Retry" : "Offline",
      });
    else if (active() && view.status === "Connecting")
      publish({ status: "Open online first to prepare offline access." });
  }
}
let running = false;
let requested = false;
export async function refresh() {
  requested = true;
  if (running) return;
  running = true;
  try {
    do {
      requested = false;
      if (navigator.locks) await navigator.locks.request("inferno.race", sync);
      else await sync();
    } while (requested);
  } finally {
    running = false;
  }
}
export function useRace() {
  const snapshot = useSyncExternalStore(
    (fn) => {
      listeners.add(fn);
      return () => listeners.delete(fn);
    },
    () => view,
  );
  useEffect(() => {
    reviewQueue();
    refresh();
    const timer = setInterval(() => {
      if (!document.hidden) refresh();
    }, 30000);
    window.addEventListener("online", refresh);
    window.addEventListener("focus", refresh);
    return () => {
      clearInterval(timer);
      window.removeEventListener("online", refresh);
      window.removeEventListener("focus", refresh);
    };
  }, []);
  return snapshot;
}
