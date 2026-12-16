// The app's page (#434 B2, as amended by #433 ruling 83). Signed out, it offers "Sign in", which
// makes a PKCE verifier and a state, keeps them in this site's session storage and sends the
// browser to the sign-in host; /signed-in finishes it. Signed in, it shows the team, the person
// and the role, and offers "Sign out". Loaded after session.js.
//
// The page keeps the mark it loaded with and sends that one, and reloads when the kept mark is no
// longer it (watchMark): what another tab did to the session is shown by loading it afresh.
//
// Where the service has no API (production until its switch, where every /api/... is a 404) the
// page says the app is not open here and offers nothing else.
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
    "This browser cannot sign in here: signing in needs a recent browser, on a secure (https) address.",
  noStorage:
    "This browser does not let the page keep what signing in needs. Allow this site to store data, then try again.",
  unavailable: "Something went wrong on our side. Wait a minute, then try again.",
  notSignedOut: "You were not signed out: something went wrong on our side. Wait a minute, then try again.",
};

const views = ["opening", "closed", "signed-out", "signed-in", "retry"];

// The mark this page loaded with, which every request of its carries; null once it is signed out
// here. Storage is not read again for it: another tab may have changed what is kept there.
let mark = keptMark();

// The sign-in host's origin, as the server named it; set while "Sign in" is offered.
let signInHost = null;

function only(id) {
  for (const each of views) {
    show(each, each === id);
  }
  problem(null);
}

function wentWrong() {
  only("retry");
  problem(messages.unavailable);
}

function start() {
  only("opening");
  (mark === null ? signedOut() : read()).catch(wentWrong);
}

// A request with this page's mark. Where the kept mark is no longer it, nothing is sent and the
// page reloads (null): the cookie may be another session's by now.
async function send(path) {
  if (markMoved(mark)) {
    reload();
    return null;
  }
  return post(path, {}, mark);
}

// After a 401 or a sign-out: if the kept mark is still this page's, it goes and the page is signed
// out (true). If another tab has kept another, or none, since this page loaded, the answer was about
// a cookie that is not this page's session: the kept mark is left as it is and the page reloads.
function forgetThisMark() {
  if (!forgetMarkIf(mark)) {
    reload();
    return false;
  }
  mark = null;
  return true;
}

// The session this page's mark belongs to. A 404 means the service has no API at this address:
// the app is not open here, and the mark is kept.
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
  only("signed-in");
  return undefined;
}

// The signed-out view: "Sign in" where the service names a sign-in host and this browser can sign
// in; where the service has no API, only that the app is not open here.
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
  const unable = cannotSignIn();
  if (unable !== null) {
    only(null);
    return problem(unable);
  }
  signInHost = host;
  return only("signed-out");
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

// Why this browser cannot sign in here, or null. crypto.subtle exists only in a secure context
// (https, or localhost); a browser can refuse a site its storage.
function cannotSignIn() {
  if (!window.crypto?.subtle) {
    return messages.noCrypto;
  }
  try {
    void sessionStorage.length;
    void localStorage.length;
  } catch {
    return messages.noStorage;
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

// "Sign in": a verifier of 32 random bytes and a state of 16, kept for /signed-in; the challenge
// is the SHA-256 of the verifier's characters. The verifier goes nowhere but this tab's storage
// and, from /signed-in, the body of one request to this site's server.
async function signIn() {
  problem(null);
  const verifier = randomBase64Url(32);
  const state = randomBase64Url(16);
  const challenge = toBase64Url(await crypto.subtle.digest("SHA-256", new TextEncoder().encode(verifier)));
  try {
    sessionStorage.setItem(signInKey, JSON.stringify({ verifier, state }));
  } catch {
    return problem(messages.noStorage);
  }
  const fragment = new URLSearchParams({ challenge, state });
  window.location.assign(signInHost + "/#" + fragment.toString());
  return undefined;
}

// "Sign out": the server ends the sign-in at the sign-in service and clears its cookie. A 401 means
// the cookie holds no session of this page's mark; either way this page's mark goes, unless another
// tab has kept another since (forgetThisMark). Anything else leaves both, so that the person can
// try again.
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
  only("opening");
  signedOut().catch(wentWrong);
}

document.getElementById("sign-in").addEventListener("click", () => {
  signIn().catch(wentWrong);
});
document.getElementById("sign-out").addEventListener("click", signOut);
document.getElementById("retry").addEventListener("click", start);
watchMark(() => mark);
start();
