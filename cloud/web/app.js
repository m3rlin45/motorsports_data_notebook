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

// The mark this page loaded with, which every request of its carries; null once it is signed out
// here. Storage is not read again for it: another tab may have changed what is kept there.
let mark = keptMark();

// The sign-in host's origin, as the server named it; set while "Sign in" is offered.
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
  show("members", opensMembers.includes(role));
  only("signed-in");
  const open = destination;
  destination = null;
  if (open === "account" || (open === "team" && opensMembers.includes(role))) {
    await openSignInPage(open);
  }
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
  if (destination === "account" && signInAgain === null) {
    // A direct Account visit asked for a live session. An account without a team can still
    // verify a passkey on Account itself.
    window.location.replace(host + "/account#standalone");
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

// "Sign in": a sign-in started in this tab (startSignIn), and the sign-in host with its challenge
// and state.
async function signIn() {
  problem(null);
  const started = await startSignIn(destination);
  if (started === null) {
    return problem(messages.noStorage);
  }
  const fragment = new URLSearchParams(started);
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
watchMark(() => mark);
start();
