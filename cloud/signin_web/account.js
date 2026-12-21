// The account's page (#434, "The email address, and recovery"): the person signs in with a
// passkey, and the account's pass shows its address and login history, newest first, and its
// passkeys (#434 B2), which can be added to, named and removed. A new address can be
// asked for, whose link is mailed to it; and the account can be deleted (#434 B8), asked twice in
// the page with a word typed, under the passkey asked for again.
// No team is picked. Loaded after common.js.
//
// The pass is kept in this page alone, for as long as the service takes it (five minutes; no
// storage). When the service no longer takes it, the page says the sitting ended and the person
// presses the button again.
"use strict";

const messages = {
  noPasskeys:
    "This browser cannot use a passkey. Sign in on a recent phone or computer, in its usual browser.",
  cancelled:
    "You were not signed in: the passkey was cancelled, or took too long. Press the button to try again.",
  notSignedIn: "That passkey could not sign you in. Press the button to try again.",
  pressAgain: "Press the button again to sign in.",
  ended: "Your sitting ended. Sign in again to go on.",
  empty: "Give the new email address.",
  notAnAddress: "That is not an email address a link can be mailed to. Check it and try again.",
  busy: "Too many people are asking for a link right now. Try again in a moment.",
  unavailable: "Something went wrong on our side. Wait a minute, then try again.",
  ownsTeam:
    "This account owns a team, so it was not deleted and nothing changed. Hand the team over to another member first.",
  otherAccount:
    "Nothing was deleted: that passkey is another account's, or this account's address has changed. Use this account's passkey, or sign in again.",
  notDeleted: "Your account was not deleted. Sign in again to go on.",
};

// What each kind of event is called on the page.
const kinds = {
  enrolled: "Joined by an invitation",
  joined: "Joined a team by an invitation",
  "passkey used": "Signed in with a passkey",
  "signed in": "Signed in to the app",
  "signed out": "Signed out of the app",
  recovered: "Recovered by email",
  "address changed": "Email address changed",
  "removed from team": "Removed from a team",
  "role changed": "Your role in a team changed",
  "team handed over": "A team was handed over",
  "let in as support": "Let in to a team as Inferno Racing support",
  "support ended": "Your access to a team as Inferno Racing support ended",
  "let in by the operator": "Let in to a team by Inferno Racing, without the team's consent",
  "told of a break-glass": "Told that Inferno Racing let its support into your team",
  "passkey added": "A passkey was added",
  "passkey removed": "A passkey was removed",
  "team restored": "A team you were deleting was restored",
  "team to be purged": "A team you were deleting was set to be purged within the hour",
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
    const name = held?.teams.get(id?.toLowerCase());
    if (name !== undefined) {
      return `${prefix} ${name}`;
    }
  }
  return Object.hasOwn(kinds, event.kind) ? kinds[event.kind] : "Account activity";
}

// The service takes a pass for five minutes; the page holds it for a little less.
const passMs = 4.5 * 60 * 1000;

let held = null; // { pass, at, teams }: the account's pass, when it was given, and its current team names by ID

function hold({ pass, teams = [] }) {
  held = { pass, at: Date.now(), teams: new Map(teams.map(({ id, name }) => [id.toLowerCase(), name])) };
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

// The account as the pass shows it; false when the pass is no longer taken (the page then asks
// for the press again).
async function read() {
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
  document.getElementById("address").textContent = account.address;
  showEvents(account.events);
  showPasskeys(account.passkeys ?? []);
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

// The pass is no longer taken: it is dropped, the account hidden, and the button offered again.
function ended() {
  held = null;
  closeQuestions();
  show("account", false);
  show("reading", false);
  problem(messages.ended);
  show("ready", true);
  keeper.renew();
  return false;
}

const input = document.getElementById("new-address");
const askButton = document.getElementById("ask");
let asking = false;

// A new address asked for. The service answers the same whatever the address and whatever it
// did, so the page says one thing; a refusal is a malformed address or a pass no longer taken,
// which the account read again tells apart.
async function ask() {
  if (asking) {
    return;
  }
  const address = input.value.trim();
  if (address === "") {
    problem(messages.empty);
    return;
  }
  const current = pass();
  if (current === null) {
    ended();
    return;
  }
  asking = true;
  askButton.disabled = true;
  problem(null);
  show("asked", false);
  show("sending", true);
  let answered;
  try {
    answered = await post("/api/account/address/ask", { pass: current, address });
  } catch {
    answered = null;
  }
  show("sending", false);
  asking = false;
  askButton.disabled = false;
  if (answered !== null && answered.status === 200) {
    input.value = "";
    show("asked", true);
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

askButton.addEventListener("click", ask);
input.addEventListener("keydown", (event) => {
  if (event.key === "Enter") {
    event.preventDefault();
    ask();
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

  const signed = await posted("/api/sign-in/finish", { ceremony: used.id, credential: credentialJson(credential) });
  if (signed === null || signed.status !== 200) {
    return done(signed?.status === 400 ? messages.notSignedIn : messages.unavailable, true);
  }
  const fresh = signed.body.pass;
  const own = await posted("/api/account/read", { pass: fresh });
  if (own === null || own.status !== 200) {
    return done(messages.unavailable, true);
  }
  if (own.body.address !== shown) {
    return done(messages.otherAccount, true);
  }
  hold(signed.body);

  const deleted = await posted("/api/account/delete", { pass: fresh, address: shown, confirmation: typed });
  if (deleted !== null && deleted.status === 200 && deleted.body.deleted === true) {
    held = null;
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
    ended();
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
  badName: "A passkey's name can be at most 60 characters, on one line, with no hidden characters.",
  noName: "Give the passkey a name.",
  renamed: "The name is saved.",
  notRenamed: "The name was not saved. Try again.",
  added: "The new passkey is added. You can sign in with it from now on.",
  notAdded: "No passkey was added. Try again.",
  notSaved:
    "The new passkey was not added. The one just saved on that phone, computer or key does not sign in here, and you can delete it there. Then try again with Add a passkey.",
  tenPasskeys: "This account has 10 passkeys, the most it can have. Remove one to add another.",
  alreadyThere:
    "That phone, computer or key already holds a passkey of this account. Choose another in the window, or cancel.",
  notMade: "The new passkey was not made: the window was closed, or took too long. Press the button to try again.",
  noSecurityKey: "This browser cannot open the security key prompt. Choose Create new passkey or try another browser.",
  securityKeyUnsupported: "This browser or security key could not create a passkey. Try another key or choose Create new passkey.",
  securityKeyNotMade: "The browser did not create a passkey. Try again and select your security key in the browser prompt.",
  addAgain: "That took too long. Start again with Add a passkey.",
  removed:
    "The passkey is removed, and this account is signed out on every phone and computer. Sign in again with a passkey you keep.",
  lastPasskey: "This is your only passkey, so it cannot be removed. Add another first.",
  notRemoved: "The passkey was not removed. Try again.",
  otherPasskey:
    "Nothing was changed: that passkey is another account's, or this account's address has changed. Use this account's passkey, or sign in again.",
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
      detail.append("Added ", when(passkey.addedAt), ", not used yet");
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
    ? `${list.length} of ${mostPasskeys} passkeys: remove one to add another.`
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
  const signed = await posted("/api/sign-in/finish", { ceremony: used.id, credential: credentialJson(credential) });
  if (signed === null || signed.status !== 200) {
    return { message: signed?.status === 400 ? messages.notSignedIn : messages.unavailable };
  }
  const fresh = signed.body.pass;
  const own = await posted("/api/account/read", { pass: fresh });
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
// said the sitting ended where it is not). The message may be worked out from what was read.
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

function openRename(passkey) {
  closeQuestions();
  said(null);
  renaming = passkey;
  document.getElementById("rename-what").textContent = nameOf(passkey);
  renameInput.value = passkey.name ?? "";
  renameButton.disabled = false;
  show("renaming", true);
  renameInput.focus?.();
}

function closeRename() {
  renaming = null;
  renameInput.value = "";
  show("renaming", false);
}

async function rename() {
  if (renaming === null || renameButton.disabled) {
    return;
  }
  const name = keptName(renameInput.value);
  if (name === null || name === "") {
    problem(name === null ? messages.badName : messages.noName);
    return;
  }
  const current = pass();
  if (current === null) {
    ended();
    return;
  }
  renameButton.disabled = true;
  problem(null);
  const answered = await posted("/api/account/passkeys/rename", { pass: current, passkey: renaming.id, name });
  renameButton.disabled = false;
  if (answered !== null && answered.status === 200) {
    closeRename();
    showPasskeys(answered.body.passkeys);
    said(messages.renamed);
    return;
  }
  closeRename();
  if (answered !== null && answered.status === 400) {
    await refused(messages.notRenamed);
    return;
  }
  problem(messages.unavailable);
}

renameButton.addEventListener("click", rename);
document.getElementById("rename-keep").addEventListener("click", closeRename);
renameInput.addEventListener("keydown", (event) => {
  if (event.key === "Enter") {
    event.preventDefault();
    rename();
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
const addConfirm = document.getElementById("add-confirm");
const addMake = document.getElementById("add-make");
const addSecurityKey = document.getElementById("add-security-key");
const addKeep = document.getElementById("add-keep");
let adding = null; // { shown }: the question is open, and the address it was opened under
let making = null; // { ceremony, options, pass, name, at }: the new passkey's ceremony, once opened

const adder = keepCeremony({
  button: addConfirm,
  open: () => (adding !== null && making === null ? open() : Promise.resolve(null)),
  ready() {},
  refused() {
    if (adding !== null && making === null) {
      problem(messages.unavailable);
    }
  },
  failed() {
    if (adding !== null && making === null) {
      problem(messages.unavailable);
    }
  },
  check: () => (keptName(addName.value) === null ? messages.badName : null),
  ask(options) {
    return navigator.credentials.get({ publicKey: requestOptions(options) });
  },
  answer: beginAdding,
  messages,
});

document.getElementById("add").addEventListener("click", () => {
  closeQuestions();
  said(null);
  adding = { shown: document.getElementById("address").textContent };
  making = null;
  addName.value = "";
  addKeep.disabled = false;
  show("add", false);
  show("add-confirm", true);
  show("add-make", false);
  show("add-security-key", false);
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
  addName.value = "";
  show("add-question", false);
  show("adding-wait", false);
  show("add", true);
}

addKeep.addEventListener("click", closeAdd);

// This account's passkey once more: a fresh pass, then the ceremony for the new passkey.
async function beginAdding(used, credential) {
  const asked = adding;
  if (asked === null) {
    return;
  }
  const name = keptName(addName.value) ?? "";
  addKeep.disabled = true;
  show("adding-wait", true);
  const fresh = await taken(used, credential, asked.shown);
  if (fresh.pass === undefined) {
    show("adding-wait", false);
    addKeep.disabled = false;
    problem(fresh.message);
    adder.renew();
    return;
  }
  const begun = await posted("/api/account/passkeys/begin", {
    pass: fresh.pass,
    address: asked.shown,
    name: name === "" ? null : name,
  });
  show("adding-wait", false);
  addKeep.disabled = false;
  if (begun !== null && begun.status === 200) {
    making = { ceremony: begun.body.ceremony, options: begun.body.options, pass: fresh.pass, name, at: Date.now() };
    show("add-confirm", false);
    addMake.disabled = false;
    addSecurityKey.disabled = false;
    show("add-make", true);
    show("add-security-key", true);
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

// Both choices use the same ceremony and open their prompt within the click.
addMake.addEventListener("click", () => makePasskey(false));
addSecurityKey.addEventListener("click", () => makePasskey(true));

function setPasskeyCreationBusy(busy) {
  addMake.disabled = busy;
  addSecurityKey.disabled = busy;
  addKeep.disabled = busy;
}

function makePasskey(securityKey) {
  const used = making;
  if (used === null || addMake.disabled) {
    return;
  }
  if (Date.now() - used.at >= makingMs) {
    closeAdd();
    problem(messages.addAgain);
    return;
  }
  const browserCreate = securityKey ? window.CredentialsContainer?.prototype?.create : undefined;
  if (securityKey && typeof browserCreate !== "function") {
    problem(messages.noSecurityKey);
    return;
  }
  setPasskeyCreationBusy(true);
  problem(null);
  let creating;
  try {
    const publicKey = creationOptions(used.options);
    if (securityKey) {
      // A password manager may override the instance method. The explicit security key choice
      // goes through the browser with the server's registration options and a security key hint.
      publicKey.authenticatorSelection = { ...publicKey.authenticatorSelection, authenticatorAttachment: "cross-platform" };
      publicKey.hints = ["security-key"];
      creating = browserCreate.call(navigator.credentials, { publicKey });
    } else {
      creating = navigator.credentials.create({ publicKey });
    }
  } catch (error) {
    creating = Promise.reject(error);
  }
  made(used, creating, securityKey);
}

async function made(used, creating, securityKey) {
  let credential = null;
  let failure = null;
  try {
    credential = await creating;
  } catch (error) {
    failure = error;
  }
  if (credential === null) {
    // Not sent: the ceremony is kept for another press while it lasts.
    let message = securityKey ? messages.securityKeyNotMade : messages.notMade;
    if (failure?.name === "InvalidStateError") {
      message = messages.alreadyThere;
    } else if (failure?.name === "NotSupportedError") {
      message = securityKey ? messages.securityKeyUnsupported : messages.noPasskeys;
    }
    problem(message);
    setPasskeyCreationBusy(false);
    return;
  }
  making = null;
  show("adding-wait", true);
  const finished = await posted("/api/account/passkeys/finish", {
    pass: used.pass,
    ceremony: used.ceremony,
    credential: credentialJson(credential),
    name: used.name === "" ? null : used.name,
  });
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
    "Nothing changed: that passkey is another account's, or this account's address has changed. Use this account's passkey, or sign in again.",
  notMoved:
    "Nothing changed: the team can no longer be restored, or your sitting ended. The list shows it as it is now.",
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
      item.append(name, " is being purged, with everything in it. It can no longer be restored.");
      list.append(item);
      continue;
    }
    const said = document.createElement("span");
    said.className = "when";
    said.textContent =
      "You deleted it on " +
      shownDay(team.deletedAt) +
      ". Nobody can use it now. You can restore it until " +
      shownTime(team.purgeAfter) +
      "; after that it is purged with everything in it.";
    const restore = document.createElement("button");
    restore.type = "button";
    restore.textContent = "Restore the team";
    restore.addEventListener("click", () => askTeam(team, false));
    const purge = document.createElement("button");
    purge.type = "button";
    purge.className = "second";
    purge.textContent = "Purge it now…";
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
    ", which is being deleted. Your account can be deleted once " +
    marked.name +
    " is purged: purge it now on this page, then come back after " +
    after +
    ". Or restore it and hand it over."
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
    ? "Purge " + team.name + " now? This cannot be undone: it is purged with everything in it within the hour, and nobody can bring it back."
    : "Restore " + team.name + "? Everyone in it can use it again at once. Your passkey is asked for once more.";
  teamDo.textContent = purge ? "Purge " + team.name + " now" : "Restore " + team.name;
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

  const signed = await posted("/api/sign-in/finish", { ceremony: used.id, credential: credentialJson(credential) });
  if (signed === null || signed.status !== 200) {
    return stop(signed?.status === 400 ? messages.notSignedIn : messages.unavailable);
  }
  const fresh = signed.body.pass;
  const own = await posted("/api/account/read", { pass: fresh });
  if (own === null || own.status !== 200) {
    return stop(messages.unavailable);
  }
  if (own.body.address !== shown) {
    return stop(teamMessages.otherAccount);
  }
  hold(signed.body);

  const moved = target.purge
    ? await posted("/api/account/purge-team-now", { pass: fresh, team: target.team, name: typed })
    : await posted("/api/account/restore-team", { pass: fresh, team: target.team });
  if (moved !== null && (moved.status === 200 || moved.status === 400)) {
    show("team-moving", false);
    closeTeamQuestion();
    await read();
    if (moved.status === 200) {
      document.getElementById("team-moved").textContent = target.purge
        ? target.name + " is purged within the hour."
        : target.name + " is restored. Everyone in it can use it again.";
      show("team-moved", true);
    } else {
      problem(teamMessages.notMoved);
    }
    return;
  }
  stop(messages.unavailable);
}

function start() {
  show("retry", false);
  problem(null);
  if (held !== null) {
    read();
    return;
  }
  if (!passkeysAvailable()) {
    show("opening", false);
    problem(messages.noPasskeys);
    return;
  }
  keeper.renew();
}

document.getElementById("retry").addEventListener("click", start);
start();
