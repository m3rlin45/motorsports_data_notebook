// The sign-in page (#434 B2, "The web app's session, by redirect"): the web app opens it with a
// PKCE challenge and its own state in the fragment; the page asks for the passkey by itself, once,
// so the press of "Sign in" in the app is the only one; the person picks a team where the account
// has more than one, and the page returns to the web app with a code that the app's server redeems.
// Loaded after common.js.
//
// The fragment is read here, taken out of the address bar at once and kept in this page alone
// (no storage: a reload asks the app to start again). The challenge goes to the service in the
// code's request; the state never does: it goes back to the web app beside the code, in the
// fragment of the address the service names.
"use strict";

const messages = {
  noPasskeys:
    "Passkeys are unavailable here. Try another browser or device.",
  cancelled:
    "The passkey prompt didn't open, was closed or timed out. Try again.",
  notSignedIn: "We couldn't verify that passkey. Try again.",
  notFinished: "We couldn't finish signing you in. Try again.",
  pressAgain: "Select Sign in again.",
  unavailable: "The service is temporarily unavailable. Try again in a minute.",
};

const request = readRequest();

function readRequest() {
  const fragment = window.location.hash.slice(1);
  if (fragment !== "") {
    window.history.replaceState(null, "", window.location.pathname);
  }
  return appRequest(new URLSearchParams(fragment));
}

const open = openSignIn;

// The first ceremony asks for the passkey with no press here, and no later one does. The browser
// refuses a page that is hidden or has no focus, so there the button is left to the person, as it
// is on a page left before the ceremony was ready, which the browser may bring back.
let asksItself = true;
window.addEventListener("pagehide", () => {
  asksItself = false;
});

function failed(error) {
  asksItself = false;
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
    show("ready", true);
    const asks = asksItself && document.visibilityState === "visible" && document.hasFocus();
    asksItself = false;
    if (asks) {
      keeper.press();
    }
  },
  refused: failed,
  failed,
  answer: finish,
  words: ["sign in", "Signing in…"],
  messages,
});

async function finish(used, credential, attempt) {
  const answered = await finishSignIn(used, credential);
  if (!attempt.current()) {
    return undefined;
  }
  if (answered?.status !== 200) {
    problem(answered?.status === 400 ? messages.notSignedIn : messages.unavailable);
    return keeper.renew();
  }
  attempt.accept();
  const { pass, teams, deleting } = answered.body;
  show("ready", false);
  if (teams.length === 0 && deleting.length === 0) {
    show("no-team", true);
    return undefined;
  }
  if (teams.length === 1 && deleting.length === 0) {
    return pick(pass, teams[0].id);
  }
  list(pass, teams, deleting);
  return undefined;
}

function list(pass, teams, deleting) {
  const items = document.getElementById("team-list");
  items.replaceChildren();
  document.getElementById("teams-question").hidden = teams.length === 0;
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
  for (const team of deleting) {
    const name = document.createElement("strong");
    name.textContent = team.name;
    const item = document.createElement("li");
    item.className = "deleting";
    if (team.own) {
      const link = document.createElement("a");
      link.href = "/account";
      link.textContent = "Restore team";
      item.append(name, " is scheduled for deletion. ", link);
    } else {
      item.append(name, " is scheduled for deletion by its owner.");
    }
    items.append(item);
  }
  show("teams", true);
}

async function pick(pass, team) {
  show("teams", false);
  show("going", true);
  problem(null);
  const status = await backToApp(pass, team, request);
  return status === 200 ? undefined : again(status);
}

function again(status) {
  show("going", false);
  problem(status === 400 ? messages.notFinished : messages.unavailable);
  return keeper.renew();
}

async function noRequest() {
  show("opening", false);
  show("no-app", true);
  if (!(await showAppLink("app"))) {
    problem(messages.unavailable);
    show("retry", true);
  }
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
if (request !== null) {
  showAppLink("app");
}
