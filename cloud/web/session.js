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
async function post(path, body, mark = null, signal = undefined) {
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
    signal,
  });
  if (response.ok && path === "/api/telemetry") {
    return { status: response.status, body: await response.text() };
  }
  return { status: response.status, body: response.ok ? await response.json() : null };
}

function isMark(text) {
  return typeof text === "string" && /^[A-Za-z0-9_-]{43}$/.test(text);
}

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

// Changing authentication invalidates cached race-day access. Isolated pending
// operations remain available only after a fresh membership check.
function forgetRaceView() {
  localStorage.removeItem("inferno.race.snapshot");
  localStorage.setItem("inferno.race.access", String(Date.now()));
}

function keepMark(mark) {
  forgetRaceView();
  localStorage.setItem(markKey, mark);
}

function forgetMarkIf(mark) {
  if (keptMark() !== mark) {
    return false;
  }
  try {
    forgetRaceView();
    localStorage.removeItem(markKey);
  } catch {
  }
  return true;
}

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

function watchMark(current, beforeReload = () => {}) {
  const check = () => {
    if (markMoved(current())) {
      beforeReload();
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

function originOf(text) {
  try {
    const url = new URL(text);
    return url.protocol === "https:" || url.protocol === "http:" ? url.origin : null;
  } catch {
    return null;
  }
}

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
  return name === "account" || name === "login-history" || name === "team" || name === "restore-files" ? name : null;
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
