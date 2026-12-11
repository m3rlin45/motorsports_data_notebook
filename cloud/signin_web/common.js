// What the sign-in host's pages share (#434 B2): their requests to the service, WebAuthn's JSON
// form, and the keeping of a ceremony that a press can use with nothing awaited before the
// browser's passkey dialog. A page loads this file before its own script.
//
// Nothing is kept in storage and no request carries a credential: what a page holds is lost when
// it is left. Every text a team wrote is put in as text.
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

// The web app's address, where sign-in starts; null when the service does not answer.
async function webApp() {
  try {
    const answer = await post("/api/web-app", {});
    return answer.status === 200 ? answer.body.webApp : null;
  } catch {
    return null;
  }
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

// The credential as the browser's toJSON() writes it, made by hand where it has none: a
// registration's answer or an assertion's.
function credentialJson(credential) {
  if (typeof credential.toJSON === "function") {
    return credential.toJSON();
  }
  const response = credential.response;
  const json = {
    id: credential.id,
    rawId: toBase64Url(credential.rawId),
    type: credential.type,
    response: { clientDataJSON: toBase64Url(response.clientDataJSON) },
    clientExtensionResults: credential.getClientExtensionResults(),
  };
  if ("signature" in response) {
    json.response.authenticatorData = toBase64Url(response.authenticatorData);
    json.response.signature = toBase64Url(response.signature);
    json.response.userHandle = response.userHandle === null ? null : toBase64Url(response.userHandle);
  } else {
    json.response.attestationObject = toBase64Url(response.attestationObject);
    if (typeof response.getTransports === "function") {
      json.response.transports = response.getTransports();
    }
  }
  if (credential.authenticatorAttachment) {
    json.authenticatorAttachment = credential.authenticatorAttachment;
  }
  return json;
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
//   failed()    shows the page with the service not answering
//   ask(options)    calls the browser's dialog and returns its promise
//   answer(used, credential)  sends the dialog's credential for the ceremony used; the
//               ceremony is answered once, whatever comes of it, and the page renews one if it
//               needs another
//   messages    { cancelled, noPasskeys, pressAgain }
// and is given renew(), which opens a fresh ceremony in place of the one held.
function keepCeremony(page) {
  // The server answers a ceremony for five minutes; the page uses one for four.
  const usableMs = 4 * 60 * 1000;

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
    } catch {
      page.failed();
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
      problem(page.messages.pressAgain);
      renew();
      return;
    }
    const used = ceremony;
    pressing = true;
    page.button.disabled = true;
    problem(null);
    let asking;
    try {
      asking = page.ask(used.options);
    } catch (error) {
      asking = Promise.reject(error);
    }
    settle(used, asking).finally(() => {
      pressing = false;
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
      problem(failure?.name === "NotSupportedError" ? page.messages.noPasskeys : page.messages.cancelled);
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
  return { renew };
}

// Whether this browser can use a passkey at all.
function passkeysAvailable() {
  return Boolean(window.PublicKeyCredential && navigator.credentials);
}
