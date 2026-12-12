// The recovery page (#434, "The email address, and recovery"): the link's fragment opens a
// registration ceremony for the account the link was mailed for, the browser saves a passkey,
// and its answer removes every other passkey of the account and ends its sign-ins. Recovering
// does not sign in. Loaded after common.js.
//
// The fragment is never sent to a server by the browser; it is read here, taken out of the
// address bar at once, kept in this page alone (no storage: a reload asks for the link again),
// and sent only in the body of the two requests below.
"use strict";

const messages = {
  noLink: "This page opens from the link in a recovery mail. Open the link from the mail again.",
  noPasskeys:
    "This browser cannot save a passkey. Open the link on a recent phone or computer, in its usual browser.",
  unusable: "This link has been used, replaced by a newer one, or has expired.",
  cancelled:
    "The passkey was not saved: it was cancelled, or took too long. Press the button to try again.",
  notSaved: "The passkey could not be saved. Press the button to try again.",
  pressAgain: "Press the button again to save your passkey.",
  unavailable: "Something went wrong on our side. Wait a minute, then try again.",
};

const token = readLink();

// The link's token: what follows the "#", 32 bytes in base64url; null when there is none.
function readLink() {
  const fragment = window.location.hash.slice(1);
  if (fragment !== "") {
    window.history.replaceState(null, "", window.location.pathname);
  }
  return /^[A-Za-z0-9_-]{43}$/.test(fragment) ? fragment : null;
}

// A ceremony for the recovery, and the account's address, which the page shows; null when the
// link is refused.
async function open() {
  const answer = await post("/api/recovery/open", { token });
  if (answer.status === 400) {
    return null;
  }
  if (answer.status !== 200) {
    throw new Error("open answered " + answer.status);
  }
  document.getElementById("account").textContent = answer.body.address;
  return { id: answer.body.ceremony, options: answer.body.options };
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
    show("recovering", true);
  },
  refused() {
    show("opening", false);
    show("recovering", false);
    problem(messages.unusable);
    show("ask-again", true);
  },
  failed() {
    show("opening", false);
    problem(messages.unavailable);
    show("retry", true);
  },
  ask(options) {
    return navigator.credentials.create({ publicKey: creationOptions(options) });
  },
  answer: finish,
  messages,
});

// The answer to the ceremony: the account is recovered, or a fresh ceremony tells whether the
// link is spent or the answer was not taken.
async function finish(used, credential) {
  let answered;
  try {
    answered = await post("/api/recovery/finish", {
      token,
      ceremony: used.id,
      credential: credentialJson(credential),
    });
  } catch {
    problem(messages.unavailable);
    return keeper.renew();
  }
  if (answered.status === 200) {
    show("recovering", false);
    problem(null);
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
  if (token === null) {
    show("opening", false);
    problem(messages.noLink);
    show("ask-again", true);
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
