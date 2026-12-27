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
  return { status: response.status, body: response.ok ? await response.json() : null };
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

// Account, Login history and Team call this on entry, before any navigation or network request.
// Keep the browser proof in memory and remove it from the address bar.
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
  if (page !== "account" && page !== "team" && page !== "login-history") {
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

// A linked program's line in a list (#971); whose says where or as whom it acts.
function clientItem(client, whose) {
  const name = document.createElement("strong");
  name.textContent = client.name;
  const [linked, used] = [client.linkedAt, client.lastUsedAt].map((at) => new Date(at).toLocaleString());
  const detail = Object.assign(document.createElement("span"), { className: "detail",
    textContent: `${client.kind === "uploader" ? "Uploader" : client.readOnly ? "Command line, read-only" : "Command line, full role"}${whose}. Linked ${linked}, last used ${used}` });
  const item = document.createElement("li");
  item.append(name, detail);
  return item;
}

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

// The popup shown while a page asks for an existing passkey, made on first use. It is not modal
// and not a <dialog>: a password manager draws its own prompt in the page, above the popup, and
// LastPass moves its prompt inside any open <dialog>, where the popup would shift and hide it.
let checkPopup = null;
let checkOpener = null; // what had the focus when the popup opened
let checkActions = null; // what the open popup's buttons do, from the keeper it serves

function makeCheckPopup() {
  const make = (tag, className, text = "") => {
    const element = document.createElement(tag);
    element.className = className;
    element.textContent = text;
    return element;
  };
  const button = (className, text, action) => {
    const made = make("button", className, text);
    made.type = "button";
    made.addEventListener("click", () => checkActions?.[action]());
    return made;
  };
  const dialog = make("div", "checking");
  dialog.hidden = true;
  dialog.setAttribute("role", "dialog");
  const title = make("h2", "");
  title.id = "checking-title";
  const line = make("p", "line");
  line.id = "checking-line";
  const says = make("div", "says");
  says.setAttribute("aria-atomic", "true");
  says.append(title, line);
  const again = button("", "Try again", "again");
  const other = button("second", "Use another device", "other");
  const cancel = button("cancel", "Cancel", "cancel");
  const choices = make("div", "");
  choices.append(again, other);
  const retry = make("div", "retry");
  retry.append(choices);
  dialog.tabIndex = -1;
  dialog.setAttribute("aria-labelledby", title.id);
  dialog.setAttribute("aria-describedby", line.id);
  dialog.append(make("span", "mark"), says, retry, cancel);
  document.body.append(dialog);
  document.addEventListener("keydown", (event) => {
    if (event.key === "Escape" && checkActions !== null) {
      event.preventDefault();
      checkActions.cancel();
    }
  });
  return { dialog, says, title, line, again, other };
}

// The popup's states and titles. Sending is an action that itself checks the passkey: nothing is
// confirmed yet, and it is too late to cancel. style.css shows the buttons each state has.
const checkTitles = {
  waiting: "Checking your identity for security",
  sending: "Checking your identity for security",
  accepted: "Identity confirmed",
  failed: "Identity check not finished",
};

function showCheck(state, text, actions = checkActions) {
  checkPopup ??= makeCheckPopup();
  const { dialog, says, title, line, again } = checkPopup;
  checkActions = actions;
  // A screen reader reads the popup's words when the focus enters or moves to it. They are
  // announced as a change only when it does not, so that they are heard once.
  const focused = document.activeElement;
  const read = state === "failed" ? !dialog.contains(focused) : focused !== dialog;
  says.setAttribute("aria-live", read ? "off" : "polite");
  dialog.className = "checking " + state;
  title.textContent = checkTitles[state];
  line.textContent = text;
  if (dialog.hidden) {
    checkOpener = focused;
    dialog.hidden = false;
  }
  (state === "failed" ? again : dialog).focus();
}

function closeCheck() {
  checkActions = null;
  const { dialog } = checkPopup;
  if (dialog.contains(document.activeElement)) {
    checkOpener?.focus?.({ preventScroll: true });
  }
  dialog.hidden = true;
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
// An assertion shows the popup, which says words: [what the passkey is for, what happens now].
// beforeAsk(options, used) may synchronously prepare the UI before an assertion. It must not await.
// check(used) may return a reason to stop a press. isCurrent() may invalidate a stale form.
// answer(used, credential, attempt) consumes a credential and may renew. Once the service has
// verified the passkey, and before it sends the action, it calls attempt.accept(), and stops if
// that is false: the person canceled. From then on the popup cannot be canceled. Where the action's
// own request verifies the passkey, it calls attempt.send() first and accept() after the answer.
// Reset when leaving a draft.
function keepCeremony(page) {
  const usableMs = 4 * 60 * 1000;
  const report = page.report ?? problem;
  const isAssertion = page.isAssertion ?? (() => page.ask === undefined);
  let ceremony = null;
  let opening = null;
  let renewal = 0;
  let active = false;
  let generation = 0;
  let attempt = null; // the press under way; a failed check keeps it until the popup closes
  let refocus = false;

  function current(given) {
    // A page's stale-view check can itself reset this keeper.
    return given === generation && (page.isCurrent?.() ?? true) && given === generation;
  }

  function offer() {
    page.button.disabled = ceremony === null || attempt !== null;
    if (attempt?.popup) {
      checkPopup.again.disabled = checkPopup.other.disabled = ceremony === null;
    }
  }

  function end() {
    const ended = attempt;
    attempt = null;
    offer();
    page.busy?.(false);
    if (ended.popup) {
      closeCheck();
    }
    ended.abort?.abort();
  }

  function reset() {
    generation++;
    active = false;
    refocus = false;
    clearTimeout(renewal);
    opening = null;
    ceremony = null;
    page.button.disabled = true;
    if (attempt !== null) {
      end();
    }
  }

  function cancel() {
    if (attempt.sent) {
      return;
    }
    end();
    if (ceremony === null || stale(ceremony)) {
      refocus = true;
      renew();
    } else {
      page.button.focus?.();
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
    offer();
    let fresh = null;
    let failure;
    try {
      fresh = await page.open();
    } catch (error) {
      failure = { error };
    }
    if (!current(given)) {
      return;
    }
    if (fresh === null) {
      if (attempt !== null) {
        end();
      }
      if (failure) {
        page.failed?.(failure.error);
      } else {
        page.refused?.();
      }
      return;
    }
    ceremony = { ...fresh, openedAt: Date.now() };
    page.ready?.(ceremony);
    if (!current(given)) {
      return;
    }
    if (attempt?.popup && !isAssertion(ceremony)) {
      end();
    }
    offer();
    if (refocus) {
      refocus = false;
      page.button.focus?.();
    }
    renewal = setTimeout(() => {
      if (given === generation && (attempt === null || attempt.failed)) {
        renew();
      }
    }, usableMs);
  }

  function press() {
    // One check at a time: the page under the popup can still be clicked.
    if (attempt === null && checkActions === null) {
      request(false);
    }
  }

  function request(another) {
    const given = generation;
    if (!active || !current(given)) {
      return;
    }
    if (ceremony === null || stale(ceremony)) {
      if (attempt === null) {
        report(page.messages.pressAgain);
      } else {
        showCheck("failed", "Passkey verification expired. Try again.");
      }
      renew();
      return;
    }
    const stop = page.check?.(ceremony) ?? null;
    if (!current(given)) {
      return;
    }
    if (stop !== null) {
      if (attempt !== null) {
        end();
      }
      report(stop);
      return;
    }
    const used = ceremony;
    const popup = isAssertion(used);
    const browserGet = another ? window.CredentialsContainer?.prototype?.get : null;
    if (another && typeof browserGet !== "function") {
      showCheck("failed", "This browser can’t open a prompt for another device. Try again or use another browser.");
      return;
    }
    const mine = { popup, abort: popup ? new AbortController() : null, failed: false, answering: false, sent: false };
    mine.current = () => current(given) && attempt === mine;
    attempt = mine;
    page.button.disabled = true;
    page.busy?.(true);
    report(null);
    let asking;
    try {
      if (popup) {
        showCheck("waiting", `Use your passkey to ${page.words[0]}.`, {
          again: () => request(false), other: () => request(true), cancel,
        });
        const options = requestOptions(used.options);
        const publicKey = another ? { ...options, hints: ["security-key", "hybrid"] } : options;
        page.beforeAsk?.(publicKey, used);
        if (mine.current()) {
          const asked = { publicKey, signal: mine.abort.signal };
          asking = another ? browserGet.call(navigator.credentials, asked) : navigator.credentials.get(asked);
        }
      } else {
        asking = page.ask(used.options, used);
      }
    } catch (error) {
      asking = Promise.reject(error);
    }
    settle(mine, used, asking);
  }

  async function settle(mine, used, asking) {
    let credential;
    let failure;
    try {
      credential = await asking;
    } catch (error) {
      failure = error;
    }
    if (!mine.current()) {
      if (attempt === mine) {
        end();
      }
      return;
    }
    if (credential == null) {
      const canceled = failure == null || failure.name === "NotAllowedError" || failure.name === "AbortError";
      const message = failure?.name === "NotSupportedError" ? page.messages.noPasskeys
        : !mine.popup || canceled ? page.messages.cancelled
        : "Passkey verification didn’t complete. Try again.";
      if (mine.popup) {
        mine.failed = true;
        offer();
        showCheck("failed", message);
      } else {
        end();
        report(message);
      }
      if (stale(used)) {
        return renew();
      }
      return;
    }

    clearTimeout(renewal);
    ceremony = null;
    mine.answering = true;
    const proceed = (state) => {
      if (!mine.current()) {
        return false;
      }
      mine.sent = true;
      if (mine.popup) {
        showCheck(state, page.words[1]);
      }
      return true;
    };
    mine.send = () => proceed("sending");
    mine.accept = () => proceed("accepted");
    try {
      await page.answer(used, credential, mine);
    } finally {
      if (attempt === mine) {
        end();
      }
    }
  }

  page.button.addEventListener("click", press);
  return {
    // A page that renews while it answers has shown why: the popup gives way to its message.
    renew() {
      if (attempt?.answering) {
        refocus = attempt.popup;
        end();
      }
      return renew();
    },
    press,
    reset,
  };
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
