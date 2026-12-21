// The page an invitation's link opens (#434 B2, B7; #433 rulings 88 and 101): the link carries
// the team and the invitation's token after the #. The page starts a sign-in in this tab as "Sign
// in" does (startSignIn: a verifier and a state kept for /signed-in) and sends the browser on to
// the sign-in host's invitation page with the invitation, the challenge and the state in the
// fragment. The person enrols there and comes back to /signed-in with a code, which finishes it as
// any sign-in. Loaded after session.js.
//
// The fragment is read here and taken out of the address bar before anything else happens. The
// invitation is held in this page's memory alone and goes nowhere but the fragment of that one
// navigation: it is never kept, never logged, and never sent to this site's server. The page asks
// no server anything: the sign-in host it goes to is its own table's (signInHosts), so only whoever
// can change the pages decides where an invitation goes, and the page sends a person on to enrol
// where this site's server has no API.
//
// If the browser cannot start a sign-in, the person can reopen the original invitation with
// site storage enabled or in another browser. Only the origins in the table accept invitations.
//
// This page shows no session and sends no mark, so it does not reload when another tab changes the
// kept mark (watchMark).
"use strict";

// Each environment's web app and its sign-in host, as Deployment.cs names them (staging,
// production, a run at a desk). SignInApiTests.TheInvitedPagesTableIsTheCompiledTable holds the
// two equal; nothing else is looked at.
const signInHosts = new Map([
  ["https://staging.inferno.racing", "https://auth.staging.inferno.racing"],
  ["https://inferno.racing", "https://auth.inferno.racing"],
  ["http://localhost:8080", "http://localhost:8081"],
]);

const messages = {
  noLink: "This page opens from the link in your invitation. Open the link from your invitation again.",
  elsewhere: "An invitation cannot be accepted at this address. Open the link from your invitation as it was sent.",
  cannotStart: "This browser couldn’t start sign-in. Allow site storage or try a different browser, then reopen the link in your invitation email.",
};

const invitation = readInvitation();

// The invitation the link carries, as the link writes it: the team's id, a dot and the token
// (base64url of 32 bytes: 43 characters). Null where the fragment is not one.
function readInvitation() {
  const fragment = window.location.hash.slice(1);
  if (fragment !== "") {
    window.history.replaceState(null, "", window.location.pathname);
  }
  return /^[0-9A-Fa-f]{8}(?:-[0-9A-Fa-f]{4}){3}-[0-9A-Fa-f]{12}\.[A-Za-z0-9_-]{43}$/.test(fragment) ? fragment : null;
}

// A sign-in started in this tab, or null where the browser cannot start it.
async function started() {
  if (cannotSignIn() !== null) {
    return null;
  }
  try {
    return await startSignIn();
  } catch {
    return null;
  }
}

async function go() {
  const host = signInHosts.get(window.location.origin);
  if (invitation === null || host === undefined) {
    show("opening", false);
    problem(invitation === null ? messages.noLink : messages.elsewhere);
    show("back-to-app", true);
    return;
  }
  const sign = await started();
  if (sign === null) {
    show("opening", false);
    problem(messages.cannotStart);
    show("back-to-app", true);
    return;
  }
  const fragment = new URLSearchParams({ invitation, challenge: sign.challenge, state: sign.state });
  window.location.replace(host + "/invitation#" + fragment.toString());
}

go();
