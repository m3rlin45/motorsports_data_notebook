// The page a change of address's link opens (#434, "The email address, and recovery"): opening
// it changes nothing. One press signs in with a passkey (the sign-in page's ceremony), and the
// account's pass and the link confirm the change: the account gets the address the link was
// mailed to, and its old address is told. Loaded after common.js.
//
// The fragment is never sent to a server by the browser; it is read here, taken out of the
// address bar at once, kept in this page alone (no storage: a reload asks for the link again),
// and sent only in the body of the confirmation.
"use strict";

const messages = {
  noLink: "This page opens from the link in a mail that confirms a new address. Open the link from the mail again.",
  noPasskeys:
    "This browser cannot use a passkey. Open the link on a recent phone or computer, in its usual browser.",
  cancelled:
    "Nothing was changed: the passkey was cancelled, or took too long. Press the button to try again.",
  notSignedIn: "That passkey could not sign you in. Press the button to try again.",
  refused:
    "The address was not changed. The link may have been used, replaced by a newer one or expired, " +
    "the address may have been taken, or the passkey may be another account's than the one that asked.",
  pressAgain: "Press the button again to confirm.",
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
  show("confirming", false);
  problem(messages.unavailable);
  show("retry", true);
}

const keeper = keepCeremony({
  button: document.getElementById("confirm"),
  open,
  ready() {
    show("opening", false);
    show("confirming", true);
  },
  refused: failed,
  failed,
  ask(options) {
    return navigator.credentials.get({ publicKey: requestOptions(options) });
  },
  answer: finish,
  messages,
});

// The answer to the ceremony: the account's pass, then the change confirmed with it.
async function finish(used, credential) {
  let signedIn;
  try {
    signedIn = await post("/api/sign-in/finish", { ceremony: used.id, credential: credentialJson(credential) });
  } catch {
    problem(messages.unavailable);
    return keeper.renew();
  }
  if (signedIn.status !== 200) {
    problem(signedIn.status === 400 ? messages.notSignedIn : messages.unavailable);
    return keeper.renew();
  }
  show("confirming", false);
  show("going", true);
  let confirmed;
  try {
    confirmed = await post("/api/account/address/confirm", { pass: signedIn.body.pass, token });
  } catch {
    confirmed = null;
  }
  show("going", false);
  if (confirmed !== null && confirmed.status === 200) {
    problem(null);
    show("changed", true);
    return undefined;
  }
  show("confirming", true);
  if (confirmed !== null && confirmed.status === 400) {
    // A refusal says nothing of why: the person may press again with another passkey, or ask
    // for a new link.
    problem(messages.refused);
    show("ask-again", true);
  } else {
    problem(messages.unavailable);
  }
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
