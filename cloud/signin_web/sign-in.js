// The sign-in page (#434 B2, "The web app's session, by redirect"): the web app opens it with a
// PKCE challenge and its own state in the fragment; the person signs in with a passkey, picks a
// team where the account has more than one, and the page returns to the web app with a code that
// the app's server redeems. Loaded after common.js.
//
// The fragment is read here, taken out of the address bar at once and kept in this page alone
// (no storage: a reload asks the app to start again). The challenge goes to the service in the
// code's request; the state never does: it goes back to the web app beside the code, in the
// fragment of the address the service names.
"use strict";

const messages = {
  noPasskeys:
    "This browser cannot use a passkey. Sign in on a recent phone or computer, in its usual browser.",
  cancelled:
    "You were not signed in: the passkey was cancelled, or took too long. Press the button to try again.",
  notSignedIn: "That passkey could not sign you in. Press the button to try again.",
  notFinished: "Your sign-in did not finish. Press the button to sign in again.",
  pressAgain: "Press the button again to sign in.",
  unavailable: "Something went wrong on our side. Wait a minute, then try again.",
};

const request = readRequest();

// The app's challenge and state; null when the page was not opened by the app. The challenge is
// base64url of 32 bytes (the SHA-256 of the app's verifier), which the service holds it to as
// well: one that cannot be is not carried through a sign-in that would be refused at its end.
function readRequest() {
  const fragment = window.location.hash.slice(1);
  if (fragment !== "") {
    window.history.replaceState(null, "", window.location.pathname);
  }
  const given = new URLSearchParams(fragment);
  const challenge = given.get("challenge");
  const state = given.get("state");
  if (challenge === null || !/^[A-Za-z0-9_-]{43}$/.test(challenge) || state === null || state === "") {
    return null;
  }
  return { challenge, state };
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
    show("ready", true);
  },
  refused: failed,
  failed,
  ask(options) {
    return navigator.credentials.get({ publicKey: requestOptions(options) });
  },
  answer: finish,
  messages,
});

// The answer to the ceremony: the account's pass and its teams, or a refusal that says nothing of
// why. A refused passkey is not reported to the browser as unknown: the refusal may be the
// ceremony's or the counter's, and the browser would then drop a passkey the account holds.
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
  const { pass, teams } = answered.body;
  show("ready", false);
  if (teams.length === 0) {
    show("no-team", true);
    return undefined;
  }
  if (teams.length === 1) {
    return pick(pass, teams[0].id);
  }
  list(pass, teams);
  return undefined;
}

// The account's teams, one button each; a press picks one.
function list(pass, teams) {
  const items = document.getElementById("team-list");
  items.replaceChildren();
  for (const team of teams) {
    const name = document.createElement("strong");
    name.textContent = team.name;
    const role = document.createElement("span");
    role.className = "role";
    role.textContent = "as " + (roles[team.role] ?? team.role);
    const button = document.createElement("button");
    button.type = "button";
    button.append(name, " ", role);
    button.addEventListener("click", () => {
      for (const each of items.querySelectorAll("button")) {
        each.disabled = true;
      }
      pick(pass, team.id);
    });
    const item = document.createElement("li");
    item.append(button);
    items.append(item);
  }
  show("teams", true);
}

// The team's pass, the code for the app's challenge, and the way back to the app with the code
// and the app's state.
async function pick(pass, team) {
  show("teams", false);
  show("going", true);
  problem(null);
  try {
    const picked = await post("/api/sign-in/team", { pass, team });
    if (picked.status !== 200) {
      return again(picked.status);
    }
    const coded = await post("/api/sign-in/code", { pass: picked.body.pass, challenge: request.challenge });
    if (coded.status !== 200) {
      return again(coded.status);
    }
    const back = new URLSearchParams({ code: coded.body.code, state: request.state });
    window.location.replace(coded.body.returnTo + "#" + back.toString());
    return undefined;
  } catch {
    return again(0);
  }
}

// A step after the passkey was refused (the pass ran out, or the membership ended) or not
// answered: the person signs in again.
function again(status) {
  show("going", false);
  problem(status === 400 ? messages.notFinished : messages.unavailable);
  return keeper.renew();
}

// Opened without the app's request: the page signs nobody in and links to the app.
async function noRequest() {
  show("opening", false);
  show("no-app", true);
  const app = await webApp();
  if (app === null) {
    problem(messages.unavailable);
    show("retry", true);
    return;
  }
  const link = document.getElementById("app");
  link.href = app;
  link.hidden = false;
}

function start() {
  show("retry", false);
  problem(null);
  if (request === null) {
    noRequest();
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
