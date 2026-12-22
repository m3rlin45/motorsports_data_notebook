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

async function post(path, body) {
  const response = await fetch(path, {
    method: "POST",
    headers: { "Content-Type": "application/json", "X-Inferno": "1" },
    body: JSON.stringify(body),
    credentials: "omit",
    cache: "no-store",
  });
  if (response.ok) {
    return { status: response.status, body: await response.json() };
  }
  if (response.status === 503) {
    try {
      const answered = { status: 503, body: await response.json() };
      if (protectionFailure(answered) !== null) {
        return { status: 503, body: { error: answered.body.error } };
      }
    } catch {
      // An unavailable service may answer without JSON.
    }
  }
  return { status: response.status, body: null };
}

// Only these explicitly defined outcomes describe the database change. Other failures retain
// the page's usual error handling, and service-provided prose is never displayed.
function protectionFailure(answered) {
  if (answered?.status !== 503) {
    return null;
  }
  switch (answered.body?.error) {
    case "protection-not-applied":
      return "Your change was not applied. Previous access may remain in effect. Try again later.";
    case "protection-incomplete":
      return "Your change was made, but recovery protection could not be confirmed. Do not repeat the change. Check its current state.";
    case "protection-unknown":
      return "The result of your change is uncertain. Check its current state before trying again.";
    default:
      return null;
  }
}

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

function credentialJson(credential) {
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

  const json = copied(readable(() => credential.toJSON()));
  const response = copied(json.response);
  json.response = response;
  const own = readable(() => credential.response);
  need(json, "id", readable(() => credential.id));
  need(json, "rawId", encoded(() => credential.rawId));
  need(json, "type", readable(() => credential.type));
  may(json, "authenticatorAttachment", readable(() => credential.authenticatorAttachment));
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
// open() prepares { id, options }; ready, refused and failed report the result if supplied.
// With no ask() hook, an explicit press requests an assertion through the usual provider.
// A mixed flow may select assertion mode with isAssertion(ceremony) and supply ask() for creation.
// beforeAsk(options, used) may synchronously prepare the UI before an assertion. It must not await.
// check(used) may return a reason to stop a press. isCurrent() may invalidate a stale form.
// answer(used, credential) consumes a credential and may renew. Reset when leaving a draft.
function keepCeremony(page) {
  const usableMs = 4 * 60 * 1000;
  const report = page.report ?? problem;
  const isAssertion = page.isAssertion ?? (() => page.ask === undefined);
  let ceremony = null;
  let opening = null;
  let renewal = 0;
  let pressing = false;
  let active = false;
  let generation = 0;
  let originalLabel = null;

  function current(given) {
    // A page's stale-view check can itself reset this keeper.
    return given === generation && (page.isCurrent?.() ?? true) && given === generation;
  }

  function tryAnotherDevice() {
    originalLabel ??= page.button.textContent;
    page.button.textContent = page.retryLabel ?? "Try another device";
  }

  function restoreLabel() {
    if (originalLabel !== null) {
      page.button.textContent = originalLabel;
      originalLabel = null;
    }
  }

  function reset() {
    generation++;
    active = false;
    clearTimeout(renewal);
    opening = null;
    ceremony = null;
    page.button.disabled = true;
    restoreLabel();
    if (pressing) {
      pressing = false;
      page.busy?.(false);
    }
  }

  function stale(held) {
    return Date.now() - held.openedAt >= usableMs;
  }

  function renew() {
    const given = generation;
    if (!current(given)) {
      return Promise.resolve();
    }
    active = true;
    opening ??= replace(given).finally(() => {
      if (given === generation) {
        opening = null;
      }
    });
    return opening;
  }

  async function replace(given) {
    clearTimeout(renewal);
    ceremony = null;
    page.button.disabled = true;
    let fresh;
    try {
      fresh = await page.open();
    } catch (error) {
      if (current(given)) {
        page.failed?.(error);
      }
      return;
    }
    if (!current(given)) {
      return;
    }
    if (fresh === null) {
      page.refused?.();
      return;
    }
    const retrying = originalLabel !== null;
    restoreLabel();
    ceremony = { ...fresh, openedAt: Date.now() };
    page.ready?.(ceremony);
    if (!current(given)) {
      return;
    }
    if (retrying && isAssertion(ceremony)) {
      tryAnotherDevice();
    }
    page.button.disabled = false;
    renewal = setTimeout(() => {
      if (given === generation && !pressing) {
        renew();
      }
    }, usableMs);
  }

  function press() {
    const given = generation;
    if (!active || pressing || !current(given)) {
      return;
    }
    if (ceremony === null || stale(ceremony)) {
      report(page.messages.pressAgain);
      renew();
      return;
    }
    const stop = page.check?.(ceremony) ?? null;
    if (!current(given)) {
      return;
    }
    if (stop !== null) {
      report(stop);
      return;
    }
    const used = ceremony;
    const assertion = isAssertion(used);
    const native = assertion && originalLabel !== null;
    const browserGet = native ? window.CredentialsContainer?.prototype?.get : null;
    if (native && typeof browserGet !== "function") {
      restoreLabel();
      report("This browser can’t open a prompt for another device. Try again or use another browser.");
      return;
    }
    pressing = true;
    page.button.disabled = true;
    page.busy?.(true);
    report(null);
    let asking;
    let assertionCalled = false;
    try {
      if (assertion) {
        const options = requestOptions(used.options);
        const publicKey = native ? { ...options, hints: ["security-key", "hybrid"] } : options;
        page.beforeAsk?.(publicKey, used);
        if (current(given)) {
          assertionCalled = true;
          asking = native ? browserGet.call(navigator.credentials, { publicKey })
            : navigator.credentials.get({ publicKey });
        }
      } else {
        asking = page.ask(used.options, used);
      }
    } catch (error) {
      asking = Promise.reject(error);
    }
    settle(given, used, asking, assertion, native, assertionCalled).finally(() => {
      if (given === generation) {
        pressing = false;
        page.busy?.(false);
      }
    });
  }

  async function settle(given, used, asking, assertion, native, assertionCalled) {
    let credential;
    let failure;
    try {
      credential = await asking;
    } catch (error) {
      failure = error;
    }
    if (!current(given)) {
      return;
    }
    if (credential == null) {
      const canceled = failure == null || failure.name === "NotAllowedError" || failure.name === "AbortError";
      const providerFailed = [undefined, "Error", "UnknownError"].includes(failure?.name);
      const offerDevice = assertionCalled && !native && (canceled || providerFailed);
      if (offerDevice) {
        tryAnotherDevice();
      } else {
        restoreLabel();
      }
      const message = offerDevice ? "Passkey verification didn’t complete."
        : failure?.name === "NotSupportedError" ? page.messages.noPasskeys
        : !assertion || canceled ? page.messages.cancelled
        : "Couldn't start passkey verification. Try again.";
      report(message);
      if (stale(used)) {
        return renew();
      }
      page.button.disabled = false;
      return;
    }

    restoreLabel();
    clearTimeout(renewal);
    ceremony = null;
    return page.answer(used, credential);
  }

  page.button.addEventListener("click", press);
  return { renew, press, reset };
}

// Finish a sign-in assertion. A transport failure has no HTTP answer.
async function finishSignIn(used, credential) {
  try {
    return await post("/api/sign-in/finish", { ceremony: used.id, credential: credentialJson(credential) });
  } catch {
    return null;
  }
}

function passkeysAvailable() {
  return Boolean(window.PublicKeyCredential && navigator.credentials);
}
