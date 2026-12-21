// The web session's view opens Account without a passkey prompt. Every change uses a fresh
// passkey verification for the account shown. An account with no web session can still use a
// passkey to open this page. That short-lived pass stays in this page's memory.
"use strict";

const messages = {
  noPasskeys:
    "Passkeys are unavailable here. Try another browser or device.",
  cancelled:
    "Passkey verification was canceled or timed out. Try again.",
  notSignedIn: "We couldn't verify that passkey. Try signing in again.",
  pressAgain: "Select Sign in again.",
  ended: "Your session expired. Sign in again to continue.",
  empty: "Enter your new email address.",
  notAnAddress: "Check the email address and try again.",
  busy: "We can't send a link right now. Try again in a moment.",
  unavailable: "The service is temporarily unavailable. Try again in a minute.",
  ownsTeam:
    "Transfer ownership of every team you own before deleting your account.",
  otherAccount:
    "We couldn't confirm it's you. Use a passkey for this account or sign in again.",
  notDeleted: "We couldn't delete your account. Sign in again to continue.",
};

// What each kind of event is called on the page.
const kinds = {
  enrolled: "Joined by invitation",
  joined: "Joined a team by invitation",
  "passkey used": "Passkey verified",
  "signed in": "Signed in to the app",
  "signed out": "Signed out of the app",
  recovered: "Account recovered by email",
  "address changed": "Email address changed",
  "removed from team": "Removed from a team",
  "role changed": "Team role changed",
  "team handed over": "Team ownership transferred",
  "let in as support": "Team support access granted",
  "support ended": "Team support access ended",
  "let in by the operator": "Emergency support access granted",
  "told of a break-glass": "Emergency support access notification",
  "passkey added": "Passkey added",
  "passkey removed": "Passkey removed",
  "team restored": "Team restored",
  "team to be purged": "Team scheduled for permanent deletion within an hour",
};

// These describe the stored formats, including events written before the page named teams.
const uuid = "[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}";
const sessionEvent = new RegExp(`^sign-in ${uuid} to team (${uuid})$`, "i");
const joinedTeam = new RegExp(`^the team (.+), by invitation ${uuid}, passkey ${uuid}$`, "i");
const teamEvents = new Map([
  ["enrolled", [new RegExp(`^by invitation ${uuid} of team (${uuid}), passkey ${uuid}$`, "i"), "Joined"]],
  ["signed in", [sessionEvent, "Signed in to"]],
  ["signed out", [sessionEvent, "Signed out of"]],
]);

const teamRole = "(?:owner|admin|engineer|driver|viewer)";
const accessUntil = "until [0-9]{4}-[0-9]{2}-[0-9]{2} [0-9]{2}:[0-9]{2} UTC";
const readableDetails = new Map([
  ["removed from team", /^from the team .+$/],
  ["role changed", new RegExp(`^in the team .+, from ${teamRole} to ${teamRole}(?:, no longer scoped)?$`)],
  ["team handed over", new RegExp(`^the team .+, from ${teamRole} to ${teamRole}$`)],
  ["let in as support", new RegExp(`^let in to .+ ${accessUntil}$`)],
  ["support ended", /^from the team .+$/],
  ["let in by the operator", new RegExp(`^let in to .+ by Inferno Racing ${accessUntil}$`)],
  ["told of a break-glass", new RegExp(`^Inferno Racing let support in to .+ ${accessUntil}$`)],
]);

function eventLabel(event) {
  if (event.kind === "joined") {
    const name = joinedTeam.exec(event.detail)?.[1];
    if (name !== undefined) {
      return `Joined ${name}`;
    }
  }
  const teamEvent = teamEvents.get(event.kind);
  if (teamEvent !== undefined) {
    const [format, prefix] = teamEvent;
    const id = format.exec(event.detail)?.[1];
    const name = teamsById.get(id?.toLowerCase());
    if (name !== undefined) {
      return `${prefix} ${name}`;
    }
  }
  return Object.hasOwn(kinds, event.kind) ? kinds[event.kind] : "Account activity";
}

// The service takes a pass for five minutes; the page holds it for a little less.
const passMs = 4.5 * 60 * 1000;

let held = null; // only for an account opened with a standalone assertion
const standalone = window.location.hash === "#standalone";
if (standalone) {
  window.history.replaceState(null, "", window.location.pathname);
}
let activeView = currentView();
let reconnect = activeView === null && hasViewBinding() && viewStorageAvailable();
let accountId = null;
let teamsById = new Map();

function rememberTeams(teams) {
  teamsById = new Map(teams.map(({ id, name }) => [id.toLowerCase(), name]));
}

function hold({ pass, teams = [] }) {
  held = { pass, at: Date.now() };
  rememberTeams(teams);
}

function pass() {
  if (held === null || Date.now() - held.at >= passMs) {
    held = null;
  }
  return held?.pass ?? null;
}

// An assertion's ceremony (openSignIn, common.js): busy where the instance's limit on begins
// turned it away.
const open = openSignIn;

function failed(error) {
  show("opening", false);
  show("ready", false);
  problem(beginFailure(error, messages.unavailable));
  show("retry", true);
}

const keeper = keepCeremony({
  button: document.getElementById("sign-in"),
  open,
  ready() {
    show("opening", false);
    show("ready", held === null);
  },
  refused: failed,
  failed,
  ask(options) {
    return navigator.credentials.get({ publicKey: requestOptions(options) });
  },
  answer: finish,
  messages,
});

// The answer to the ceremony supplies the account's pass and the team names for its history.
async function finish(used, credential) {
  let answered;
  try {
    answered = await post("/api/sign-in/finish", { ceremony: used.id, credential: credentialJson(credential) });
  } catch {
    problem(messages.unavailable);
    return keeper.renew();
  }
  if (answered.status !== 200) {
    problem(answered.status === 400 ? messages.notSignedIn : messages.unavailable);
    return keeper.renew();
  }
  hold(answered.body);
  show("ready", false);
  return read();
}

// Read with the current view or the pass from a standalone verification.
async function read() {
  const view = activeView;
  if (view !== null) {
    show("opening", false);
    show("reading", true);
    const answered = await viewAccount(view);
    show("reading", false);
    if (answered === null) {
      return false;
    }
    if (answered.status !== 200) {
      problem(messages.unavailable);
      show("retry", true);
      return false;
    }
    showAccount(answered.body);
    teamsDeleting = answered.body.deletingTeams;
    showTeamsDeleting();
    return true;
  }
  const current = pass();
  if (current === null) {
    return ended();
  }
  show("reading", true);
  let answered;
  try {
    answered = await post("/api/account/read", { pass: current });
  } catch {
    answered = null;
  }
  show("reading", false);
  if (answered !== null && answered.status === 400) {
    return ended();
  }
  if (answered === null || answered.status !== 200) {
    problem(messages.unavailable);
    show("retry", true);
    return false;
  }
  showAccount(answered.body);
  await readTeamsDeleting(current);
  return true;
}

function showAccount(account) {
  accountId = account.account ?? null;
  if (account.teams !== undefined) {
    rememberTeams(account.teams);
  }
  document.getElementById("address").textContent = account.address;
  showEvents(account.events);
  showPasskeys(account.passkeys ?? []);
  show("opening", false);
  show("ready", false);
  show("account", true);
}

// The account's events, newest first, as text.
function showEvents(events) {
  const list = document.getElementById("events");
  list.replaceChildren();
  for (const event of events) {
    const kind = document.createElement("strong");
    kind.textContent = eventLabel(event);
    const at = document.createElement("time");
    at.dateTime = event.at;
    at.textContent = new Date(event.at).toLocaleString();
    const item = document.createElement("li");
    item.append(kind, " ", at);
    if (readableDetails.get(event.kind)?.test(event.detail)) {
      const detail = document.createElement("span");
      detail.className = "detail";
      detail.textContent = event.detail;
      item.append(detail);
    }
    list.append(item);
  }
  show("no-events", events.length === 0);
}

// Recheck without redrawing the form, including when the native passkey prompt yields focus.
async function viewAccount(view) {
  if (view !== activeView || !sameView(view)) {
    viewEnded(view);
    return null;
  }
  const answered = await posted("/api/view/account", view);
  if (view !== activeView || !sameView(view) || [400, 401, 403].includes(answered?.status)) {
    viewEnded(view);
    return null;
  }
  return answered ?? { status: 0 };
}

function viewEnded(view) {
  if (view === activeView) {
    ended(true);
  }
}

function sameAccountView(view) {
  if (view === null || (view === activeView && sameView(view))) {
    return true;
  }
  viewEnded(view);
  return false;
}

function closeAccount() {
  held = null;
  activeView = null;
  accountId = null;
  rememberTeams([]);
  document.getElementById("address").textContent = "";
  closeAddressForm();
  showEvents([]);
  showPasskeys([]);
  teamsDeleting = [];
  showTeamsDeleting();
  closeQuestions();
  if (questionOpen) {
    closeQuestion();
  }
  if (teamQuestionOpen) {
    closeTeamQuestion();
  }
  show("opening", false);
  show("account", false);
  show("reading", false);
  show("asked", false);
}

// A rejected view goes through the web app for sign-in. Only a standalone pass can be renewed
// here, so a stale binding cannot silently fall back to a different account.
function ended(fromView = reconnect) {
  closeAccount();
  reconnect = fromView;
  problem(messages.ended);
  show("ready", true);
  show("sign-in", !reconnect);
  show("sign-in-app", reconnect);
  if (!reconnect) {
    keeper.renew();
  }
  return false;
}

const input = document.getElementById("new-address");
const askButton = document.getElementById("ask");
const changeEmailButton = document.getElementById("change-email");
const cancelEmailButton = document.getElementById("cancel-email");
let addressOpen = false;
let addressBusy = false;

function verifyChange(button, isOpen, check, answer, busy) {
  return keepCeremony({
    button,
    open: () => (isOpen() ? open() : Promise.resolve(null)),
    ready() {},
    refused() {},
    failed(error) {
      if (isOpen()) {
        problem(beginFailure(error, messages.unavailable));
      }
    },
    check,
    busy,
    ask(options) {
      return navigator.credentials.get({ publicKey: requestOptions(options) });
    },
    answer,
    messages: { ...messages, pressAgain: "Select the button again to verify." },
  });
}

const addressVerifier = verifyChange(askButton, () => addressOpen, () => input.value.trim() === "" ? messages.empty : null, ask, setAddressBusy);

function setAddressBusy(busy) {
  addressBusy = busy;
  input.disabled = busy;
  cancelEmailButton.disabled = busy;
  changeEmailButton.setAttribute("aria-disabled", String(busy));
}

function closeAddressForm(returnFocus = false) {
  if (!addressOpen) {
    return;
  }
  addressOpen = false;
  input.value = "";
  changeEmailButton.setAttribute("aria-expanded", "false");
  show("asking", false);
  addressVerifier.renew();
  if (returnFocus) {
    changeEmailButton.focus?.();
  }
}

changeEmailButton.addEventListener("click", () => {
  if (addressBusy) {
    return;
  }
  if (addressOpen) {
    closeAddressForm(true);
    return;
  }
  addressOpen = true;
  changeEmailButton.setAttribute("aria-expanded", "true");
  show("asked", false);
  show("asking", true);
  input.focus?.();
  addressVerifier.renew();
});

cancelEmailButton.addEventListener("click", () => {
  if (!addressBusy) {
    closeAddressForm(true);
  }
});

// A new address asked for. The service answers the same whatever the address and whatever it
// did, so the page says one thing; a refusal is a malformed address or a pass no longer taken,
// which the account read again tells apart.
async function ask(used, credential) {
  const address = input.value.trim();
  show("asked", false);
  show("sending", true);
  const fresh = await taken(used, credential, document.getElementById("address").textContent);
  const answered = fresh.pass === undefined ? null : await posted("/api/account/address/ask", { pass: fresh.pass, address });
  show("sending", false);
  if (!addressOpen) {
    return;
  }
  if (answered?.status === 200) {
    closeAddressForm(true);
    show("asked", true);
    return;
  }
  addressVerifier.renew();
  if (fresh.pass === undefined) {
    problem(fresh.message);
    return;
  }
  if (answered !== null && answered.status === 400) {
    if (await read()) {
      problem(messages.notAnAddress);
    }
    return;
  }
  problem(answered !== null && answered.status === 503 ? messages.busy : messages.unavailable);
}

input.addEventListener("keydown", (event) => {
  if (event.key === "Enter" && addressOpen && !addressBusy) {
    event.preventDefault();
    addressVerifier.press();
  }
});

// --- Deleting the account --------------------------------------------------------------------
//
// The outlined button opens the question in the page; the red one appears once the word is
// typed, and its press asks for the passkey again: the service deletes only with a pass made in
// the last two minutes. That pass must be this account's, which the page checks by reading the
// account with it before it sends the deletion.

const word = "delete";
const leaveButton = document.getElementById("leave");
const keepButton = document.getElementById("leave-keep");
const wordInput = document.getElementById("leave-word");
const doButton = document.getElementById("leave-do");

// The question's ceremony is kept only while the question is open: closed, the keeper's next
// renewal opens none and sets no timer, so the page stops asking the service for one.
let questionOpen = false;

const leaver = keepCeremony({
  button: doButton,
  open: () => (questionOpen ? open() : Promise.resolve(null)),
  ready() {},
  refused() {
    if (questionOpen) {
      problem(messages.unavailable);
    }
  },
  failed(error) {
    if (questionOpen) {
      problem(beginFailure(error, messages.unavailable));
    }
  },
  ask(options) {
    return navigator.credentials.get({ publicKey: requestOptions(options) });
  },
  answer: leave,
  messages,
});

function closeQuestion() {
  questionOpen = false;
  leaver.renew();
  wordInput.value = "";
  show("leave-question", false);
  show("leave-do", false);
  show("leaving", true);
  show("leave", true);
  leaveButton.focus?.();
}

// The address the page showed when the question was asked: what the person read, compared with
// the account the fresh passkey names, and sent, so that the service compares it again.
let shownAddress = null;

leaveButton.addEventListener("click", () => {
  shownAddress = document.getElementById("address").textContent;
  problem(null);
  wordInput.value = "";
  show("leave", false);
  show("leave-do", false);
  show("leave-question", true);
  keepButton.disabled = false;
  keepButton.focus?.();
  questionOpen = true;
  leaver.renew();
});

keepButton.addEventListener("click", closeQuestion);

wordInput.addEventListener("input", () => {
  show("leave-do", wordInput.value.trim() === word);
});

async function posted(path, body) {
  try {
    return await post(path, body);
  } catch {
    return null;
  }
}

// The passkey's answer: a fresh pass, the account read with it to know it is this one, then the
// deletion with the word typed.
async function leave(used, credential) {
  const typed = wordInput.value.trim();
  const shown = shownAddress;
  keepButton.disabled = true;
  show("deleting", true);
  const done = (message, renew) => {
    show("deleting", false);
    keepButton.disabled = false;
    problem(message);
    if (renew) {
      leaver.renew();
    }
  };

  const view = activeView;
  const fresh = await taken(used, credential, shown);
  if (fresh.pass === undefined) {
    return done(fresh.message === messages.otherPasskey ? messages.otherAccount : fresh.message, true);
  }

  const deleted = await posted("/api/account/delete", { pass: fresh.pass, address: shown, confirmation: typed });
  if (deleted !== null && deleted.status === 200 && deleted.body.deleted === true) {
    if (view !== null) {
      forgetView(view);
    }
    closeAccount();
    show("deleting", false);
    show("account", false);
    problem(null);
    show("deleted", true);
    return;
  }
  if (deleted !== null && deleted.status === 200 && deleted.body.ownsTeam === true) {
    done(ownsTeamMessage(), false);
    closeQuestion();
    return;
  }
  if (deleted !== null && deleted.status === 400) {
    done(null, false);
    closeQuestion();
    ended(view !== null);
    problem(messages.notDeleted);
    return;
  }
  done(messages.unavailable, true);
}

// --- The account's passkeys ------------------------------------------------------------------
//
// The list is drawn from what the service answered last: the account read, or a change to its
// passkeys. A name is text, never markup. Adding and removing ask for the passkey again, as a
// deletion does: the service takes either only with a pass made in the last two minutes, and the
// page checks that pass is this account's by reading the account with it. A passkey is added in
// two presses: the first takes this account's passkey again and opens, with the fresh pass, the
// ceremony for the new one; the second calls the browser's window that makes it, which needs a
// press of its own. Removing one ends every pass of the account, the page's own with it, so the
// answer carries the passkeys that remain and the page then asks to sign in again.

const mostPasskeys = 10;
const nameLength = 60;
// The service answers the new passkey's ceremony for five minutes; the page uses it for four.
const makingMs = 4 * 60 * 1000;

Object.assign(messages, {
  badName: "Use up to 60 characters on one line. Remove any hidden characters.",
  noName: "Enter a name for the passkey.",
  renamed: "Passkey renamed.",
  notRenamed: "We couldn't save the name. Try again.",
  added: "Passkey added.",
  notAdded: "We couldn't add a passkey. Try again.",
  notSaved:
    "We couldn't confirm the new passkey. Reload and sign in to check your passkeys. If it's missing, remove it from where you saved it and try again.",
  tenPasskeys: "You have 10 passkeys. Remove one before adding another.",
  alreadyThere:
    "This device already has a passkey for this account. Choose Try another device.",
  notMade: "The passkey wasn’t created. Choose Try another device to use a phone or security key.",
  noDevicePrompt: "This browser can’t open a prompt for another device. Try another browser.",
  deviceUnsupported: "This device couldn’t create a passkey. Choose Try another device.",
  addAgain: "Passkey setup expired. Select Add additional passkey to start again.",
  removed:
    "Passkey removed. You’re signed out on all devices. Use a remaining passkey to sign in.",
  lastPasskey: "Add another passkey before removing this one.",
  notRemoved: "We couldn't remove the passkey. Try again.",
  otherPasskey:
    "We couldn't confirm it's you. Use a passkey for this account or sign in again.",
});

let passkeys = []; // as the service answered them last

const nameOf = (passkey) => passkey.name ?? "Unnamed passkey";

// A name as the service keeps it: trimmed; "" for none; null where it cannot be one (longer than
// 60 characters, or holding a control character such as a line break).
function keptName(typed) {
  const name = typed.trim();
  if ([...name].length > nameLength || /[\p{Cc}\p{Cf}]/u.test(name)) {
    return null;
  }
  return name;
}

function when(at) {
  const time = document.createElement("time");
  time.dateTime = at;
  time.textContent = new Date(at).toLocaleString();
  return time;
}

function button(text, click) {
  const made = document.createElement("button");
  made.type = "button";
  made.className = "begin";
  made.textContent = text;
  made.addEventListener("click", click);
  return made;
}

function showPasskeys(list) {
  passkeys = list;
  const shown = document.getElementById("passkeys");
  shown.replaceChildren();
  for (const passkey of list) {
    const name = document.createElement("strong");
    name.textContent = nameOf(passkey);
    const detail = document.createElement("span");
    detail.className = "detail";
    if (passkey.lastUsedAt === null) {
      detail.append("Added ", when(passkey.addedAt), ", never used");
    } else {
      detail.append("Added ", when(passkey.addedAt), ", last used ", when(passkey.lastUsedAt));
    }
    const item = document.createElement("li");
    item.append(
      name,
      detail,
      button("Rename", () => openRename(passkey)),
      button("Remove", () => openRemove(passkey)),
    );
    shown.append(item);
  }
  const full = list.length >= mostPasskeys;
  document.getElementById("passkey-count").textContent = full
    ? `${list.length} of ${mostPasskeys} passkeys. Remove one to add another.`
    : "";
  show("passkey-count", full);
  show("adding", !full);
}

function said(text) {
  problem(null);
  document.getElementById("passkey-done").textContent = text ?? "";
  show("passkey-done", text !== null);
}

// The passkey's answer to a ceremony asked for again: a fresh pass, checked to be this account's
// (the address shown) by reading the account with it. { pass } or { message }.
async function taken(used, credential, shown) {
  const view = activeView;
  const expected = accountId;
  if (view === null && reconnect) {
    return { message: messages.ended };
  }
  if (view === null && pass() === null) {
    ended();
    return { message: messages.ended };
  }
  const signed = await posted("/api/sign-in/finish", { ceremony: used.id, credential: credentialJson(credential) });
  if (signed === null || signed.status !== 200) {
    return { message: signed?.status === 400 ? messages.notSignedIn : messages.unavailable };
  }
  const fresh = signed.body.pass;
  if (view !== null) {
    if (signed.body.account !== expected || expected === null) {
      return { message: messages.otherPasskey };
    }
    const current = await viewAccount(view);
    if (current === null) {
      return { message: messages.ended };
    }
    if (current.status !== 200) {
      return { message: messages.unavailable };
    }
    if (current.body.account !== expected || current.body.address !== shown) {
      return { message: messages.otherPasskey };
    }
    return { pass: fresh };
  }
  const own = await posted("/api/account/read", { pass: fresh });
  if (own?.status === 400) {
    ended();
    return { message: messages.ended };
  }
  if (own === null || own.status !== 200) {
    return { message: messages.unavailable };
  }
  if (own.body.address !== shown) {
    return { message: messages.otherPasskey };
  }
  hold(signed.body);
  return { pass: fresh };
}

// A refusal after the account is read again: said when the pass is still taken (read() has
// said the session expired where it is not). The message may be worked out from what was read.
async function refused(message) {
  if (await read()) {
    problem(typeof message === "function" ? message() : message);
  }
}

function closeQuestions() {
  closeRename();
  closeRemove();
  closeAdd();
}

// --- A name -----------------------------------------------------------------------------------

const renameInput = document.getElementById("rename-name");
const renameButton = document.getElementById("rename-do");
let renaming = null; // the passkey being named
const renameVerifier = verifyChange(renameButton, () => renaming !== null, () => {
  const name = keptName(renameInput.value);
  return name === null ? messages.badName : name === "" ? messages.noName : null;
}, rename);

function openRename(passkey) {
  closeQuestions();
  said(null);
  renaming = passkey;
  document.getElementById("rename-what").textContent = nameOf(passkey);
  renameInput.value = passkey.name ?? "";
  renameButton.disabled = false;
  show("renaming", true);
  renameInput.focus?.();
  renameVerifier.renew();
}

function closeRename() {
  if (renaming !== null) {
    renaming = null;
    renameVerifier.renew();
  }
  renameInput.value = "";
  show("renaming", false);
}

async function rename(used, credential) {
  const asked = renaming;
  if (asked === null) {
    return;
  }
  const name = keptName(renameInput.value);
  const fresh = await taken(used, credential, document.getElementById("address").textContent);
  if (renaming !== asked) {
    return;
  }
  if (fresh.pass === undefined) {
    problem(fresh.message);
    renameVerifier.renew();
    return;
  }
  const answered = await posted("/api/account/passkeys/rename", { pass: fresh.pass, passkey: asked.id, name });
  if (renaming !== asked) {
    return;
  }
  if (answered !== null && answered.status === 200) {
    closeRename();
    showPasskeys(answered.body.passkeys);
    said(messages.renamed);
    return;
  }
  renameVerifier.renew();
  if (answered !== null && answered.status === 400) {
    await refused(messages.notRenamed);
    return;
  }
  problem(messages.unavailable);
}

document.getElementById("rename-keep").addEventListener("click", closeRename);
renameInput.addEventListener("keydown", (event) => {
  if (event.key === "Enter") {
    event.preventDefault();
    renameVerifier.press();
  }
});

// --- Removing one -------------------------------------------------------------------------------

const removeButton = document.getElementById("remove-do");
const removeKeep = document.getElementById("remove-keep");
let removing = null; // { passkey, shown }: the passkey asked about, and the address shown then

const remover = keepCeremony({
  button: removeButton,
  open: () => (removing !== null ? open() : Promise.resolve(null)),
  ready() {},
  refused() {
    if (removing !== null) {
      problem(messages.unavailable);
    }
  },
  failed() {
    if (removing !== null) {
      problem(messages.unavailable);
    }
  },
  ask(options) {
    return navigator.credentials.get({ publicKey: requestOptions(options) });
  },
  answer: removeIt,
  messages,
});

function openRemove(passkey) {
  closeQuestions();
  said(null);
  if (passkeys.length <= 1) {
    problem(messages.lastPasskey);
    return;
  }
  removing = { passkey, shown: document.getElementById("address").textContent };
  document.getElementById("remove-what").textContent = nameOf(passkey);
  removeKeep.disabled = false;
  show("removing", true);
  removeKeep.focus?.();
  remover.renew();
}

function closeRemove() {
  if (removing === null) {
    return;
  }
  removing = null;
  remover.renew();
  show("removing", false);
}

async function removeIt(used, credential) {
  const asked = removing;
  if (asked === null) {
    return;
  }
  removeKeep.disabled = true;
  show("removing-wait", true);
  const view = activeView;
  const fresh = await taken(used, credential, asked.shown);
  if (fresh.pass === undefined) {
    show("removing-wait", false);
    removeKeep.disabled = false;
    problem(fresh.message);
    remover.renew();
    return;
  }
  const answered = await posted("/api/account/passkeys/remove", { pass: fresh.pass, passkey: asked.passkey.id });
  show("removing-wait", false);
  closeRemove();
  if (answered !== null && answered.status === 200) {
    if (answered.body.removed === true && view !== null) {
      forgetView(view);
      ended(true);
      problem(messages.removed);
      return;
    }
    showPasskeys(answered.body.passkeys);
    // The removal ended the page's pass, so the answer carries the events.
    showEvents(answered.body.events ?? []);
    if (answered.body.removed === true) {
      // Every pass of the account is gone, the page's own with it.
      held = null;
      said(messages.removed);
      show("ready", true);
      keeper.renew();
    } else {
      problem(messages.lastPasskey);
    }
    return;
  }
  if (answered !== null && answered.status === 400) {
    await refused(messages.notRemoved);
    return;
  }
  problem(messages.unavailable);
}

removeKeep.addEventListener("click", closeRemove);

// --- Adding one ---------------------------------------------------------------------------------

const addName = document.getElementById("add-name");
const addButton = document.getElementById("add");
const addConfirm = document.getElementById("add-confirm");
const addMake = document.getElementById("add-make");
const addKeep = document.getElementById("add-keep");
let adding = null; // { shown }: the question is open, and the address it was opened under
let verifying = null; // the draft and view captured when verification starts
let making = null; // the new passkey's ceremony and whether to use the browser's device chooser

const adder = keepCeremony({
  button: addConfirm,
  open: () => (adding !== null && making === null ? open() : Promise.resolve(null)),
  ready() {},
  refused() {
    if (adding !== null) {
      showAddRetry(messages.unavailable);
    }
  },
  failed(error) {
    if (adding !== null) {
      showAddRetry(beginFailure(error, messages.unavailable));
    }
  },
  check() {
    if (adding === null || making !== null || !sameAccountView(activeView)) {
      return messages.ended;
    }
    return keptName(addName.value) === null ? messages.badName : null;
  },
  report(message) {
    if (adding !== null && (verifying === null || currentAddVerification())) {
      showAddRetry(message);
    }
  },
  busy(busy) {
    if (!busy) {
      const retry = currentAddVerification() && making === null;
      verifying = null;
      addButton.disabled = false;
      addKeep.disabled = false;
      addName.disabled = making !== null;
      show("adding-wait", false);
      if (retry) {
        (addConfirm.disabled ? addName : addConfirm).focus?.();
      }
    }
  },
  ask(options) {
    verifying = { draft: adding, name: keptName(addName.value) ?? "", view: activeView };
    addButton.disabled = true;
    addKeep.disabled = true;
    addName.disabled = true;
    show("adding-wait", true);
    return navigator.credentials.get({ publicKey: requestOptions(options) });
  },
  answer: beginAdding,
  messages: {
    ...messages,
    pressAgain: "Select Verify identity with existing key again.",
  },
});

function currentAddVerification() {
  return verifying !== null && adding === verifying.draft && sameAccountView(verifying.view);
}

addButton.addEventListener("click", () => {
  if (verifying !== null || !sameAccountView(activeView)) {
    return;
  }
  closeQuestions();
  said(null);
  adding = { shown: document.getElementById("address").textContent };
  making = null;
  addName.value = "";
  addName.disabled = false;
  addKeep.disabled = false;
  show("add", false);
  show("add-confirm", true);
  show("add-make", false);
  show("add-question", true);
  addName.focus?.();
  adder.renew();
});

function closeAdd() {
  if (adding === null) {
    return;
  }
  adding = null;
  making = null;
  adder.renew();
  showAddRetry(null);
  addName.value = "";
  show("add-question", false);
  show("adding-wait", false);
  show("add", true);
}

addKeep.addEventListener("click", () => {
  if (verifying === null) {
    closeAdd();
    addButton.focus?.();
  }
});

// This account's passkey once more: a fresh pass, then the ceremony for the new passkey.
async function beginAdding(used, credential) {
  if (!currentAddVerification()) {
    return;
  }
  const { draft, name, view } = verifying;
  const fresh = await taken(used, credential, draft.shown);
  if (!currentAddVerification()) {
    return;
  }
  if (fresh.pass === undefined) {
    const message = fresh.message === messages.notSignedIn
      ? "We couldn't verify that passkey. Try again."
      : fresh.message;
    showAddRetry(message);
    adder.renew();
    return;
  }
  const begun = await posted("/api/account/passkeys/begin", {
    pass: fresh.pass,
    address: draft.shown,
    name: name === "" ? null : name,
  });
  if (!currentAddVerification()) {
    return;
  }
  if (begun !== null && begun.status === 200) {
    making = { ceremony: begun.body.ceremony, options: begun.body.options, pass: fresh.pass, name, view, at: Date.now(), anotherDevice: false };
    show("add-confirm", false);
    addMake.textContent = "Save passkey";
    addMake.disabled = false;
    show("add-make", true);
    addMake.focus?.();
    return;
  }
  closeAdd();
  if (begun !== null && begun.status === 400) {
    await refused(() => (passkeys.length >= mostPasskeys ? messages.tenPasskeys : messages.notAdded));
    return;
  }
  problem(messages.unavailable);
}

function setPasskeyCreationBusy(busy) {
  addMake.disabled = busy;
  addKeep.disabled = busy;
}

function showAddRetry(message) {
  document.getElementById("add-retry").textContent = message ?? "";
  show("add-retry", message !== null);
}

// Each attempt opens its prompt within the click. A failed attempt leaves the ceremony available.
addMake.addEventListener("click", () => {
  const used = making;
  if (used === null || addMake.disabled || !sameAccountView(used.view)) {
    return;
  }
  if (Date.now() - used.at >= makingMs) {
    closeAdd();
    problem(messages.addAgain);
    return;
  }
  const browserCreate = used.anotherDevice ? window.CredentialsContainer?.prototype?.create : undefined;
  if (used.anotherDevice && typeof browserCreate !== "function") {
    showAddRetry(messages.noDevicePrompt);
    return;
  }
  setPasskeyCreationBusy(true);
  problem(null);
  showAddRetry(null);
  let creating;
  try {
    const publicKey = creationOptions(used.options);
    if (used.anotherDevice) {
      // Use the browser's chooser even when a password manager supplies the instance method.
      publicKey.hints = ["security-key", "hybrid"];
      creating = browserCreate.call(navigator.credentials, { publicKey });
    } else {
      creating = navigator.credentials.create({ publicKey });
    }
  } catch (error) {
    creating = Promise.reject(error);
  }
  made(used, creating);
});

async function made(used, creating) {
  let credential = null;
  let failure = null;
  try {
    credential = await creating;
  } catch (error) {
    failure = error;
  }
  if (making !== used || !sameAccountView(used.view)) {
    if (credential !== null) {
      problem(messages.notSaved);
    }
    return;
  }
  if (credential === null) {
    // Not sent: the ceremony is kept for another press while it lasts.
    let message = messages.notMade;
    if (failure?.name === "InvalidStateError") {
      message = messages.alreadyThere;
    } else if (failure?.name === "NotSupportedError") {
      message = messages.deviceUnsupported;
    }
    used.anotherDevice = true;
    addMake.textContent = "Try another device";
    showAddRetry(message);
    setPasskeyCreationBusy(false);
    return;
  }
  making = null;
  show("adding-wait", true);
  if (used.view !== null && (await viewAccount(used.view))?.status !== 200) {
    closeAdd();
    problem(messages.notSaved);
    return;
  }
  const finished = await posted("/api/account/passkeys/finish", {
    pass: used.pass,
    ceremony: used.ceremony,
    credential: credentialJson(credential),
    name: used.name === "" ? null : used.name,
  });
  if (!sameAccountView(used.view)) {
    return;
  }
  closeAdd();
  if (finished !== null && finished.status === 200) {
    showPasskeys(finished.body.passkeys);
    said(messages.added);
    // The events again, with the one just written, by the pass the add was made with.
    await read();
    return;
  }
  // The browser has made a passkey the service does not know: say so, whatever the failure.
  // A refusal is read again, for the list, and for a sitting that may have ended meanwhile.
  const going = finished !== null && finished.status === 400 ? await read() : true;
  problem(going ? messages.notSaved : `${messages.notSaved} ${messages.ended}`);
}

// --- Teams being deleted (#433, rulings 107 and 108) ------------------------------------------
//
// The teams this account owns that are marked for deletion, each with when its 14 days end. Until
// then the owner can restore one, or bring its purge to now with its name typed. Either asks for
// the passkey again, as deleting the account does, and the page reads the account with the fresh
// pass, to know it is this one, before it sends the step.

const teamMessages = {
  otherAccount:
    "We couldn't confirm it's you. Use a passkey for this account or sign in again.",
  notMoved:
    "We couldn't update the team. Check its status below. If your session expired, sign in again.",
};

let teamsDeleting = []; // the teams as last read: { team, name, status, deletedAt, purgeAfter }
let chosen = null; // { team, name, purge }: the team the open question is about

const teamName = document.getElementById("team-name");
const teamDo = document.getElementById("team-do");
const teamKeep = document.getElementById("team-keep");

const shownTime = (iso) => new Date(iso).toLocaleString();
const shownDay = (iso) => new Date(iso).toLocaleDateString();

// Whether the team can still be restored by this browser's clock; the service decides by its own.
function restorable(team) {
  return team.status === "deleted" && Date.parse(team.purgeAfter) > Date.now();
}

// The list, read with the pass; left as it was when the service does not answer.
async function readTeamsDeleting(current) {
  const answered = await posted("/api/account/teams-deleting", { pass: current });
  if (answered === null || answered.status !== 200) {
    return;
  }
  teamsDeleting = answered.body.teams;
  showTeamsDeleting();
}

function showTeamsDeleting() {
  const list = document.getElementById("deleting-list");
  list.replaceChildren();
  for (const team of teamsDeleting) {
    const name = document.createElement("strong");
    name.textContent = team.name;
    const item = document.createElement("li");
    if (!restorable(team)) {
      item.append(name, " is being permanently deleted along with all its data.");
      list.append(item);
      continue;
    }
    const said = document.createElement("span");
    said.className = "when";
    said.textContent =
      "Marked for deletion on " +
      shownDay(team.deletedAt) +
      ". You can restore it until " +
      shownTime(team.purgeAfter) +
      ". After that, the team and its data will be permanently deleted.";
    const restore = document.createElement("button");
    restore.type = "button";
    restore.textContent = "Restore the team";
    restore.addEventListener("click", () => askTeam(team, false));
    const purge = document.createElement("button");
    purge.type = "button";
    purge.className = "second";
    purge.textContent = "Delete permanently…";
    purge.addEventListener("click", () => askTeam(team, true));
    item.append(name, ". ", said, restore, purge);
    list.append(item);
  }
  show("teams-deleting", teamsDeleting.length > 0);
}

// The deletion's answer for an account that owns a team: where it owns one being deleted, what to
// do about that one.
function ownsTeamMessage() {
  const marked = teamsDeleting[0];
  if (marked === undefined) {
    return messages.ownsTeam;
  }
  const after = shownTime(new Date(Date.parse(marked.purgeAfter) + 60 * 60 * 1000).toISOString());
  return (
    "You own " +
    marked.name +
    ", which is scheduled for deletion. Select Delete permanently to remove it sooner, or check back after " +
    after +
    ". You can also restore the team and transfer ownership."
  );
}

// The question's ceremony is kept only while the question is open, as the deletion's is.
let teamQuestionOpen = false;

const mover = keepCeremony({
  button: teamDo,
  open: () => (teamQuestionOpen ? open() : Promise.resolve(null)),
  ready() {},
  refused() {
    if (teamQuestionOpen) {
      problem(messages.unavailable);
    }
  },
  failed() {
    if (teamQuestionOpen) {
      problem(messages.unavailable);
    }
  },
  ask(options) {
    return navigator.credentials.get({ publicKey: requestOptions(options) });
  },
  answer: moveTeam,
  messages,
});

function askTeam(team, purge) {
  chosen = { team: team.team, name: team.name, purge };
  problem(null);
  show("team-moved", false);
  teamName.value = "";
  document.getElementById("team-question-text").textContent = purge
    ? "Permanently delete " + team.name + "? The team and all its data will be deleted within an hour. This action is irreversible."
    : "Restore " + team.name + "? Members will regain access immediately.";
  teamDo.textContent = purge ? "Permanently delete " + team.name : "Restore " + team.name;
  show("team-name-label", purge);
  show("team-name", purge);
  show("team-do", !purge);
  show("deleting-list", false);
  show("team-question", true);
  teamKeep.disabled = false;
  teamQuestionOpen = true;
  mover.renew();
}

function closeTeamQuestion() {
  teamQuestionOpen = false;
  mover.renew();
  teamName.value = "";
  chosen = null;
  show("team-question", false);
  show("team-do", false);
  show("deleting-list", true);
}

teamKeep.addEventListener("click", closeTeamQuestion);
teamName.addEventListener("input", () => {
  show("team-do", chosen !== null && teamName.value === chosen.name);
});

// The passkey's answer: a fresh pass, the account read with it to know it is this one, then the
// restore, or purge now with the name typed.
async function moveTeam(used, credential) {
  const target = chosen;
  if (target === null) {
    return;
  }
  const typed = teamName.value;
  const shown = document.getElementById("address").textContent;
  teamKeep.disabled = true;
  show("team-moving", true);
  const stop = (message) => {
    show("team-moving", false);
    teamKeep.disabled = false;
    problem(message);
    mover.renew();
  };

  const fresh = await taken(used, credential, shown);
  if (fresh.pass === undefined) {
    return stop(fresh.message === messages.otherPasskey ? teamMessages.otherAccount : fresh.message);
  }

  const moved = target.purge
    ? await posted("/api/account/purge-team-now", { pass: fresh.pass, team: target.team, name: typed })
    : await posted("/api/account/restore-team", { pass: fresh.pass, team: target.team });
  if (moved !== null && (moved.status === 200 || moved.status === 400)) {
    show("team-moving", false);
    closeTeamQuestion();
    await read();
    if (moved.status === 200) {
      document.getElementById("team-moved").textContent = target.purge
        ? target.name + " will be permanently deleted within an hour."
        : target.name + " has been restored. Members can access it again.";
      show("team-moved", true);
    } else {
      problem(teamMessages.notMoved);
    }
    return;
  }
  stop(messages.unavailable);
}

async function start() {
  show("retry", false);
  problem(null);
  if (activeView !== null || held !== null) {
    return read();
  }
  if (reconnect) {
    return ended(true);
  }
  if (!standalone && hasStoredView() && !hasViewBinding()) {
    return (await openViewFromApp("account")) || ended(true);
  }
  if (!passkeysAvailable()) {
    show("opening", false);
    problem(messages.noPasskeys);
    return;
  }
  keeper.renew();
}

document.getElementById("retry").addEventListener("click", start);
document.getElementById("sign-in-app").addEventListener("click", async () => {
  if (!(await openViewFromApp("account", true))) {
    problem(messages.unavailable);
  }
});
if (activeView !== null) {
  const view = activeView;
  watchView(view, () => viewEnded(view), () => viewAccount(view));
}
start();
showAppLink("back-to-app");
