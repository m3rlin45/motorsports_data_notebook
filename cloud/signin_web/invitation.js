// The invitation page (#434 B2): the link's fragment opens a registration ceremony, the browser
// saves a passkey, and its answer enrols the person. Enrolling does not sign in.
//
// The fragment is never sent to a server by the browser; it is read here, taken out of the
// address bar at once, kept in this page alone (no storage: a reload asks for the link again),
// and sent only in the body of the two requests below. Every text the team wrote is put in as
// text.
"use strict";

const messages = {
  noLink:
    "This page opens from the link in your invitation. Open the link from your invitation again.",
  noPasskeys:
    "This browser cannot save a passkey. Open the link on a recent phone or computer, in its usual browser.",
  unusable:
    "This invitation link has already been used or has expired. Ask your team for a new invitation.",
  cancelled:
    "The passkey was not saved: it was cancelled, or took too long. Press the button to try again.",
  notSaved: "The passkey could not be saved. Press the button to try again.",
  pressAgain: "Press the button again to save your passkey.",
  unavailable: "Something went wrong on our side. Wait a minute, then try again.",
};

const roles = {
  owner: "the owner",
  admin: "an admin",
  engineer: "an engineer",
  driver: "a driver",
  viewer: "a viewer",
};

// The server answers a ceremony for five minutes; the page uses one for four.
const ceremonyUsableMs = 4 * 60 * 1000;

const link = readLink();
const saveButton = document.getElementById("save");

// A press calls create() with nothing awaited before it: a browser ties the passkey's dialog to
// the person's gesture, and a wait between the two can lose it. So the ceremony a press uses is
// opened ahead of the press and replaced away from one: at the start, on a timer before it goes
// stale, and after an answer the server did not take. While none is ready the button is disabled.
let ceremony = null; // the ceremony a press uses, never yet sent to the server
let opening = null; // the fresh ceremony being opened, if one is
let renewal = 0; // the timer that replaces the ceremony before it goes stale
let pressing = false; // from a press until what came of it is known

function readLink() {
  const fragment = window.location.hash.slice(1);
  if (fragment !== "") {
    window.history.replaceState(null, "", window.location.pathname);
  }
  const dot = fragment.indexOf(".");
  if (dot <= 0 || dot === fragment.length - 1) {
    return null;
  }
  return { team: fragment.slice(0, dot), token: fragment.slice(dot + 1) };
}

function show(id, visible) {
  document.getElementById(id).hidden = !visible;
}

function problem(text) {
  const element = document.getElementById("problem");
  element.textContent = text;
  element.hidden = text === null;
}

async function post(path, body) {
  const response = await fetch(path, {
    method: "POST",
    headers: { "Content-Type": "application/json", "X-Inferno": "1" },
    body: JSON.stringify(body),
    credentials: "omit",
    cache: "no-store",
  });
  return { status: response.status, body: response.ok ? await response.json() : null };
}

// A ceremony for the invitation, and what the page shows of it; null when it is refused.
async function open() {
  const answer = await post("/api/invitation/open", link);
  if (answer.status === 400) {
    return null;
  }
  if (answer.status !== 200) {
    throw new Error("open answered " + answer.status);
  }
  const shown = answer.body;
  document.getElementById("team").textContent = shown.teamName;
  document.getElementById("role").textContent = roles[shown.role] ?? shown.role;
  document.getElementById("person").textContent = shown.personName;
  document.getElementById("address").textContent = shown.address;
  return { id: shown.ceremony, options: shown.options, openedAt: Date.now() };
}

function fromBase64Url(text) {
  const base64 = text.replace(/-/g, "+").replace(/_/g, "/");
  const binary = atob(base64 + "=".repeat((4 - (base64.length % 4)) % 4));
  return Uint8Array.from(binary, (c) => c.charCodeAt(0));
}

function toBase64Url(buffer) {
  const bytes = new Uint8Array(buffer);
  let binary = "";
  for (const byte of bytes) {
    binary += String.fromCharCode(byte);
  }
  return btoa(binary).replace(/\+/g, "-").replace(/\//g, "_").replace(/=+$/, "");
}

// The options in WebAuthn's JSON form, as the browser's create() takes them.
function creationOptions(json) {
  if (typeof PublicKeyCredential.parseCreationOptionsFromJSON === "function") {
    return PublicKeyCredential.parseCreationOptionsFromJSON(json);
  }
  return {
    ...json,
    challenge: fromBase64Url(json.challenge),
    user: { ...json.user, id: fromBase64Url(json.user.id) },
    excludeCredentials: (json.excludeCredentials ?? []).map((c) => ({ ...c, id: fromBase64Url(c.id) })),
  };
}

// The credential as the browser's toJSON() writes it, made by hand where it has none.
function credentialJson(credential) {
  if (typeof credential.toJSON === "function") {
    return credential.toJSON();
  }
  const response = credential.response;
  const json = {
    id: credential.id,
    rawId: toBase64Url(credential.rawId),
    type: credential.type,
    response: {
      clientDataJSON: toBase64Url(response.clientDataJSON),
      attestationObject: toBase64Url(response.attestationObject),
    },
    clientExtensionResults: credential.getClientExtensionResults(),
  };
  if (typeof response.getTransports === "function") {
    json.response.transports = response.getTransports();
  }
  if (credential.authenticatorAttachment) {
    json.authenticatorAttachment = credential.authenticatorAttachment;
  }
  return json;
}

// A passkey the browser saved for an answer that was refused is not an account's: the browser is
// told so where it can be, so that it does not offer it at sign-in.
function forget(credential, options) {
  if (typeof PublicKeyCredential.signalUnknownCredential === "function") {
    PublicKeyCredential.signalUnknownCredential({ rpId: options.rp.id, credentialId: credential.id }).catch(() => {});
  }
}

function stale(held) {
  return Date.now() - held.openedAt >= ceremonyUsableMs;
}

// Opens a fresh ceremony in place of the one held, unless one is being opened already.
function renew() {
  opening ??= replace().finally(() => {
    opening = null;
  });
  return opening;
}

async function replace() {
  clearTimeout(renewal);
  ceremony = null;
  saveButton.disabled = true;
  let fresh;
  try {
    fresh = await open();
  } catch {
    show("opening", false);
    problem(messages.unavailable);
    show("retry", true);
    return;
  }
  show("opening", false);
  if (fresh === null) {
    show("invited", false);
    problem(messages.unusable);
    return;
  }
  ceremony = fresh;
  show("invited", true);
  saveButton.disabled = false;
  // While a press is under way the timer leaves its ceremony alone: one that went stale while
  // its dialog was open is replaced when the press ends without sending it.
  renewal = setTimeout(() => {
    if (!pressing) {
      renew();
    }
  }, ceremonyUsableMs);
}

// The button's press: create() is called here, before anything is awaited.
function press() {
  if (pressing) {
    return;
  }
  if (ceremony === null || stale(ceremony)) {
    // None ready, which the timer and the disabled button should prevent (a page left in the
    // background can run its timer late): a fresh one is opened, and the person presses again
    // rather than the dialog opening after a wait.
    problem(messages.pressAgain);
    renew();
    return;
  }
  const used = ceremony;
  pressing = true;
  saveButton.disabled = true;
  problem(null);
  let creating;
  try {
    creating = navigator.credentials.create({ publicKey: creationOptions(used.options) });
  } catch (error) {
    creating = Promise.reject(error);
  }
  settle(used, creating).finally(() => {
    pressing = false;
  });
}

// What came of the dialog, and the server's answer to it.
async function settle(used, creating) {
  let credential = null;
  let failure = null;
  try {
    credential = await creating;
  } catch (error) {
    failure = error;
  }
  if (credential === null) {
    // Cancelled or failed: never sent, so the ceremony is kept for the next press, unless it went
    // stale while the dialog was open.
    problem(failure?.name === "NotSupportedError" ? messages.noPasskeys : messages.cancelled);
    if (stale(used)) {
      return renew();
    }
    saveButton.disabled = false;
    return undefined;
  }

  // Sent: a ceremony is answered once, whatever comes of it.
  clearTimeout(renewal);
  ceremony = null;
  let answered;
  try {
    answered = await post("/api/invitation/accept", {
      team: link.team,
      token: link.token,
      ceremony: used.id,
      credential: credentialJson(credential),
    });
  } catch {
    problem(messages.unavailable);
    return renew();
  }
  if (answered.status === 200) {
    show("invited", false);
    show("saved", true);
    return undefined;
  }
  if (answered.status !== 400) {
    problem(messages.unavailable);
    return renew();
  }

  // Refused: the invitation is gone, or the answer was not taken. A fresh ceremony tells which.
  forget(credential, used.options);
  problem(messages.notSaved);
  return renew();
}

function start() {
  show("retry", false);
  problem(null);
  if (link === null) {
    show("opening", false);
    problem(messages.noLink);
    return;
  }
  if (!window.PublicKeyCredential || !navigator.credentials) {
    show("opening", false);
    problem(messages.noPasskeys);
    return;
  }
  renew();
}

saveButton.addEventListener("click", press);
document.getElementById("retry").addEventListener("click", start);
start();
