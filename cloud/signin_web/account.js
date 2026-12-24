"use strict";

const messages = {
  noPasskeys:
    "Passkeys are unavailable here. Try another browser or device.",
  cancelled:
    "Passkey verification was canceled or timed out. Try again.",
  notSignedIn: "We couldn't verify that passkey. Try signing in again.",
  pressAgain: "Select Verify identity and sign in again.",
  ended: "Your session expired. Sign in again to continue.",
  empty: "Enter your new email address.",
  notAnAddress: "Check the email address and try again.",
  busy: "We can't send a link right now. Try again in a moment.",
  unavailable: "The service is temporarily unavailable. Try again in a minute.",
  ownsTeam:
    "Transfer ownership of every team you own before deleting your account.",
  notDeleted: "We couldn't delete your account. Sign in again to continue.",
};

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

function hold({ pass, account = null, teams = [] }) {
  held = { pass, account, at: Date.now() };
  rememberTeams(teams);
}

function pass() {
  if (held === null || Date.now() - held.at >= passMs) {
    held = null;
  }
  return held?.pass ?? null;
}

function failed(error) {
  show("opening", false);
  show("ready", false);
  problem(beginFailure(error, messages.unavailable));
  show("retry", true);
}

const keeper = keepCeremony({
  button: document.getElementById("sign-in"),
  open: openSignIn,
  ready() {
    show("opening", false);
    show("ready", held === null);
  },
  refused: failed,
  failed,
  answer: finish,
  messages,
});

async function finish(used, credential) {
  const answered = await finishSignIn(used, credential);
  if (answered?.status !== 200) {
    problem(answered?.status === 400 ? messages.notSignedIn : messages.unavailable);
    return keeper.renew();
  }
  hold(answered.body);
  show("ready", false);
  return read();
}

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
  accountId = account.account ?? held?.account ?? null;
  if (account.teams !== undefined) {
    rememberTeams(account.teams);
  }
  document.getElementById("address").textContent = account.address;
  showEvents(account.events, account.moreEvents);
  showPasskeys(account.passkeys ?? []);
  show("opening", false);
  show("ready", false);
  show("account", true);
}

function eventItem(event) {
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
  return item;
}

const olderButton = document.getElementById("events-more");
let listed = { last: null }; // the list as drawn: each redraw makes a new one, and drops an answer for the one before

function showEvents(events, more = false) {
  listed = { last: events.at(-1)?.id ?? null };
  document.getElementById("events").replaceChildren(...events.map(eventItem));
  show("no-events", events.length === 0);
  show("events-more", more);
  olderButton.setAttribute("aria-disabled", "false");
}

// The button stays enabled for the browser while it waits, so that it keeps the keyboard's focus.
async function readOlder() {
  if (olderButton.getAttribute("aria-disabled") === "true") {
    return;
  }
  const target = listed;
  const view = activeView;
  const current = view === null ? pass() : null;
  problem(null);
  if (view === null && current === null) {
    ended();
    return;
  }
  olderButton.setAttribute("aria-disabled", "true");
  const answered = view === null
    ? await posted("/api/account/events", { pass: current, before: target.last })
    : await readView(view, "/api/view/events", { before: target.last });
  if (listed !== target) {
    return;
  }
  olderButton.setAttribute("aria-disabled", "false");
  if (view === null && answered?.status === 400) {
    ended();
    return;
  }
  if (answered?.status !== 200) {
    problem(messages.unavailable);
    return;
  }
  const { entries, more } = answered.body;
  const items = entries.map(eventItem);
  target.last = entries.at(-1)?.id ?? target.last;
  document.getElementById("events").append(...items);
  if (items.length > 0 && document.activeElement === olderButton) {
    items[0].setAttribute("tabindex", "-1");
    items[0].focus({ preventScroll: true });
  }
  show("events-more", more);
}

olderButton.addEventListener("click", readOlder);

// Recheck without redrawing the form, including when the native passkey prompt yields focus.
function viewAccount(view) {
  return readView(view, "/api/view/account");
}

async function readView(view, path, more = {}) {
  if (view !== activeView || !sameView(view)) {
    viewEnded(view);
    return null;
  }
  const answered = await posted(path, { ...view, ...more });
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
  if (deletion !== null) {
    closeQuestion();
  }
  if (chosen !== null) {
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
let addressDraft = null;

// Capture the reviewed form before opening the browser prompt. It can outlive either the form
// or the signed-in view, so both must still match before an action can use the fresh pass.
function verifyChange({
  button, draft, value = () => undefined, check, beforeAsk, answer, busy,
  report = problem, retryLabel, pressAgain = "Select the button again to verify.", renewStandalone = true,
}) {
  let pending = null;
  const verifier = keepCeremony({
    button,
    open: openSignIn,
    isCurrent: () => draft() !== null && sameAccountView(activeView),
    ready() {},
    refused() {
      report(messages.unavailable);
    },
    failed(error) {
      report(beginFailure(error, messages.unavailable));
    },
    check,
    beforeAsk() {
      const target = draft();
      const typed = value();
      const view = activeView;
      const account = accountId;
      const shown = displayedAddress();
      const attempt = {
        target, typed, view, account, shown,
        sameDraft() {
          return pending === attempt && draft() === target && view === activeView &&
            account === accountId && shown === displayedAddress() && sameAccountView(view);
        },
        current() {
          return attempt.sameDraft() && value() === typed;
        },
      };
      pending = attempt;
      beforeAsk?.();
    },
    busy(active) {
      if (!active) {
        pending = null;
      }
      busy?.(active);
    },
    async answer(used, credential) {
      const attempt = pending;
      const fresh = attempt?.current() ? await taken(used, credential, attempt, renewStandalone) : null;
      if (fresh !== null && attempt.current()) {
        return answer(fresh, attempt);
      }
      if (attempt?.sameDraft()) {
        verifier.renew();
      }
    },
    report,
    get retryLabel() {
      return typeof retryLabel === "function" ? retryLabel() : retryLabel;
    },
    messages: { ...messages, pressAgain },
  });
  return verifier;
}

function displayedAddress() {
  return document.getElementById("address").textContent;
}

const addressVerifier = verifyChange({
  button: askButton,
  draft: () => addressDraft,
  value: () => input.value.trim(),
  check: () => input.value.trim() === "" ? messages.empty : null,
  answer: ask,
  busy: setAddressBusy,
});

function setAddressBusy(busy) {
  input.disabled = busy;
  cancelEmailButton.disabled = busy;
  changeEmailButton.setAttribute("aria-disabled", String(busy));
  if (!busy) {
    show("sending", false);
  }
}

function closeAddressForm(returnFocus = false) {
  if (addressDraft === null) {
    return;
  }
  addressDraft = null;
  input.value = "";
  changeEmailButton.setAttribute("aria-expanded", "false");
  show("asking", false);
  addressVerifier.reset();
  if (returnFocus) {
    changeEmailButton.focus?.();
  }
}

changeEmailButton.addEventListener("click", () => {
  if (input.disabled) {
    return;
  }
  if (addressDraft !== null) {
    closeAddressForm(true);
    return;
  }
  addressDraft = {};
  changeEmailButton.setAttribute("aria-expanded", "true");
  show("asked", false);
  show("asking", true);
  input.focus?.();
  addressVerifier.renew();
});

cancelEmailButton.addEventListener("click", () => {
  if (!input.disabled) {
    closeAddressForm(true);
  }
});

// A new address asked for. The service answers the same whatever the address and whatever it
// did, so the page says one thing; a refusal is a malformed address or a pass no longer taken,
// which the account read again tells apart.
async function ask(fresh, attempt) {
  show("asked", false);
  show("sending", fresh.pass !== undefined);
  const answered = fresh.pass === undefined ? null : await posted("/api/account/address/ask", {
    pass: fresh.pass, address: attempt.typed,
  });
  if (!attempt.current()) {
    return;
  }
  if (answered?.status === 200) {
    closeAddressForm(true);
    showEvents(fresh.read.events, fresh.read.moreEvents);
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
  if (event.key === "Enter" && addressDraft !== null && !input.disabled) {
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

let deletion = null;

const leaver = verifyChange({
  button: doButton,
  draft: () => deletion,
  value: () => wordInput.value.trim(),
  check: () => wordInput.value.trim() === word ? null : "Type delete to continue.",
  busy(busy) {
    keepButton.disabled = busy;
    wordInput.disabled = busy;
    if (!busy) {
      show("deleting", false);
    }
  },
  answer: leave,
  retryLabel: "Try another device to delete my account",
});

function closeQuestion() {
  deletion = null;
  leaver.reset();
  wordInput.value = "";
  show("leave-question", false);
  show("leave-do", false);
  show("leaving", true);
  show("leave", true);
  leaveButton.focus?.();
}

leaveButton.addEventListener("click", () => {
  if (deletion !== null) {
    return;
  }
  deletion = {};
  problem(null);
  wordInput.value = "";
  show("leave", false);
  show("leave-do", false);
  show("leave-question", true);
  keepButton.disabled = false;
  keepButton.focus?.();
  leaver.renew();
});

keepButton.addEventListener("click", () => {
  if (!keepButton.disabled) {
    closeQuestion();
  }
});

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

async function leave(fresh, attempt) {
  const { view, typed, shown } = attempt;
  if (fresh.pass === undefined) {
    problem(fresh.message);
    leaver.renew();
    return;
  }

  show("deleting", true);
  const deleted = await posted("/api/account/delete", { pass: fresh.pass, address: shown, confirmation: typed });
  if (!attempt.current()) {
    return;
  }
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
    problem(ownsTeamMessage());
    closeQuestion();
    return;
  }
  if (deleted !== null && deleted.status === 400) {
    closeQuestion();
    ended(view !== null);
    problem(messages.notDeleted);
    return;
  }
  problem(messages.unavailable);
  leaver.renew();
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

async function taken(used, credential, attempt, renewStandalone) {
  const { view, account, shown } = attempt;
  if (view === null && reconnect) {
    return { message: messages.ended };
  }
  if (view === null && pass() === null) {
    ended();
    return { message: messages.ended };
  }
  const signed = await finishSignIn(used, credential);
  if (!attempt.current()) {
    return { message: messages.ended };
  }
  if (signed?.status !== 200) {
    return { message: signed?.status === 400 ? messages.notSignedIn : messages.unavailable };
  }
  const fresh = signed.body.pass;
  if ((account !== null || view !== null) && signed.body.account !== account) {
    return { message: messages.otherPasskey };
  }
  if (view !== null) {
    const current = await viewAccount(view);
    if (current === null) {
      return { message: messages.ended };
    }
    if (current.status !== 200) {
      return { message: messages.unavailable };
    }
    if (account === null || current.body.account !== account || current.body.address !== shown) {
      return { message: messages.otherPasskey };
    }
    return { pass: fresh, read: current.body };
  }
  const own = await posted("/api/account/read", { pass: fresh });
  if (!attempt.current()) {
    return { message: messages.ended };
  }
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
  if (renewStandalone) {
    hold(signed.body);
  }
  return { pass: fresh, read: own.body, teams: signed.body.teams };
}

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


const renameInput = document.getElementById("rename-name");
const renameButton = document.getElementById("rename-do");
const renameKeep = document.getElementById("rename-keep");
let renaming = null; // the passkey being named
const renameVerifier = verifyChange({
  button: renameButton,
  draft: () => renaming,
  value: () => keptName(renameInput.value),
  check() {
    const name = keptName(renameInput.value);
    return name === null ? messages.badName : name === "" ? messages.noName : null;
  },
  busy(busy) {
    renameInput.disabled = busy;
    renameKeep.disabled = busy;
  },
  answer: rename,
});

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
    renameVerifier.reset();
  }
  renameInput.value = "";
  show("renaming", false);
}

async function rename(fresh, attempt) {
  if (fresh.pass === undefined) {
    problem(fresh.message);
    renameVerifier.renew();
    return;
  }
  const answered = await posted("/api/account/passkeys/rename", {
    pass: fresh.pass, passkey: attempt.target.id, name: attempt.typed,
  });
  if (!attempt.current()) {
    return;
  }
  if (answered !== null && answered.status === 200) {
    closeRename();
    showPasskeys(answered.body.passkeys);
    showEvents(fresh.read.events, fresh.read.moreEvents);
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

renameKeep.addEventListener("click", () => {
  if (!renameKeep.disabled) {
    closeRename();
  }
});
renameInput.addEventListener("keydown", (event) => {
  if (event.key === "Enter") {
    event.preventDefault();
    renameVerifier.press();
  }
});


const removeButton = document.getElementById("remove-do");
const removeKeep = document.getElementById("remove-keep");
let removing = null;

const remover = verifyChange({
  button: removeButton,
  draft: () => removing,
  busy(busy) {
    removeKeep.disabled = busy;
    if (!busy) {
      show("removing-wait", false);
    }
  },
  answer: removeIt,
  retryLabel: "Try another device to remove this passkey",
});

function openRemove(passkey) {
  closeQuestions();
  said(null);
  if (passkeys.length <= 1) {
    problem(messages.lastPasskey);
    return;
  }
  removing = passkey;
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
  remover.reset();
  show("removing", false);
}

async function removeIt(fresh, attempt) {
  const { view } = attempt;
  if (fresh.pass === undefined) {
    problem(fresh.message);
    remover.renew();
    return;
  }
  show("removing-wait", true);
  const answered = await posted("/api/account/passkeys/remove", { pass: fresh.pass, passkey: attempt.target.id });
  if (!attempt.current()) {
    return;
  }
  closeRemove();
  if (answered !== null && answered.status === 200) {
    if (answered.body.removed === true && view !== null) {
      forgetView(view);
      ended(true);
      problem(messages.removed);
      return;
    }
    showPasskeys(answered.body.passkeys);
    showEvents(answered.body.events ?? [], answered.body.moreEvents);
    if (answered.body.removed === true) {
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

removeKeep.addEventListener("click", () => {
  if (!removeKeep.disabled) {
    closeRemove();
  }
});


const addName = document.getElementById("add-name");
const addButton = document.getElementById("add");
const addReview = document.getElementById("add-review");
const addPopup = document.getElementById("add-popup");
const addReviewedName = document.getElementById("add-reviewed-name");
const addVerifiedName = document.getElementById("add-verified-name");
const addConfirm = document.getElementById("add-confirm");
const addMake = document.getElementById("add-make");
const addKeep = document.getElementById("add-keep");
let adding = null; // null name while editing, validated name while creating
let making = null; // the new passkey's ceremony and whether to use the browser's device chooser

const adder = verifyChange({
  button: addConfirm,
  draft: () => adding?.name != null && making === null ? adding : null,
  value: () => adding?.name,
  check: () => addPopup.open ? null : messages.ended,
  report: showAddRetry,
  busy(busy) {
    addButton.disabled = busy;
    addKeep.disabled = busy;
    show("adding-wait", busy);
    if (!busy && adding?.name != null && making === null && !addPopup.open) {
      const message = document.getElementById("add-retry").textContent;
      showAddRetry(null);
      openAddPopup(message || null);
    }
  },
  beforeAsk() {
    addPopup.close();
  },
  answer: beginAdding,
  pressAgain: "Select Verify identity again.",
  renewStandalone: false,
});

addButton.addEventListener("click", () => {
  if (addButton.disabled || !sameAccountView(activeView)) {
    return;
  }
  closeQuestions();
  said(null);
  adding = { name: null };
  making = null;
  addName.value = "";
  addKeep.disabled = false;
  show("add", false);
  show("add-draft", true);
  show("add-creation", false);
  show("add-keep", true);
  show("add-question", true);
  addName.focus?.();
});

addReview.addEventListener("click", () => {
  if (adding === null || adding.name !== null || !sameAccountView(activeView)) {
    return;
  }
  const name = keptName(addName.value);
  if (name === null) {
    showAddRetry(messages.badName);
    addName.focus?.();
    return;
  }
  adding.name = name;
  addReviewedName.textContent = name || "Unnamed passkey";
  showAddRetry(null);
  show("add-draft", false);
  adder.renew();
  openAddPopup();
});

function openAddPopup(message = null) {
  show("add-keep", false);
  addPopup.show();
  showAddRetry(message);
  (addConfirm.disabled ? addReviewedName : addConfirm).focus?.();
}

function closeAdd() {
  if (adding === null) {
    return;
  }
  adding = null;
  making = null;
  if (addPopup.open) {
    showAddRetry(null);
    addPopup.close();
  }
  adder.reset();
  showAddRetry(null);
  addName.value = "";
  addReviewedName.textContent = "";
  addVerifiedName.textContent = "";
  show("add-question", false);
  show("adding-wait", false);
  show("add", true);
}

function editAddName() {
  showAddRetry(null);
  if (addPopup.open) {
    addPopup.close();
  }
  adding.name = null;
  making = null;
  adder.reset();
  show("add-creation", false);
  show("add-draft", true);
  show("add-keep", true);
  addName.focus?.();
}

document.getElementById("add-popup-cancel").addEventListener("click", () => {
  if (addPopup.open) {
    editAddName();
  }
});
addPopup.addEventListener("cancel", (event) => {
  event.preventDefault();
  if (addPopup.open) {
    editAddName();
  }
});
document.addEventListener("keydown", (event) => {
  if (event.key === "Escape" && addPopup.open) {
    event.preventDefault();
    editAddName();
  }
});

addKeep.addEventListener("click", () => {
  if (adding === null || addKeep.disabled) {
    return;
  }
  if (adding.name === null) {
    closeAdd();
    addButton.focus?.();
  } else {
    editAddName();
  }
});

async function beginAdding(fresh, attempt) {
  const { typed: name, view, shown } = attempt;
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
    address: shown,
    name: name === "" ? null : name,
  });
  if (!attempt.current()) {
    return;
  }
  if (begun !== null && begun.status === 200) {
    making = { ceremony: begun.body.ceremony, options: begun.body.options, pass: fresh.pass, teams: fresh.teams, name, view, at: Date.now(), anotherDevice: false };
    addVerifiedName.textContent = name || "Unnamed passkey";
    show("add-creation", true);
    show("add-keep", true);
    addMake.textContent = "Add key";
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
  const id = addPopup.open ? "add-popup-problem" : "add-retry";
  document.getElementById(id).textContent = message ?? "";
  show(id, message !== null);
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
  show("adding-wait", true);
  if (used.view !== null) {
    const current = await viewAccount(used.view);
    if (current?.status !== 200 || making !== used) {
      if (making === used) {
        closeAdd();
      }
      problem(messages.notSaved);
      return;
    }
  }
  const finished = await posted("/api/account/passkeys/finish", {
    pass: used.pass,
    ceremony: used.ceremony,
    credential: credentialJson(credential),
    name: used.name === "" ? null : used.name,
  });
  if (making !== used || !sameAccountView(used.view)) {
    return;
  }
  if (used.view === null) {
    hold(used);
  }
  closeAdd();
  if (finished !== null && finished.status === 200) {
    showPasskeys(finished.body.passkeys);
    said(messages.added);
    await read();
    return;
  }
  const going = finished !== null && finished.status === 400 ? await read() : true;
  problem(going ? messages.notSaved : `${messages.notSaved} ${messages.ended}`);
}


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

function restorable(team) {
  return team.status === "deleted" && Date.parse(team.purgeAfter) > Date.now();
}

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

const mover = verifyChange({
  button: teamDo,
  draft: () => chosen,
  value: () => teamName.value,
  check: () => chosen?.purge && teamName.value !== chosen.name
    ? "Type the team’s name to continue." : null,
  busy(busy) {
    teamKeep.disabled = busy;
    teamName.disabled = busy;
    if (!busy) {
      show("team-moving", false);
    }
  },
  answer: moveTeam,
  retryLabel: () => chosen?.purge
    ? "Try another device to permanently delete this team"
    : "Try another device to restore this team",
});

function askTeam(team, purge) {
  if (chosen !== null) {
    return;
  }
  chosen = { team: team.team, name: team.name, purge };
  problem(null);
  show("team-moved", false);
  teamName.value = "";
  document.getElementById("team-question-text").textContent = purge
    ? "Permanently delete " + team.name + "? The team and all its data will be deleted within an hour. This action is irreversible."
    : "Restore " + team.name + "? Members will regain access immediately.";
  teamDo.textContent = purge ? "Verify identity and permanently delete " + team.name : "Verify identity and restore " + team.name;
  show("team-name-label", purge);
  show("team-name", purge);
  show("team-do", !purge);
  show("deleting-list", false);
  show("team-question", true);
  teamKeep.disabled = false;
  mover.renew();
}

function closeTeamQuestion() {
  chosen = null;
  mover.reset();
  teamName.value = "";
  show("team-question", false);
  show("team-do", false);
  show("deleting-list", true);
}

teamKeep.addEventListener("click", () => {
  if (!teamKeep.disabled) {
    closeTeamQuestion();
  }
});
teamName.addEventListener("input", () => {
  show("team-do", chosen !== null && teamName.value === chosen.name);
});

async function moveTeam(fresh, attempt) {
  const { target, typed } = attempt;
  const stop = (message) => {
    problem(message);
    mover.renew();
  };

  if (fresh.pass === undefined) {
    return stop(fresh.message === messages.otherPasskey ? teamMessages.otherAccount : fresh.message);
  }

  show("team-moving", true);
  const moved = target.purge
    ? await posted("/api/account/purge-team-now", { pass: fresh.pass, team: target.team, name: typed })
    : await posted("/api/account/restore-team", { pass: fresh.pass, team: target.team });
  if (!attempt.current()) {
    return;
  }
  if (moved !== null && (moved.status === 200 || moved.status === 400)) {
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
