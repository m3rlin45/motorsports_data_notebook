// The account's page (#434, "The email address, and recovery"): the person signs in with a
// passkey, and the account's pass shows the account's address and what has happened to it, newest
// first; a new address can be asked for, whose link is mailed to it. No team is picked or named.
// Loaded after common.js.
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
};

// What each kind of event is called on the page; a kind not named here is shown as it is.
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
};

// The service takes a pass for five minutes; the page holds it for a little less.
const passMs = 4.5 * 60 * 1000;

let held = null; // { pass, at }: the account's pass and when it was given

function pass() {
  if (held === null || Date.now() - held.at >= passMs) {
    held = null;
  }
  return held?.pass ?? null;
}

// An assertion's ceremony; begin names no account and is never refused but by the checks every
// route has.
async function open() {
  const answer = await post("/api/sign-in/begin", {});
  if (answer.status !== 200) {
    throw new Error("begin answered " + answer.status);
  }
  return { id: answer.body.ceremony, options: answer.body.options };
}

function failed() {
  show("opening", false);
  show("ready", false);
  problem(messages.unavailable);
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

// The answer to the ceremony: the account's pass (its teams are not this page's), then the
// account read with it.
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
  held = { pass: answered.body.pass, at: Date.now() };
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
  return true;
}

function showAccount(account) {
  document.getElementById("address").textContent = account.address;
  const list = document.getElementById("events");
  list.replaceChildren();
  for (const event of account.events) {
    const kind = document.createElement("strong");
    kind.textContent = kinds[event.kind] ?? event.kind;
    const at = document.createElement("time");
    at.dateTime = event.at;
    at.textContent = new Date(event.at).toLocaleString();
    const item = document.createElement("li");
    item.append(kind, " ", at);
    if (event.detail !== null) {
      const detail = document.createElement("span");
      detail.className = "detail";
      detail.textContent = event.detail;
      item.append(detail);
    }
    list.append(item);
  }
  show("no-events", account.events.length === 0);
  show("account", true);
}

// The pass is no longer taken: it is dropped, the account hidden, and the button offered again.
function ended() {
  held = null;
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
