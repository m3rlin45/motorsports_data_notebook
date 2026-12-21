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
  noLink: "Open the link from your verification email.",
  noPasskeys:
    "This browser cannot use a passkey. Open the link in another browser or on another device.",
  cancelled:
    "Passkey verification was canceled or timed out. Try confirming again.",
  notSignedIn: "We couldn't verify that passkey. Try confirming again.",
  refused:
    "We couldn't change your email address. Request a new link and confirm " +
    "with a passkey for the account that requested it.",
  pressAgain: "Select Confirm with a passkey again.",
  unavailable: "The service is temporarily unavailable. Try again in a minute.",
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

// An assertion's ceremony (openSignIn, common.js): busy where the instance's limit on begins
// turned it away.
const open = openSignIn;

function failed(error) {
  show("opening", false);
  show("confirming", false);
  problem(beginFailure(error, messages.unavailable));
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
    show("ask-again", false);
    show("account", true);
    return undefined;
  }
  show("confirming", true);
  if (confirmed !== null && confirmed.status === 400) {
    // A refusal says nothing of why: the person may press again with another passkey, or ask
    // for a new link.
    problem(messages.refused);
    offerNewLink();
  } else {
    problem(messages.unavailable);
  }
  return keeper.renew();
}

function offerNewLink() {
  show("ask-again", true);
  show("account", false);
}

function start() {
  show("retry", false);
  problem(null);
  if (token === null) {
    show("opening", false);
    problem(messages.noLink);
    offerNewLink();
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
