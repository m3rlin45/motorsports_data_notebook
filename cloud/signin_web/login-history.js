// All of the account's security events, a page at a time. Opened from the app's session, the page
// reads them with the browser view. Otherwise it verifies a passkey first, and the pass stays in
// the page's memory.
"use strict";

const messages = {
  noPasskeys:
    "Passkeys are unavailable here. Try another browser or device.",
  cancelled:
    "Passkey verification was canceled or timed out. Try again.",
  notSignedIn: "We couldn't verify that passkey. Try signing in again.",
  pressAgain: "Select Sign in again.",
  ended: "Your session expired. Sign in again to continue.",
  unavailable: "The service is temporarily unavailable. Try again in a minute.",
};

let view = currentView();
let pass = null;
let reconnect = view === null && hasViewBinding() && viewStorageAvailable();
let last = null; // the ID of the last entry shown

const olderButton = document.getElementById("older");

function failed(error) {
  show("opening", false);
  show("ready", false);
  problem(beginFailure(error, messages.unavailable));
  show("retry", true);
}

const keeper = keepCeremony({
  button: document.getElementById("sign-in"),
  open: openSignIn,
  ready() {
    show("opening", false);
    show("ready", pass === null);
  },
  refused: failed,
  failed,
  async answer(used, credential, attempt) {
    const answered = await finishSignIn(used, credential);
    if (!attempt.current()) {
      return undefined;
    }
    if (answered?.status !== 200) {
      problem(answered?.status === 400 ? messages.notSignedIn : messages.unavailable);
      return keeper.renew();
    }
    attempt.accept();
    pass = answered.body.pass;
    rememberTeams(answered.body.teams);
    show("ready", false);
    return openHistory();
  },
  words: ["see your login history", "Loading your login history…"],
  messages,
});

// A read with the page's view or pass. It answers null once that has ended, and the page is closed.
async function asked(path, more = {}) {
  const [usedView, usedPass] = [view, pass];
  if (usedView !== null && !sameView(usedView)) {
    ended(true);
    return null;
  }
  let answered;
  try {
    answered = await post(path, { ...(usedView ?? { pass }), ...more });
  } catch {
    answered = { status: 0 };
  }
  if (view !== usedView || pass !== usedPass) {
    return null;
  }
  if ((usedView !== null && !sameView(usedView)) || [400, 401, 403].includes(answered.status)) {
    ended(usedView !== null);
    return null;
  }
  return answered;
}

function entriesAfter(before) {
  return asked(view === null ? "/api/account/events" : "/api/view/events", { before });
}

// A passkey's answer names the account's teams; a view's are read here.
async function readNewest() {
  if (view !== null) {
    const account = await asked("/api/view/account");
    if (account?.status !== 200) {
      return account;
    }
    rememberTeams(account.body.teams);
  }
  return entriesAfter(null);
}

async function openHistory() {
  show("opening", false);
  show("reading", true);
  const answered = await readNewest();
  show("reading", false);
  if (answered === null) {
    return;
  }
  if (answered.status !== 200) {
    problem(messages.unavailable);
    show("retry", true);
    return;
  }
  document.getElementById("events").replaceChildren();
  add(answered.body);
  show("no-events", last === null);
  show("history", true);
}

function add({ entries, more }) {
  const items = entries.map(eventItem);
  document.getElementById("events").append(...items);
  last = entries.at(-1)?.id ?? last;
  show("older", more);
  return items;
}

// The button stays enabled for the browser while it waits, so that it keeps the keyboard's focus.
olderButton.addEventListener("click", async () => {
  if (olderButton.getAttribute("aria-disabled") === "true") {
    return;
  }
  problem(null);
  olderButton.setAttribute("aria-disabled", "true");
  const answered = await entriesAfter(last);
  olderButton.setAttribute("aria-disabled", "false");
  if (answered === null) {
    return;
  }
  if (answered.status !== 200) {
    problem(messages.unavailable);
    return;
  }
  const focused = document.activeElement === olderButton;
  const [first] = add(answered.body);
  if (focused && first !== undefined) {
    first.setAttribute("tabindex", "-1");
    first.focus({ preventScroll: true });
  }
});

// As on Account: a rejected view goes through the web app for sign-in, and only a pass is renewed here.
function ended(fromView) {
  view = null;
  pass = null;
  last = null;
  reconnect = fromView;
  rememberTeams([]);
  document.getElementById("events").replaceChildren();
  show("opening", false);
  show("reading", false);
  show("history", false);
  problem(messages.ended);
  show("ready", true);
  show("sign-in", !reconnect);
  show("sign-in-app", reconnect);
  if (!reconnect) {
    keeper.renew();
  }
}

async function start() {
  show("retry", false);
  problem(null);
  if (view !== null || pass !== null) {
    return openHistory();
  }
  if (reconnect) {
    return ended(true);
  }
  if (!standalone && hasStoredView() && !hasViewBinding()) {
    return (await openViewFromApp("login-history")) || ended(true);
  }
  if (!passkeysAvailable()) {
    show("opening", false);
    problem(messages.noPasskeys);
    return undefined;
  }
  return keeper.renew();
}

document.getElementById("retry").addEventListener("click", start);
document.getElementById("sign-in-app").addEventListener("click", async () => {
  if (!(await openViewFromApp("login-history", true))) {
    problem(messages.unavailable);
  }
});
document.getElementById("back-to-account").href = accountPage("/account");
if (view !== null) {
  watchView(
    view,
    () => view === null || ended(true),
    () => view === null || asked("/api/view/account"),
  );
}
start();
