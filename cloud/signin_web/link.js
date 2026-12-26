// The page whose address `inferno link` prints (#971), or an uploader opens with kind=uploader (#969):
// sign in, pick the team, approve with a second touch. The text the service answers is shown once and kept
// nowhere. Loaded after common.js.
"use strict";

const messages = {
  noLink: "Run inferno link again and open the address it prints.",
  noPasskeys: "Passkeys are unavailable here. Try another browser or device.",
  cancelled: "Passkey verification was canceled or timed out. Try again.",
  notSignedIn: "We couldn't verify that passkey for this account. Try again.",
  pressAgain: "Select the button again.",
  refused: "The program wasn't linked. A support or emergency membership can't link one, and not every site links programs yet.",
  refusedUploader: "The uploader wasn't linked. Your role in this team can't upload files, or this site doesn't link programs yet.",
  unavailable: "The service is temporarily unavailable. Try again in a minute.",
};

const field = (id) => document.getElementById(id);
// The fragment is never sent: it is read here and taken out of the address bar at once.
const given = new URLSearchParams(window.location.hash.slice(1));
window.history.replaceState(null, "", window.location.pathname);
const request = { challenge: given.get("challenge") ?? "", name: (given.get("name") ?? "").trim(),
  kind: given.get("kind") === "uploader" ? "uploader" : "cli" };
const uploads = request.kind === "uploader";
let signedIn = null; // the account and its teams

function failed(error) {
  problem(beginFailure(error, messages.unavailable));
  show("retry", true);
}

// One button signs in and then approves, each with a touch of the key.
const keeper = keepCeremony({
  button: field("approve"), open: openSignIn, ready() {}, refused: failed, failed, messages,
  words: ["link a program", "Checking…"],
  async answer(used, credential, attempt) {
    const answered = await finishSignIn(used, credential);
    if (!attempt.current()) {
      return;
    }
    if (answered?.status !== 200 || (signedIn !== null && answered.body.account !== signedIn.account)) {
      problem(answered === null ? messages.unavailable : messages.notSignedIn);
    } else {
      attempt.accept();
      problem(null);
      if (signedIn === null) {
        choose(answered.body);
      } else if (await link(answered.body.pass)) {
        return;
      }
    }
    keeper.renew();
  },
});

function choose(body) {
  if (body.teams.length === 0) {
    problem("You aren't a member of an active team.");
    return;
  }
  signedIn = body;
  field("team").replaceChildren(...body.teams.map((team) => Object.assign(document.createElement("option"),
    { value: team.id, textContent: team.name + ", where you are " + (roles[team.role] ?? team.role) })));
  field("team").value = body.teams[0].id;
  field("name").textContent = request.name;
  show("access", !uploads);
  show("uploads", uploads);
  show("linking", true);
  field("approve").textContent = "Approve";
}

async function link(pass) {
  const readOnly = !uploads && !field("full").checked;
  let answered = await post("/api/sign-in/team", { pass, team: field("team").value }).catch(() => null);
  if (answered?.status === 200) {
    answered = await post("/api/cli/link", { pass: answered.body.pass, ...request, readOnly }).catch(() => null);
  }
  if (answered?.status !== 200) {
    problem(answered?.status !== 400 ? messages.unavailable : uploads ? messages.refusedUploader : messages.refused);
    return false;
  }
  show("linking", false);
  show("approve", false);
  field("paste").value = answered.body.paste;
  show("linked", true);
  return true;
}

field("copy").addEventListener("click", async () => {
  field("paste").select(); // left selected where the browser refuses the copy
  await navigator.clipboard.writeText(field("paste").value);
  field("copy").textContent = "Copied";
});

function start() {
  show("retry", false);
  problem(null);
  if (!/^[A-Za-z0-9_-]{43}$/.test(request.challenge) || request.name === "") {
    problem(messages.noLink);
  } else if (!passkeysAvailable()) {
    problem(messages.noPasskeys);
  } else {
    show("approve", true);
    keeper.renew();
  }
}

field("retry").addEventListener("click", start);
start();
