// The app's page (#434 B2, as amended by #433 ruling 83). Signed out, it offers "Sign in", which
// makes a PKCE verifier and a state, keeps them in this site's session storage and sends the
// browser to the sign-in host; /signed-in finishes it. Signed in, it shows the team, the person
// and the role, and offers "Your account", "Sign out", and "Team" to eligible roles.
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
const restoreFiles = window.location.hash === "#team/restore-files";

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
  document.getElementById("home").className = id === "opening" || id === "closed" ? "public-home" : "";
  for (const each of views) {
    show(each, each === id);
  }
  if (id !== "signed-in") {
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
  const answer = await send("/api/session/read");
  if (answer === null) {
    return undefined;
  }
  if (answer.status === 401) {
    return forgetThisMark() ? signedOut() : undefined;
  }
  if (answer.status === 404) {
    return only("closed");
  }
  if (answer.status !== 200) {
    return wentWrong();
  }
  const { team, person, role } = answer.body;
  document.getElementById("team").textContent = team.name;
  document.getElementById("person").textContent = person.name;
  document.getElementById("role").textContent = roles[role] ?? role;
  document.getElementById("sign-out").disabled = false;
  show("members", opensMembers.includes(role));
  only("signed-in");
  document.getElementById("members").textContent = restoreFiles ? "Back to Team" : "Team";
  if (restoreFiles) {
    if (answer.body.filesEnabled === true && opensMembers.includes(role)) {
      openTeamFiles(mark, role, true);
    } else {
      problem("You do not have permission to restore files in this team.");
    }
  } else {
    if (answer.body.uploadsEnabled === true) {
      openUploads(mark, team.name);
    }
    if (answer.body.filesEnabled === true) {
      openTeamFiles(mark, role);
    }
  }
  const open = destination;
  destination = null;
  if (open === "account" || open === "login-history" || (open === "team" && opensMembers.includes(role))) {
    await openSignInPage(open);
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
  show("sent-files", false);
  document.getElementById("sent-files").open = false;
  show("team-files", false);
}

function openTeamFiles(mark, role, deleted = false) {
  clearTeamFiles();
  if (markMoved(mark)) {
    reload();
  } else if (mark !== null) {
    teamFiles = { mark, role, deleted, next: null, request: null };
    document.getElementById("team-files-heading").textContent = deleted ? "Restore files" : "Team files";
    show("team-files", true);
    show("sent-files", !deleted && (role === "owner" || role === "admin"));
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

// The files of one uploader since a time (#1120): counted, confirmed, then deleted like any other.
async function sentFiles(path, body, work) {
  const session = teamFiles;
  if (session === null || !teamFilesCurrent(session)) return;
  const status = document.getElementById("file-action-status");
  const say = (text) => {
    status.textContent = text;
    show("file-action-status", true);
  };
  const button = document.getElementById("sent-delete");
  button.disabled = true;
  try {
    const ask = async (more) => {
      const answer = await post(path, { ...body, ...more }, session.mark);
      if (!teamFilesCurrent(session)) return null;
      if (answer.status === 401) {
        clearTeamFiles();
        reload();
        return null;
      }
      if (answer.status === 200) return answer.body;
      say(answer.status === 403 ? "You no longer have permission to delete these files." : "Couldn't do this. Try again.");
      return null;
    };
    await work(ask, say, session);
  } catch {
    if (teamFilesCurrent(session)) say("Couldn't do this. Try again.");
  } finally {
    button.disabled = false;
  }
}

function listUploaders() {
  const chosen = document.getElementById("sent-uploader");
  chosen.replaceChildren();
  return sentFiles("/api/files/uploaders", {}, async (ask, say) => {
    const answer = await ask();
    if (answer === null) return;
    chosen.replaceChildren(...answer.uploaders.map((uploader) => {
      const option = document.createElement("option");
      option.value = uploader.id;
      option.textContent = `${uploader.name} (${uploader.person}), last sent ${new Date(uploader.last).toLocaleString()}`;
      return option;
    }));
    if (answer.uploaders.length === 0) say("No uploader has sent files.");
  });
}

function deleteSent() {
  const uploader = document.getElementById("sent-uploader").value;
  const since = new Date(document.getElementById("sent-since").value);
  return sentFiles("/api/files/sent", { uploader, since: Number.isNaN(since.getTime()) ? null : since.toISOString() }, async (ask, say, session) => {
    if (!uploader || Number.isNaN(since.getTime())) {
      say("Choose an uploader and a time.");
      return;
    }
    const counted = await ask();
    if (counted === null) return;
    const count = (files) => `${files} ${files === 1 ? "file" : "files"}`;
    if (counted.files === 0) {
      say("This uploader has sent no files since then.");
      return;
    }
    if (!window.confirm(`Delete ${count(counted.files)} sent since ${since.toLocaleString()}? They can be restored for 14 days.`)) {
      say(`${count(counted.files)} found. Nothing was deleted.`);
      return;
    }
    const deleted = await ask({ delete: true });
    if (deleted === null) return;
    say(`${count(deleted.files)} deleted. Restore them within 14 days from the Team page.`);
    refreshTeamFiles(session.mark);
  });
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
        ? { delete: "File deleted. Restore it within 14 days from the Team page.", restore: "File restored.", purge: "File purged. Storage quota released.", retry: "The file is being imported again." }[action]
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
  for (const id of ["team", "person", "role"]) {
    document.getElementById(id).textContent = "";
  }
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
document.getElementById("retry").addEventListener("click", start);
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
document.getElementById("sent-files").addEventListener("toggle", (event) => {
  if (event.target.open) {
    listUploaders();
  }
});
document.getElementById("sent-delete").addEventListener("click", deleteSent);
watchMark(() => mark, () => {
  clearUploadSession();
  clearTeamFiles();
});
window.addEventListener("hashchange", () => {
  if ((window.location.hash === "#team/restore-files") !== restoreFiles) {
    clearUploadSession();
    clearTeamFiles();
    reload();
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
