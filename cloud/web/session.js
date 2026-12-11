// What the web app's pages share (#434 B2, #433 ruling 83): their requests to the web server and
// what they keep in the browser. A page loads this file before its own script.
//
// Kept, both in the storage of this site's own origin, which no other host can write:
//   sessionStorage["inferno.sign-in"]       the PKCE verifier and the state, from the press of
//                                           "Sign in" until /signed-in has read them
//   localStorage["inferno.session.mark"]    the mark the server made from the session's token,
//                                           sent with every signed-in request
// The token itself is in the __session cookie, which the server writes and no script can read.
// Every text from the server is put in as text.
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

function forgetMark() {
  try {
    localStorage.removeItem(markKey);
  } catch {
    // Nothing can be kept where storage is refused, so nothing is left to remove.
  }
}

function show(id, visible) {
  document.getElementById(id).hidden = !visible;
}

function problem(text) {
  const element = document.getElementById("problem");
  element.textContent = text;
  element.hidden = text === null;
}
