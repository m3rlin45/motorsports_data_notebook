// The page a sign-in returns to (#434 B2, as amended by #433 ruling 83): the sign-in host sends the
// browser here with the code and the app's state in the fragment. The page checks the state
// against the one this tab kept and hands the code and the kept verifier to this site's server,
// which redeems them and sets its cookie; the page keeps the mark of the answer and goes on to the
// app. Loaded after session.js.
//
// The fragment is read here and taken out of the address bar before anything else happens; the
// kept pair is read and removed at once, whatever comes of it, so a second visit with the same
// fragment finds nothing. With no kept pair, no code, or a state that is not the kept one, the
// page makes no request at all.
//
// This page shows no session and sends no mark, so it does not reload when another tab changes the
// kept mark (watchMark): a reload here would lose the sign-in in hand, whose fragment and kept pair
// are already gone. The mark it keeps is the new cookie's, and every other tab reloads for it.
"use strict";

const messages = {
  notHere: "This sign-in could not be finished here: it was started in another tab, or it has already been used.",
  notFinished: "Your sign-in did not finish. Sign in again from the app.",
  unavailable:
    "Something went wrong on our side, so your sign-in did not finish. Wait a minute, then sign in again from the app.",
};

const returned = readReturn();
const kept = takeKept();

// The code and the state the sign-in host returned with; the code is null where there is none,
// or what is there cannot be one (base64url of 32 bytes: 43 characters).
function readReturn() {
  const fragment = window.location.hash.slice(1);
  if (fragment !== "") {
    window.history.replaceState(null, "", window.location.pathname);
  }
  const given = new URLSearchParams(fragment);
  const code = given.get("code");
  return { code: code !== null && /^[A-Za-z0-9_-]{43}$/.test(code) ? code : null, state: given.get("state") };
}

// The verifier and the state kept at the press of "Sign in", removed as they are read; null where
// none are kept.
function takeKept() {
  try {
    const text = sessionStorage.getItem(signInKey);
    sessionStorage.removeItem(signInKey);
    const pair = text === null ? null : JSON.parse(text);
    return typeof pair?.verifier === "string" && typeof pair?.state === "string" ? pair : null;
  } catch {
    return null;
  }
}

function stop(text) {
  show("finishing", false);
  problem(text);
  show("app", true);
}

async function finish() {
  if (returned.code === null) {
    show("finishing", false);
    show("nothing", true);
    show("app", true);
    return;
  }
  if (kept === null || returned.state !== kept.state) {
    stop(messages.notHere);
    return;
  }
  let answer;
  try {
    answer = await post("/api/session/create", { code: returned.code, verifier: kept.verifier });
  } catch {
    stop(messages.unavailable);
    return;
  }
  if (answer.status === 200 && isMark(answer.body.mark)) {
    keepMark(answer.body.mark);
    window.location.replace("/app");
    return;
  }
  stop(answer.status === 400 ? messages.notFinished : messages.unavailable);
}

finish().catch(() => stop(messages.unavailable));
