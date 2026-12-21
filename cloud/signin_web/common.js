// What the sign-in host's pages share (#434 B2): their requests to the service, WebAuthn's JSON
// form, and the keeping of a ceremony that a press can use with nothing awaited before the
// browser's passkey dialog. A page loads this file before its own script.
//
// Only the read-only view handle is stored on this origin. Its browser binding stays in the
// page's memory, as do passes from passkey verification. No request sends cookies.
"use strict";

const roles = {
  owner: "the owner",
  admin: "an admin",
  engineer: "an engineer",
  driver: "a driver",
  viewer: "a viewer",
};

function show(id, visible) {
  document.getElementById(id).hidden = !visible;
}

function problem(text) {
  const element = document.getElementById("problem");
  element.textContent = text;
  element.hidden = text === null;
}

// A write to the service, as its routes for the pages take one. The body of an answer other than
// 200 is not read: a refusal says nothing of why.
async function post(path, body) {
  const response = await fetch(path, {
    method: "POST",
    headers: { "Content-Type": "application/json", "X-Inferno": "1" },
    body: JSON.stringify(body),
    credentials: "omit",
    cache: "no-store",
  });
  return { status: response.status, body: response.ok ? await response.json() : null };
}

// The web app's challenge and state in a fragment's parameters; null where they are not there or
// cannot be. The challenge is base64url of 32 bytes (the SHA-256 of the app's verifier), which the
// service holds it to as well: one that cannot be is not carried through a sign-in that would be
// refused at its end.
function appRequest(given) {
  const challenge = given.get("challenge");
  const state = given.get("state");
  if (challenge === null || !/^[A-Za-z0-9_-]{43}$/.test(challenge) || state === null || state === "") {
    return null;
  }
  return { challenge, state };
}

const viewKey = "inferno.session.view";
let viewBinding;

function storedView() {
  try {
    const view = localStorage.getItem(viewKey);
    return /^[A-Za-z0-9_-]{43}$/.test(view) ? view : null;
  } catch {
    return null;
  }
}

function rememberView(view) {
  try {
    if (/^[A-Za-z0-9_-]{43}$/.test(view)) {
      localStorage.setItem(viewKey, view);
    } else {
      localStorage.removeItem(viewKey);
    }
  } catch {
    // A browser that disallows storage can still sign in to the web app.
  }
}

function hasStoredView() {
  return storedView() !== null;
}

function viewStorageAvailable() {
  try {
    localStorage.getItem(viewKey);
    return true;
  } catch {
    return false;
  }
}

// Account and Team call this on entry, before any navigation or network request. Keep the
// browser proof in memory and remove it from the address bar.
function hasViewBinding() {
  if (viewBinding === undefined) {
    const given = new URLSearchParams(window.location.hash.slice(1));
    const bindings = given.getAll("binding");
    viewBinding = bindings.length === 1 && /^[A-Za-z0-9_-]{43}$/.test(bindings[0]) ? bindings[0] : null;
    if (bindings.length > 0) {
      window.history.replaceState(null, "", window.location.pathname);
    }
  }
  return viewBinding !== null;
}

function currentView() {
  const bound = hasViewBinding();
  const view = storedView();
  return bound && view !== null ? { view, binding: viewBinding } : null;
}

function sameView(view) {
  const current = currentView();
  return current !== null && current.view === view.view && current.binding === view.binding;
}

function forgetView(view) {
  if (sameView(view)) {
    rememberView(null);
  }
}

function watchView(view, invalidate, refresh) {
  const check = () => {
    if (!sameView(view)) {
      invalidate();
    }
  };
  const shown = () => {
    if (sameView(view)) {
      refresh?.();
    } else {
      invalidate();
    }
  };
  window.addEventListener("storage", (event) => {
    if (event.key === null || event.key === viewKey) {
      check();
    }
  });
  window.addEventListener("pageshow", (event) => {
    if (event.persisted) {
      shown();
    } else {
      check();
    }
  });
  document.addEventListener("visibilitychange", () => {
    if (document.visibilityState === "visible") {
      shown();
    }
  });
}

async function openViewFromApp(page, signInAgain = false) {
  if (page !== "account" && page !== "team") {
    return false;
  }
  const app = await webApp();
  if (app === null) {
    return false;
  }
  window.location.replace(`${app}/#${signInAgain ? "sign-in" : "open"}=${page}`);
  return true;
}

// The steps after the passkey, for the app's request: the team's pass for the account's pass, the
// code for the app's challenge, and the way back to the app with the code and the app's state in
// the fragment of the address the service names. Neither pass goes anywhere but these two
// requests. Answers the status of the step the service did not take (0 where it did not answer);
// the browser is on its way back to the app otherwise.
async function backToApp(pass, team, request) {
  try {
    const picked = await post("/api/sign-in/team", { pass, team });
    if (picked.status !== 200) {
      return picked.status;
    }
    const coded = await post("/api/sign-in/code", { pass: picked.body.pass, challenge: request.challenge });
    if (coded.status !== 200) {
      return coded.status;
    }
    rememberView(coded.body.view);
    const back = new URLSearchParams({ code: coded.body.code, state: request.state });
    window.location.replace(coded.body.returnTo + "#" + back.toString());
    return 200;
  } catch {
    return 0;
  }
}

// The app at the origin named by the service. Navigation carries no state from this page.
async function webApp() {
  try {
    const answer = await post("/api/web-app", {});
    if (answer.status !== 200) {
      return null;
    }
    const origin = new URL(answer.body.webApp);
    if (origin.origin !== answer.body.webApp || (origin.protocol !== "https:" && origin.origin !== "http://localhost:8080")) {
      return null;
    }
    return origin.origin;
  } catch {
    return null;
  }
}

async function showAppLink(id) {
  const app = await webApp();
  if (app === null) {
    return false;
  }
  const link = document.getElementById(id);
  link.href = app;
  link.hidden = false;
  return true;
}

function fromBase64Url(text) {
  const base64 = text.replace(/-/g, "+").replace(/_/g, "/");
  const binary = atob(base64 + "=".repeat((4 - (base64.length % 4)) % 4));
  return Uint8Array.from(binary, (c) => c.charCodeAt(0));
}

function toBase64Url(buffer) {
  const bytes = new Uint8Array(buffer);
  let binary = "";
  for (const byte of bytes) {
    binary += String.fromCharCode(byte);
  }
  return btoa(binary).replace(/\+/g, "-").replace(/\//g, "_").replace(/=+$/, "");
}

// The options of a registration in WebAuthn's JSON form, as the browser's create() takes them.
function creationOptions(json) {
  if (typeof PublicKeyCredential.parseCreationOptionsFromJSON === "function") {
    return PublicKeyCredential.parseCreationOptionsFromJSON(json);
  }
  return {
    ...json,
    challenge: fromBase64Url(json.challenge),
    user: { ...json.user, id: fromBase64Url(json.user.id) },
    excludeCredentials: (json.excludeCredentials ?? []).map((c) => ({ ...c, id: fromBase64Url(c.id) })),
  };
}

// The options of an assertion in WebAuthn's JSON form, as the browser's get() takes them.
function requestOptions(json) {
  if (typeof PublicKeyCredential.parseRequestOptionsFromJSON === "function") {
    return PublicKeyCredential.parseRequestOptionsFromJSON(json);
  }
  return {
    ...json,
    challenge: fromBase64Url(json.challenge),
    allowCredentials: (json.allowCredentials ?? []).map((c) => ({ ...c, id: fromBase64Url(c.id) })),
  };
}

// The credential in WebAuthn's JSON form, a registration's answer or an assertion's, as the
// browser's toJSON() writes it. An object that stands in for the browser's (one a password
// manager's extension hands back, for one) can have a toJSON() that leaves out members the
// service needs, so what toJSON() wrote is kept and every member it lacks (each of them, where
// there is no toJSON()) is written from the credential's own. A member the service needs lacks
// where it is absent or null; one the service takes absent or null (the attachment, the
// transports, the user handle) lacks only where it is absent.
function credentialJson(credential) {
  // What reading a member gives; undefined where it gives null or nothing, or throws: a stand-in
  // can lack a method, or carry the browser's own prototype, whose members refuse any object but
  // the browser's.
  function readable(read) {
    try {
      return read() ?? undefined;
    } catch {
      return undefined;
    }
  }

  function copied(value) {
    return value !== null && typeof value === "object" ? { ...value } : {};
  }

  // Bytes in base64url; undefined for none, which no member of a credential is.
  function encoded(read) {
    const text = readable(() => {
      const bytes = read();
      return bytes == null ? undefined : toBase64Url(bytes);
    });
    return text === "" ? undefined : text;
  }

  function need(json, name, value) {
    if (json[name] == null && value !== undefined) {
      json[name] = value;
    }
  }

  function may(json, name, value) {
    if (!(name in json) && value !== undefined) {
      json[name] = value;
    }
  }

  // A toJSON() that cannot be called (none, or the browser's own, which refuses a stand-in) is as
  // none: every member is then written from the credential's own.
  const json = copied(readable(() => credential.toJSON()));
  const response = copied(json.response);
  json.response = response;
  const own = readable(() => credential.response);
  need(json, "id", readable(() => credential.id));
  need(json, "rawId", encoded(() => credential.rawId));
  need(json, "type", readable(() => credential.type));
  may(json, "authenticatorAttachment", readable(() => credential.authenticatorAttachment));
  // A browser gives an empty object where no extension answered.
  need(json, "clientExtensionResults", readable(() => credential.getClientExtensionResults()) ?? {});
  need(response, "clientDataJSON", encoded(() => own.clientDataJSON));
  if (response.signature != null || readable(() => "signature" in own)) {
    need(response, "authenticatorData", encoded(() => own.authenticatorData));
    need(response, "signature", encoded(() => own.signature));
    may(response, "userHandle", encoded(() => own.userHandle));
  } else {
    need(response, "attestationObject", encoded(() => own.attestationObject));
    may(response, "transports", readable(() => own.getTransports()));
  }
  return json;
}

// A sign-in's ceremony, for a passkey the browser finds (#434 B2): begin names no account, and is
// refused by nothing but the checks every route has and the instance's limit on begins (#646),
// which it answers as busy (503). Throws a BeginBusy for that, and an Error for any other answer.
class BeginBusy extends Error {}

async function openSignIn() {
  const answer = await post("/api/sign-in/begin", {});
  if (answer.status === 503) {
    throw new BeginBusy("begin answered busy");
  }
  if (answer.status !== 200) {
    throw new Error("begin answered " + answer.status);
  }
  return { id: answer.body.ceremony, options: answer.body.options };
}

// What a page says where its ceremony could not be opened: busy, or its own message for a
// service that did not answer.
function beginFailure(error, unavailable) {
  return error instanceof BeginBusy
    ? "Too many sign-in attempts. Try again in a minute."
    : unavailable;
}

// A ceremony that the page's button uses. A press calls the browser with nothing awaited before
// it: a browser ties the passkey's dialog to the person's gesture, and a wait between the two can
// lose it. So the ceremony a press uses is opened ahead of the press and replaced away from one:
// at the start, on a timer before it goes stale, and whenever the page renews it (after an answer
// the server did not take). While none is ready the button is disabled.
//
// The page gives:
//   button      the button whose press calls the browser
//   open()      a fresh ceremony from the service, { id, options }; null when it is refused;
//               throws when the service does not answer
//   ready()     shows the page with a ceremony ready
//   refused()   shows the page with the ceremony refused
//   failed(error)  shows the page with the service not answering, or turning a begin away as
//               busy (error is a BeginBusy, beginFailure)
//   check(ceremony)  optional: why the browser is not to be called, which the page shows, or
//               null; it is given the ceremony and awaits nothing
//   ask(options, ceremony)  calls the browser's dialog for the ceremony and returns its promise
//   busy(pressing)  optional: disables other controls while the dialog or answer is pending
//   report(text)  optional: shows messages in the current form or dialog
//   answer(used, credential)  sends the dialog's credential for the ceremony used; the
//               ceremony is answered once, whatever comes of it, and the page renews one if it
//               needs another
//   messages    { cancelled, noPasskeys, pressAgain }
// and is given renew(), which opens a fresh ceremony in place of the one held.
function keepCeremony(page) {
  // The server answers a ceremony for five minutes; the page uses one for four.
  const usableMs = 4 * 60 * 1000;
  const report = page.report ?? problem;

  let ceremony = null; // the ceremony a press uses, never yet sent to the server
  let opening = null; // the fresh ceremony being opened, if one is
  let renewal = 0; // the timer that replaces the ceremony before it goes stale
  let pressing = false; // from a press until what came of it is known

  function stale(held) {
    return Date.now() - held.openedAt >= usableMs;
  }

  function renew() {
    opening ??= replace().finally(() => {
      opening = null;
    });
    return opening;
  }

  async function replace() {
    clearTimeout(renewal);
    ceremony = null;
    page.button.disabled = true;
    let fresh;
    try {
      fresh = await page.open();
    } catch (error) {
      page.failed(error);
      return;
    }
    if (fresh === null) {
      page.refused();
      return;
    }
    ceremony = { ...fresh, openedAt: Date.now() };
    page.ready();
    page.button.disabled = false;
    // While a press is under way the timer leaves its ceremony alone: one that went stale while
    // its dialog was open is replaced when the press ends without sending it.
    renewal = setTimeout(() => {
      if (!pressing) {
        renew();
      }
    }, usableMs);
  }

  // The button's press: the browser is called here, before anything is awaited.
  function press() {
    if (pressing) {
      return;
    }
    if (ceremony === null || stale(ceremony)) {
      // None ready, which the timer and the disabled button should prevent (a page left in the
      // background can run its timer late): a fresh one is opened, and the person presses again
      // rather than the dialog opening after a wait.
      report(page.messages.pressAgain);
      renew();
      return;
    }
    const stop = page.check?.(ceremony) ?? null;
    if (stop !== null) {
      report(stop);
      return;
    }
    const used = ceremony;
    pressing = true;
    page.button.disabled = true;
    page.busy?.(true);
    report(null);
    let asking;
    try {
      asking = page.ask(used.options, used);
    } catch (error) {
      asking = Promise.reject(error);
    }
    settle(used, asking).finally(() => {
      pressing = false;
      page.busy?.(false);
    });
  }

  // What came of the dialog, and the page's answer to it.
  async function settle(used, asking) {
    let credential = null;
    let failure = null;
    try {
      credential = await asking;
    } catch (error) {
      failure = error;
    }
    if (credential === null) {
      // Cancelled or failed: never sent, so the ceremony is kept for the next press, unless it
      // went stale while the dialog was open.
      report(failure?.name === "NotSupportedError" ? page.messages.noPasskeys : page.messages.cancelled);
      if (stale(used)) {
        return renew();
      }
      page.button.disabled = false;
      return undefined;
    }

    // Sent: a ceremony is answered once, whatever comes of it.
    clearTimeout(renewal);
    ceremony = null;
    return page.answer(used, credential);
  }

  page.button.addEventListener("click", press);
  return { renew, press };
}

// Whether this browser can use a passkey at all.
function passkeysAvailable() {
  return Boolean(window.PublicKeyCredential && navigator.credentials);
}
