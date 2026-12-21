// What the web app's pages share (#434 B2, #433 ruling 83): their requests to the web server and
// what they keep in the browser. A page loads this file before its own script.
//
// Kept, both in the storage of this site's own origin, which no other host can write:
//   sessionStorage["inferno.sign-in"]       the PKCE verifier and the state, from the press of
//                                           "Sign in" (or the opening of an invitation's link,
//                                           /invited) until /signed-in has read them
//   localStorage["inferno.session.mark"]    the mark the server made from the session's token
// The token itself is in the __session cookie, which the server writes and no script can read.
// Every text from the server is put in as text.
//
// Every tab of the site shares the cookie and the kept mark, and another tab can sign out and in
// as another team at any moment, which changes both. So a page that shows a session sends the mark
// it loaded with, never the one kept at that moment, and reloads when the kept mark is no longer
// that one (watchMark), signed out included. The server refuses a mark that does not answer to the
// cookie and leaves the cookie alone, so a tab that has not yet noticed cannot write to the new
// session nor end it.
"use strict";

const signInKey = "inferno.sign-in";
const markKey = "inferno.session.mark";

// A request to the web server, as every route of its API takes one. The cookie travels with it
// (credentials "same-origin"); the browser adds the Origin header the server checks. The body of
// an answer other than 200 is not read: a refusal says nothing of why.
async function post(path, body, mark = null) {
  const headers = { "Content-Type": "application/json", "X-Inferno": "1" };
  if (mark !== null) {
    headers["X-Inferno-Session"] = mark;
  }
  const response = await fetch(path, {
    method: "POST",
    headers,
    body: JSON.stringify(body),
    credentials: "same-origin",
    cache: "no-store",
  });
  return { status: response.status, body: response.ok ? await response.json() : null };
}

// A mark is base64url of a SHA-256: 43 characters.
function isMark(text) {
  return typeof text === "string" && /^[A-Za-z0-9_-]{43}$/.test(text);
}

// The kept mark; null when there is none, or what is kept is not a mark (it is then removed), or
// the browser keeps nothing for this site.
function keptMark() {
  try {
    const mark = localStorage.getItem(markKey);
    if (mark !== null && !isMark(mark)) {
      localStorage.removeItem(markKey);
      return null;
    }
    return mark;
  } catch {
    return null;
  }
}

function keepMark(mark) {
  localStorage.setItem(markKey, mark);
}

// Removes the kept mark if it is still `mark`, and says whether it is gone. Another tab may have
// kept a new session's mark, or removed it, since this page loaded; what it kept is not this page's
// to remove.
function forgetMarkIf(mark) {
  if (keptMark() !== mark) {
    return false;
  }
  try {
    localStorage.removeItem(markKey);
  } catch {
    // Nothing can be kept where storage is refused, so nothing is left to remove.
  }
  return true;
}

// Whether the kept mark is no longer `mark`, the one the page loaded with: another tab has signed
// out, or in, since.
function markMoved(mark) {
  return keptMark() !== mark;
}

let reloading = false;

function reload() {
  if (!reloading) {
    reloading = true;
    window.location.reload();
  }
}

// Reloads the page whenever the kept mark is no longer `current()`, the mark of the session it
// shows (null when it shows none). Another tab's change is told at once by a "storage" event (with
// no key when the whole storage was cleared). A tab that was asleep (frozen, or in the back-forward
// cache) is told nothing, so the mark is looked at again whenever the page is shown, and before
// every request it sends with a mark (markMoved).
function watchMark(current) {
  const check = () => {
    if (markMoved(current())) {
      reload();
    }
  };
  window.addEventListener("storage", (event) => {
    if (event.key === markKey || event.key === null) {
      check();
    }
  });
  window.addEventListener("pageshow", check);
  document.addEventListener("visibilitychange", () => {
    if (document.visibilityState === "visible") {
      check();
    }
  });
}

// An origin of http or https, or null: nothing else is navigated to.
function originOf(text) {
  try {
    const url = new URL(text);
    return url.protocol === "https:" || url.protocol === "http:" ? url.origin : null;
  } catch {
    return null;
  }
}

// Why this browser cannot start a sign-in here, by the name of the page's message for it, or
// null. crypto.subtle exists only in a secure context (https, or localhost); a browser can refuse
// a site its storage.
function cannotSignIn() {
  if (!window.crypto?.subtle) {
    return "noCrypto";
  }
  try {
    void sessionStorage.length;
    void localStorage.length;
  } catch {
    return "noStorage";
  }
  return null;
}

function toBase64Url(buffer) {
  let binary = "";
  for (const byte of new Uint8Array(buffer)) {
    binary += String.fromCharCode(byte);
  }
  return btoa(binary).replace(/\+/g, "-").replace(/\//g, "_").replace(/=+$/, "");
}

function randomBase64Url(length) {
  return toBase64Url(crypto.getRandomValues(new Uint8Array(length)));
}

function viewDestination(name) {
  return name === "account" || name === "team" ? name : null;
}

async function viewBrowserBinding(mark) {
  return toBase64Url(await crypto.subtle.digest("SHA-256", new TextEncoder().encode(`inferno-view-browser-v1\n${mark}`)));
}

// A sign-in started in this tab: a verifier of 32 random bytes and a state of 16, kept for
// /signed-in; answers the challenge, the SHA-256 of the verifier's characters, and the state, for
// the sign-in host. The verifier goes nowhere but this tab's storage and, from /signed-in, the
// body of one request to this site's server. Null where the browser refuses the storage.
async function startSignIn(destination = null) {
  const verifier = randomBase64Url(32);
  const state = randomBase64Url(16);
  const challenge = toBase64Url(await crypto.subtle.digest("SHA-256", new TextEncoder().encode(verifier)));
  try {
    const open = viewDestination(destination);
    sessionStorage.setItem(signInKey, JSON.stringify(open === null ? { verifier, state } : { verifier, state, open }));
  } catch {
    return null;
  }
  return { challenge, state };
}

function show(id, visible) {
  document.getElementById(id).hidden = !visible;
}

function problem(text) {
  const element = document.getElementById("problem");
  element.textContent = text;
  element.hidden = text === null;
}
