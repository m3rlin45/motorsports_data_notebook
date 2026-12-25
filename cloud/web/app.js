// The app's page (#434 B2, as amended by #433 ruling 83). Signed out, it offers "Sign in", which
// makes a PKCE verifier and a state, keeps them in this site's session storage and sends the
// browser to the sign-in host; /signed-in finishes it. Signed in, it shows the team, the person
// and the role. The Team section offers "Manage membership" to eligible roles.
// Loaded after session.js.
//
// The page keeps the mark it loaded with and sends that one, and reloads when the kept mark is no
// longer it (watchMark): what another tab did to the session is shown by loading it afresh.
//
// Where the service has no API (production until its switch) the home page shows only the brand.
"use strict";

const roles = {
  owner: "the owner",
  admin: "an admin",
  engineer: "an engineer",
  driver: "a driver",
  viewer: "a viewer",
};

const messages = {
  noCrypto:
    "Open the app over HTTPS in a browser that supports passkeys.",
  noStorage:
    "Allow this site to store data in your browser, then try signing in again.",
  unavailable: "The service is temporarily unavailable. Try again in a minute.",
  notSignedOut: "We couldn't sign you out. Try again in a minute.",
};

const views = ["signed-out", "signed-in", "retry"];

let mark = keptMark();
let teamFiles = null;
let restoreFiles = window.location.hash === "#team/restore-files";
let fileAccess = null;

let signInHost = null;

// Ordinary navigation can request an allowlisted page after sign-in. No secret is in this hint.
const requested = new URLSearchParams(window.location.hash.slice(1));
const signInAgain = viewDestination(requested.get("sign-in"));
let destination = signInAgain ?? viewDestination(requested.get("open"));
if (requested.has("sign-in") || requested.has("open")) {
  window.history.replaceState(null, "", "/");
}

// The roles the sign-in host's Team page opens for (#433, rulings 89 and 93).
const opensMembers = ["owner", "admin", "engineer"];

function only(id) {
  document.body.classList.toggle("public-home", id !== "signed-in");
  show("landing", id !== "signed-in");
  for (const each of views) {
    show(each, each === id);
  }
  if (id !== "signed-in") {
    fileAccess = null;
    window.closeHome?.();
    clearUploadSession();
    clearTeamFiles();
  }
  problem(null);
}

function wentWrong() {
  only("retry");
  problem(messages.unavailable);
}

function start() {
  only("opening");
  (mark === null || signInAgain !== null ? signedOut() : read()).catch(wentWrong);
}

async function send(path) {
  if (markMoved(mark)) {
    reload();
    return null;
  }
  return post(path, {}, mark);
}

function forgetThisMark() {
  if (!forgetMarkIf(mark)) {
    reload();
    return false;
  }
  mark = null;
  return true;
}

async function read() {
  let answer;
  try {
    answer = await send("/api/session/read");
  } catch (error) {
    if (location.pathname !== "/race/desk" || mark === null) throw error;
    only("signed-in");
    window.openHome?.();
    window.addEventListener("online", () => read().catch(wentWrong), { once: true });
    return;
  }
  if (answer === null) {
    return undefined;
  }
  if (answer.status === 401) {
    only("opening");
    return forgetThisMark() ? signedOut() : undefined;
  }
  if (answer.status === 404) {
    return only("closed");
  }
  if (answer.status !== 200) {
    return wentWrong();
  }
  const { team, person, role } = answer.body;
  document.getElementById("signed-in").dataset.team = team.name;
  document.getElementById("person").textContent = person.name;
  document.getElementById("role").textContent = roles[role] ?? role;
  document.getElementById("sign-out").disabled = false;
  show("members", opensMembers.includes(role));
  only("signed-in");
  fileAccess = answer.body;
  openFiles();
  window.openHome?.();
  const open = destination;
  destination = null;
  if (open === "account" || open === "login-history" || (open === "team" && opensMembers.includes(role))) {
    await openSignInPage(open);
  }
}

function openFiles() {
  const { role, team, uploadsEnabled, filesEnabled } = fileAccess;
  clearTeamFiles();
  if (restoreFiles) {
    show("uploads", false);
    if (filesEnabled === true && opensMembers.includes(role)) {
      openTeamFiles(mark, role, true);
    } else {
      problem("You do not have permission to restore files in this team.");
    }
  } else {
    if (uploadsEnabled === true) {
      if (uploadSession) show("uploads", true);
      else openUploads(mark, team.name);
    }
    if (filesEnabled === true) openTeamFiles(mark, role);
  }
}

function clearTeamFiles() {
  teamFiles?.request?.abort();
  teamFiles = null;
  document.getElementById("file-list").replaceChildren();
  fileListStatus(null);
  show("file-list-more", false);
  show("file-list-retry", false);
  show("file-action-status", false);
  show("restore-files", false);
  show("team-files", false);
}

function openTeamFiles(mark, role, deleted = false) {
  clearTeamFiles();
  if (markMoved(mark)) {
    reload();
  } else if (mark !== null) {
    teamFiles = { mark, role, deleted, next: null, request: null };
    document.getElementById("team-files-heading").textContent = deleted ? "Restore files" : "Team files";
    show("restore-files", !deleted && opensMembers.includes(role));
    show("team-files", true);
    refreshTeamFiles(mark);
  }
}

function teamFilesCurrent(session) {
  if (teamFiles !== session) {
    return false;
  }
  if (markMoved(session.mark)) {
    clearTeamFiles();
    reload();
    return false;
  }
  return true;
}

function refreshTeamFiles(mark) {
  if (teamFiles !== null && teamFiles.mark === mark) {
    loadTeamFiles(teamFiles, null);
  }
}

function fileListStatus(text) {
  document.getElementById("file-list-status").textContent = text;
  show("file-list-status", text !== null);
}

// Refresh starts at the latest reservation. If another load is in flight its response may no
// longer be current, even if the browser received it before the cancellation arrived.
async function loadTeamFiles(session, before) {
  if (!teamFilesCurrent(session)) {
    return;
  }
  session.request?.abort();
  const request = new AbortController();
  session.request = request;
  const list = document.getElementById("file-list");
  if (before === null) {
    list.replaceChildren();
    session.next = null;
  }
  fileListStatus(before === null ? (session.deleted ? "Loading deleted files…" : "Loading team files…") : "Loading more files…");
  show("file-list-more", false);
  show("file-list-retry", false);
  try {
    const body = session.deleted ? { before, deleted: true } : { before };
    const answer = await post("/api/files/list", body, session.mark, request.signal);
    if (session.request !== request || !teamFilesCurrent(session)) {
      return;
    }
    if (answer.status === 401) {
      clearTeamFiles();
      reload();
      return;
    }
    if (answer.status === 403) {
      list.replaceChildren();
      session.next = null;
      fileListStatus(session.deleted ? "You no longer have permission to restore files." : "You no longer have permission to view team files.");
      show("file-list-retry", true);
      return;
    }
    if (answer.status !== 200 || !validFilePage(answer.body, session.deleted)) {
      throw new Error("Invalid file list response");
    }
    const { files, next } = answer.body;
    list.append(...files.map((file) => fileListRow(file, session)));
    session.next = next;
    fileListStatus(before === null && files.length === 0 ? (session.deleted ? "No files to restore." : "No files have been uploaded yet.") : null);
    show("file-list-more", next !== null);
  } catch {
    if (session.request === request && teamFilesCurrent(session)) {
      fileListStatus(before === null ? "Couldn't load team files. Try again." : "Couldn't load more files. Try again.");
      show("file-list-retry", true);
    }
  } finally {
    if (session.request === request) {
      session.request = null;
    }
  }
}

function validFilePage(page, deleted) {
  const date = (text) => typeof text === "string" && Number.isFinite(Date.parse(text));
  return Array.isArray(page?.files) && (page.next === null || validUploadId(page.next)) &&
    page.files.every((file) => validUploadId(file?.id) && typeof file.name === "string" &&
      Number.isSafeInteger(file.size) && file.size >= 0 && typeof file.uploader === "string" &&
      (deleted ? file.status === "deleted" && date(file.deletedAt) : file.status === "stored" || file.status === "uploading") && date(file.createdAt) &&
      (file.storedAt === null || date(file.storedAt)));
}

function fileSize(size) {
  if (size >= 1024 * 1024) {
    return `${(size / (1024 * 1024)).toLocaleString(undefined, { maximumFractionDigits: 1 })} MiB`;
  }
  if (size >= 1024) {
    return `${(size / 1024).toLocaleString(undefined, { maximumFractionDigits: 1 })} KiB`;
  }
  return `${size} B`;
}

function fileTimestamp(label, date) {
  const line = document.createElement("p");
  line.textContent = `${label} `;
  const time = document.createElement("time");
  time.setAttribute("datetime", date);
  time.textContent = new Date(date).toLocaleString(undefined, {
    year: "numeric", month: "short", day: "numeric", hour: "numeric", minute: "2-digit", timeZoneName: "short",
  });
  line.append(time);
  return line;
}

function fileListRow(file, session) {
  const item = document.createElement("li");
  const title = document.createElement("div");
  title.className = "file-list-title";
  const name = document.createElement("strong");
  name.textContent = file.name;
  const status = document.createElement("span");
  const problem = { rejected: "Not a readable log", failed: "Import failed" }[file.import];
  const stored = problem ?? { parsing: "Importing", parsed: "Importing", loaded: "Imported" }[file.import] ?? "Stored";
  status.className = file.status === "stored" && !problem ? "file-status stored" : "file-status";
  status.textContent = { stored, uploading: "Uploading", deleted: "Deleted" }[file.status];
  title.append(name, status);
  const details = document.createElement("p");
  details.textContent = `${fileSize(file.size)} · Uploader: ${file.uploader}`;
  item.append(title, details, fileTimestamp("Upload started", file.createdAt));
  if (file.storedAt !== null) {
    item.append(fileTimestamp("Stored", file.storedAt));
  }
  const say = (text) => {
    const line = document.createElement("p");
    line.textContent = text;
    item.append(line);
  };
  if (file.status === "stored" && file.import === "rejected") {
    say(`${refusal(file.reason)} The file itself is removed a day after it was refused.`);
  }
  if (file.status === "stored" && file.import === "failed") {
    say("Something went wrong on our side. The file is safe and can be imported again.");
  }
  if (file.status === "stored" && file.import === "loaded" && Number.isFinite(file.durationMs)) {
    const minutes = Math.max(1, Math.round(file.durationMs / 60000));
    say([`${minutes} min`, file.venue, file.vehicle].filter(Boolean).join(" · "));
    if (typeof file.recordedAt === "string") {
      item.append(fileTimestamp("Recorded", file.recordedAt));
    }
  }
  if (file.status === "deleted") {
    item.append(fileTimestamp("Restore before", new Date(Date.parse(file.deletedAt) + 14 * 86400000).toISOString()));
  }
  if (opensMembers.includes(session.role) && file.status !== "uploading") {
    const actions = document.createElement("div");
    actions.className = "file-actions";
    if (file.status === "stored" && file.import === "failed") {
      actions.append(fileAction("retry", file, session));
    }
    actions.append(fileAction(file.status === "deleted" ? "restore" : "delete", file, session));
    if (file.status === "deleted" && (session.role === "owner" || session.role === "admin")) {
      actions.append(fileAction("purge", file, session));
    }
    item.append(actions);
  }
  return item;
}

function fileAction(action, file, session) {
  const button = document.createElement("button");
  button.type = "button";
  button.textContent = { delete: "Delete", restore: "Restore", purge: "Purge", retry: "Import again" }[action];
  button.setAttribute("aria-label", `${button.textContent} ${file.name}`);
  button.addEventListener("click", async () => {
    if (!teamFilesCurrent(session) || button.disabled) return;
    if (action === "purge" && !window.confirm(`Permanently remove ${file.name}? This ends the 14-day restore period.`)) return;
    button.disabled = true;
    const status = document.getElementById("file-action-status");
    show("file-action-status", true);
    status.textContent = "Updating file…";
    try {
      const answer = await post(`/api/files/${action}`, { id: file.id }, session.mark);
      if (!teamFilesCurrent(session)) return;
      if (answer.status === 401) {
        clearTeamFiles();
        reload();
        return;
      }
      status.textContent = answer.status === 200
        ? { delete: "File deleted. Restore it within 14 days from Files.", restore: "File restored.", purge: "File purged. Storage quota released.", retry: "The file is being imported again." }[action]
        : answer.status === 403 ? "You no longer have permission to change this file." : "Couldn't change this file. Refresh and try again.";
      refreshTeamFiles(session.mark);
    } catch {
      if (teamFilesCurrent(session)) {
        status.textContent = "Couldn't change this file. Refresh and try again.";
        refreshTeamFiles(session.mark);
      }
    } finally {
      button.disabled = false;
    }
  });
  return button;
}

// The signed-out view: "Sign in" where the service names a sign-in host and this browser can sign
// in; where the service has no API, only the public home page.
async function signedOut() {
  const answer = await post("/api/sign-in-host", {});
  if (answer.status === 404) {
    return only("closed");
  }
  if (answer.status !== 200) {
    return wentWrong();
  }
  const host = originOf(answer.body.signInHost);
  if (host === null) {
    return wentWrong();
  }
  if ((destination === "account" || destination === "login-history") && signInAgain === null) {
    // A direct Account or Login history visit asked for a live session. An account without a team
    // can still verify a passkey on the page itself.
    window.location.replace(`${host}/${destination}#standalone`);
    return undefined;
  }
  const unable = cannotSignIn();
  if (unable !== null) {
    only(null);
    return problem(messages[unable]);
  }
  signInHost = host;
  document.getElementById("recover").href = host + "/recover";
  return only("signed-out");
}

async function signIn() {
  problem(null);
  const started = await startSignIn(restoreFiles ? "restore-files" : destination);
  if (started === null) {
    return problem(messages.noStorage);
  }
  const fragment = new URLSearchParams(started);
  window.location.assign(signInHost + "/#" + fragment.toString());
  return undefined;
}

async function signOut() {
  const button = document.getElementById("sign-out");
  button.disabled = true;
  problem(null);
  let ended = mark === null;
  if (!ended) {
    try {
      const answer = await send("/api/session/end");
      if (answer === null) {
        return;
      }
      ended = answer.status === 200 || answer.status === 401;
    } catch {
      ended = false;
    }
  }
  if (!ended) {
    problem(messages.notSignedOut);
    button.disabled = false;
    return;
  }
  if (!forgetThisMark()) {
    return;
  }
  for (const key of Object.keys(localStorage)) {
    if (key.startsWith("inferno.race.draft.") || key === "inferno.race.event") localStorage.removeItem(key);
  }
  for (const id of ["person", "role"]) {
    document.getElementById(id).textContent = "";
  }
  delete document.getElementById("signed-in").dataset.team;
  show("members", false);
  only("opening");
  signedOut().catch(wentWrong);
}

// Share only the browser's half of the view proof. The sign-in host removes it from the URL.
async function openSignInPage(page) {
  problem(null);
  const current = mark;
  if (current === null || markMoved(current)) {
    reload();
    return;
  }
  const answer = await post("/api/sign-in-host", {});
  const host = answer.status === 200 ? originOf(answer.body.signInHost) : null;
  if (host === null) {
    problem(messages.unavailable);
    return;
  }
  const fragment = new URLSearchParams({ binding: await viewBrowserBinding(current) });
  if (mark !== current || markMoved(current)) {
    reload();
    return;
  }
  window.location.assign(`${host}/${page}#${fragment}`);
}

document.getElementById("sign-in").addEventListener("click", () => {
  signIn().catch(wentWrong);
});
document.getElementById("account").addEventListener("click", () => {
  openSignInPage("account").catch(() => problem(messages.unavailable));
});
document.getElementById("members").addEventListener("click", () => {
  openSignInPage("team").catch(() => problem(messages.unavailable));
});
document.getElementById("sign-out").addEventListener("click", signOut);
document.getElementById("retry").addEventListener("click", reload);
document.getElementById("file-list-more").addEventListener("click", () => {
  if (teamFiles !== null && teamFiles.request === null && teamFiles.next !== null) {
    loadTeamFiles(teamFiles, teamFiles.next);
  }
});
document.getElementById("file-list-retry").addEventListener("click", () => {
  if (teamFiles !== null && teamFiles.request === null) {
    loadTeamFiles(teamFiles, teamFiles.next);
  }
});
window.addEventListener("access-ended", () => {
  only("retry");
  problem("Sign in again to verify access. Pending work stays on this device.");
});
watchMark(() => mark, () => {
  clearUploadSession();
  clearTeamFiles();
});
// #uploads is also a section ID. Change routes without fragment scrolling.
function navigateHome(hash) {
  if (location.hash === hash) return;
  history.pushState(null, "", location.pathname + location.search + hash);
  window.dispatchEvent(new HashChangeEvent("hashchange"));
}
window.addEventListener("hashchange", () => {
  const restore = location.hash === "#team/restore-files";
  if (restore !== restoreFiles) {
    restoreFiles = restore;
    problem(null);
    if (fileAccess) openFiles();
  }
});
window.addEventListener("pageshow", (event) => {
  if (event.persisted) {
    refreshTeamFiles(mark);
  }
});
document.addEventListener("visibilitychange", () => {
  if (document.visibilityState === "visible") {
    refreshTeamFiles(mark);
  }
});
start();
