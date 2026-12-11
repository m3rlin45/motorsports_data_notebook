// The invitation page (#434 B2): the link's fragment opens a registration ceremony, the browser
// saves a passkey, and its answer enrols the person. Enrolling does not sign in. Loaded after
// common.js.
//
// The fragment is never sent to a server by the browser; it is read here, taken out of the
// address bar at once, kept in this page alone (no storage: a reload asks for the link again),
// and sent only in the body of the two requests below.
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

const link = readLink();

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
  return { id: shown.ceremony, options: shown.options };
}

// A passkey the browser saved for an answer that was refused is not an account's: the browser is
// told so where it can be, so that it does not offer it at sign-in.
function forget(credential, options) {
  if (typeof PublicKeyCredential.signalUnknownCredential === "function") {
    PublicKeyCredential.signalUnknownCredential({ rpId: options.rp.id, credentialId: credential.id }).catch(() => {});
  }
}

const keeper = keepCeremony({
  button: document.getElementById("save"),
  open,
  ready() {
    show("opening", false);
    show("invited", true);
  },
  refused() {
    show("opening", false);
    show("invited", false);
    problem(messages.unusable);
  },
  failed() {
    show("opening", false);
    problem(messages.unavailable);
    show("retry", true);
  },
  ask(options) {
    return navigator.credentials.create({ publicKey: creationOptions(options) });
  },
  answer: accept,
  messages,
});

// The answer to the ceremony: the person is enrolled, or a fresh ceremony tells whether the
// invitation is gone or the answer was not taken.
async function accept(used, credential) {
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
    return keeper.renew();
  }
  if (answered.status === 200) {
    show("invited", false);
    show("saved", true);
    // Sign-in starts at the web app: the link goes there where the service says where it is,
    // and to this host's own sign-in page, which links to it, where it does not.
    const app = await webApp();
    if (app !== null) {
      document.getElementById("app").href = app;
    }
    return undefined;
  }
  if (answered.status !== 400) {
    problem(messages.unavailable);
    return keeper.renew();
  }
  forget(credential, used.options);
  problem(messages.notSaved);
  return keeper.renew();
}

function start() {
  show("retry", false);
  problem(null);
  if (link === null) {
    show("opening", false);
    problem(messages.noLink);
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
