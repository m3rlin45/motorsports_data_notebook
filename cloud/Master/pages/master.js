// The master tool's page (#434 B9; slice 8, pieces B2 and C): an operator's enrolment from the link
// the master-enrol script printed, sign-in with a security key, the home page, a further key added
// under a touch of one the operator has, and the operator's actions (a team made, the support list,
// a break-glass opened and ended), each asked for, shown as the
// one sentence the service made of it, and done on a touch of a key. One page, at /, for all of them.
//
// Nothing is kept in storage. The session is a cookie the page never sees (HttpOnly), sent with the
// page's own requests alone (same-origin); IAP's own cookie goes with them the same way. Every
// WebAuthn call is made in a press itself, with nothing awaited before it: Safari asks for a user's
// gesture. Every text the service sends (an operator's name, a team's) is put in as text.
"use strict";

const texts = {
  touch: "Follow your browser's prompt to use your security key.",
  secondKey: "Register a second security key to continue. Store it separately from your first key.",
  enrol: "Register your first security key. You'll add a second key after signing in.",
  enrolGone: "We couldn't register your security key. Reopen your registration link or request a new one.",
  refused: "We couldn't complete that request.",
  lost: "We couldn't reach the service. Reload the page and sign in to Google if prompted.",
  approve: "Verify with a registered security key to add a new one.",
  newKey: "Follow your browser's prompt to register the new security key.",
  added: "Security key registered.",
  signedOut: "You are signed out.",
  asked: "Review the action, then approve it with your security key.",
  approved: "Approved. The job has started.",
  approvedOnly: "Approved.",
  notStartedAgain: "The job still couldn't start. The approval expires one hour after it was given.",
  waiting: "The action is still pending. Check the action history for its status.",
};

// The request every write of the page makes: JSON, the write header the service holds every page's
// write to, the page's cookies (the session's and IAP's) and nothing cached.
function requestOf(body) {
  return {
    method: "POST",
    headers: { "Content-Type": "application/json", "X-Inferno": "1" },
    body: JSON.stringify(body),
    credentials: "same-origin",
    cache: "no-store",
    redirect: "error",
  };
}

// A write to the service. The body of an answer other than 200 is not read: a refusal says nothing
// of why. Status 0 where the service did not answer (or IAP sent the request elsewhere).
async function post(path, body) {
  try {
    const response = await fetch(path, requestOf(body));
    return { status: response.status, body: response.ok ? await response.json() : null };
  } catch {
    return { status: 0, body: null };
  }
}

// The enrolment's token in an address's fragment (#enrol=TOKEN): base64url of 32 bytes, or null.
function enrolmentToken(hash) {
  const match = /^#enrol=([A-Za-z0-9_-]{43})$/.exec(hash);
  return match === null ? null : match[1];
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
  if (typeof PublicKeyCredential !== "undefined" && typeof PublicKeyCredential.parseCreationOptionsFromJSON === "function") {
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
  if (typeof PublicKeyCredential !== "undefined" && typeof PublicKeyCredential.parseRequestOptionsFromJSON === "function") {
    return PublicKeyCredential.parseRequestOptionsFromJSON(json);
  }
  return {
    ...json,
    challenge: fromBase64Url(json.challenge),
    allowCredentials: (json.allowCredentials ?? []).map((c) => ({ ...c, id: fromBase64Url(c.id) })),
  };
}

// A credential in WebAuthn's JSON form, as the browser's toJSON() writes it; written from its
// members where there is no toJSON().
function credentialJson(credential) {
  if (typeof credential.toJSON === "function") {
    return credential.toJSON();
  }
  const response = credential.response;
  const json = {
    id: credential.id,
    rawId: toBase64Url(credential.rawId),
    type: credential.type,
    authenticatorAttachment: credential.authenticatorAttachment ?? undefined,
    clientExtensionResults: credential.getClientExtensionResults ? credential.getClientExtensionResults() : {},
    response: { clientDataJSON: toBase64Url(response.clientDataJSON) },
  };
  if (response.attestationObject !== undefined) {
    json.response.attestationObject = toBase64Url(response.attestationObject);
    json.response.transports = response.getTransports ? response.getTransports() : [];
  } else {
    json.response.authenticatorData = toBase64Url(response.authenticatorData);
    json.response.signature = toBase64Url(response.signature);
    json.response.userHandle = response.userHandle ? toBase64Url(response.userHandle) : undefined;
  }
  return json;
}

// A time the service sent, as the operator's browser writes it; "never" for none.
function when(text) {
  return text === null ? "never" : new Date(text).toLocaleString();
}

// What the home page shows of an answer: the lines of the keys, whether a second key is asked for
// before anything else, and the teams, where there are any to show.
function homeView(home) {
  return {
    name: home.name,
    keys: home.keys.map((key) => "Key " + key.place + ": registered " + when(key.createdAt) + ", last used " + when(key.lastUsedAt)),
    notice: home.secondKeyNeeded ? texts.secondKey : null,
    teams: home.secondKeyNeeded || home.teams === null ? null : home.teams.map((team) => team.name + " (" + team.status + ")"),
    canAddKey: home.keys.length < 4,
  };
}

// An action's line in the record: what it was for, who asked and when, how it stands, and how it
// ended where it has.
function actionLine(action) {
  const line = action.what + ". Requested by " + action.operator + " on " + when(action.askedAt) + " (" + action.stands + ")";
  return action.outcome === null ? line : line + ". " + action.outcome;
}

// What the break-glass's form sends: to open, the team, the person of the support list, the hours as
// a number and the reason as typed; to end, the team and the person alone.
function breakGlassBody(fields, ending) {
  const chosen = { team: fields.team, supportPerson: fields.supportPerson };
  return ending ? chosen : { ...chosen, hours: Number(fields.hours), reason: fields.reason };
}

// The choices of a select: each item's id as its value, and as what it says its name, its status
// where it has one, and its id, since no name is held unique.
function choicesOf(items) {
  return items.map((item) => ({ value: item.id, text: item.name + (item.status === undefined ? "" : " (" + item.status + ")") + " " + item.id }));
}

// What a form sends: its fields by name, as typed.
function fieldsOf(entries) {
  const fields = {};
  for (const [name, value] of entries) {
    fields[name] = String(value);
  }
  return fields;
}

if (typeof document !== "undefined") {
  const say = (text) => {
    const element = document.getElementById("said");
    element.textContent = text ?? "";
    element.hidden = text === null;
  };
  const show = (id) => {
    for (const section of ["enrolment", "sign-in", "home"]) {
      document.getElementById(section).hidden = section !== id;
    }
  };
  const press = (id, enabled) => {
    document.getElementById(id).disabled = !enabled;
  };

  // A ceremony the next press answers: its id and its options, made before the press.
  let enrolling = null;
  let signingIn = null;
  let approving = null;
  let registering = null;
  let asking = null;

  // A select's options, put in as text; the one chosen before stays chosen while it is there.
  const fill = (id, items) => {
    const select = document.getElementById(id);
    const chosen = select.value;
    select.replaceChildren(...choicesOf(items).map((choice) => Object.assign(document.createElement("option"), { value: choice.value, textContent: choice.text })));
    if (choicesOf(items).some((choice) => choice.value === chosen)) {
      select.value = chosen;
    }
  };

  // The actions' section: the support list, each with its own way off, and the record.
  async function openActions() {
    const answer = await post("/api/actions", {});
    if (answer.status !== 200) {
      document.getElementById("actions").hidden = true;
      return null;
    }
    const list = document.getElementById("support-list");
    list.replaceChildren(
      ...answer.body.supportList.map((person) => {
        const item = Object.assign(document.createElement("li"), { textContent: person.name + " " });
        const off = Object.assign(document.createElement("button"), { type: "button", textContent: "Remove from support list" });
        off.addEventListener("click", () => ask("/api/actions/support-person/remove", { supportPerson: person.id }));
        item.append(off);
        return item;
      }),
    );
    fill("break-glass-person", answer.body.supportList);
    document
      .getElementById("actions-list")
      .replaceChildren(...answer.body.actions.map((action) => Object.assign(document.createElement("li"), { textContent: actionLine(action) })));
    document.getElementById("actions").hidden = false;
    return answer.body.actions;
  }

  // An action asked for: the service's sentence shown, and the next press is the touch.
  async function ask(route, body) {
    const answer = await post(route, body);
    if (answer.status === 401) {
      await openSignIn();
      return;
    }
    if (answer.status !== 200) {
      say(answer.status === 400 ? texts.refused : texts.lost);
      return;
    }
    asking = answer.body;
    document.getElementById("sentence").textContent = asking.sentence;
    document.getElementById("confirm").hidden = false;
    document.getElementById("not-started").hidden = true;
    press("touch-action", true);
    say(texts.asked);
  }

  // After the approval, the record read again every three seconds, for two minutes at most, until the action has ended.
  async function follow(id) {
    for (let tries = 0; tries < 40; tries++) {
      const actions = await openActions();
      const action = (actions ?? []).find((each) => each.id === id);
      if (action !== undefined && action.stands === "ended") {
        say(action.outcome);
        return;
      }
      await new Promise((resolve) => setTimeout(resolve, 3000));
    }
    say(texts.waiting);
  }

  async function openHome() {
    const answer = await post("/api/home", {});
    if (answer.status === 401) {
      await openSignIn();
      return;
    }
    if (answer.status !== 200) {
      say(texts.lost);
      return;
    }
    const view = homeView(answer.body);
    document.getElementById("name").textContent = view.name;
    const keys = document.getElementById("keys");
    keys.replaceChildren(...view.keys.map((line) => Object.assign(document.createElement("li"), { textContent: line })));
    const notice = document.getElementById("notice");
    notice.textContent = view.notice ?? "";
    notice.hidden = view.notice === null;
    const teams = document.getElementById("teams");
    document.getElementById("registry").hidden = view.teams === null;
    teams.replaceChildren(...(view.teams ?? []).map((line) => Object.assign(document.createElement("li"), { textContent: line })));
    fill("break-glass-team", view.teams === null ? [] : answer.body.teams);
    press("add-key", view.canAddKey);
    press("approve-key", false);
    press("new-key", false);
    show("home");
    if (view.teams !== null) {
      await openActions();
    }
  }

  async function openSignIn() {
    show("sign-in");
    press("sign-in-key", false);
    const opened = await post("/api/sign-in/begin", {});
    if (opened.status !== 200) {
      say(texts.lost);
      return;
    }
    signingIn = opened.body;
    say(null);
    press("sign-in-key", true);
  }

  async function openEnrolment(token) {
    show("enrolment");
    press("enrol-key", false);
    const opened = await post("/api/enrol/begin", { token });
    if (opened.status !== 200) {
      say(opened.status === 400 ? texts.enrolGone : texts.lost);
      return;
    }
    enrolling = opened.body;
    say(null);
    press("enrol-key", true);
  }

  // The answer to a ceremony, sent to its route; then the home page, or what went wrong.
  async function finish(route, ceremony, credential, then) {
    const answer = await post(route, { ceremony, credential: credentialJson(credential) });
    if (answer.status === 200) {
      await then(answer.body);
    } else if (answer.status === 401) {
      await openSignIn();
    } else {
      say(answer.status === 400 ? texts.refused : texts.lost);
    }
  }

  document.getElementById("enrol-key").addEventListener("click", () => {
    if (enrolling === null) {
      return;
    }
    const { ceremony, options } = enrolling;
    enrolling = null;
    press("enrol-key", false);
    say(texts.touch);
    navigator.credentials.create({ publicKey: creationOptions(options) }).then(
      (credential) => finish("/api/enrol/finish", ceremony, credential, () => { say(null); return openHome(); }),
      () => say(texts.enrolGone),
    );
  });

  document.getElementById("sign-in-key").addEventListener("click", () => {
    if (signingIn === null) {
      return;
    }
    const { ceremony, options } = signingIn;
    signingIn = null;
    press("sign-in-key", false);
    say(texts.touch);
    navigator.credentials.get({ publicKey: requestOptions(options) }).then(
      (credential) => finish("/api/sign-in/finish", ceremony, credential, () => { say(null); return openHome(); }),
      () => { say(texts.refused); return openSignIn(); },
    );
  });

  // Adding a key: the approval's options first (no WebAuthn call), then a press for each touch.
  document.getElementById("add-key").addEventListener("click", async () => {
    press("add-key", false);
    const opened = await post("/api/keys/add/begin", {});
    if (opened.status === 401) {
      await openSignIn();
      return;
    }
    if (opened.status !== 200) {
      say(opened.status === 400 ? texts.refused : texts.lost);
      return;
    }
    approving = opened.body;
    say(texts.approve);
    press("approve-key", true);
  });

  document.getElementById("approve-key").addEventListener("click", () => {
    if (approving === null) {
      return;
    }
    const { ceremony, options } = approving;
    approving = null;
    press("approve-key", false);
    navigator.credentials.get({ publicKey: requestOptions(options) }).then(
      (credential) =>
        finish("/api/keys/add/approve", ceremony, credential, (opened) => {
          registering = opened;
          say(texts.newKey);
          press("new-key", true);
        }),
      () => say(texts.refused),
    );
  });

  document.getElementById("new-key").addEventListener("click", () => {
    if (registering === null) {
      return;
    }
    const { ceremony, options } = registering;
    registering = null;
    press("new-key", false);
    navigator.credentials.create({ publicKey: creationOptions(options) }).then(
      (credential) => finish("/api/keys/add/finish", ceremony, credential, () => { say(texts.added); return openHome(); }),
      () => say(texts.refused),
    );
  });

  for (const [form, route] of [
    ["make-team", "/api/actions/make-team"],
    ["support-add", "/api/actions/support-person/add"],
  ]) {
    document.getElementById(form).addEventListener("submit", (event) => {
      event.preventDefault();
      ask(route, fieldsOf(new FormData(event.target).entries()));
    });
  }

  // The break-glass's one form: its first button asks to open, its second to end.
  document.getElementById("break-glass").addEventListener("submit", (event) => {
    event.preventDefault();
    const ending = event.submitter?.id === "break-glass-end";
    const fields = fieldsOf(new FormData(event.target).entries());
    ask(ending ? "/api/actions/break-glass/end" : "/api/actions/break-glass/open", breakGlassBody(fields, ending));
  });

  document.getElementById("touch-action").addEventListener("click", () => {
    if (asking === null) {
      return;
    }
    const { action, options } = asking;
    asking = null;
    press("touch-action", false);
    navigator.credentials.get({ publicKey: requestOptions(options) }).then(
      async (credential) => {
        const answer = await post("/api/actions/approve", { action, credential: credentialJson(credential) });
        document.getElementById("confirm").hidden = true;
        if (answer.status === 401) {
          await openSignIn();
        } else if (answer.status !== 200) {
          say(answer.status === 400 ? texts.refused : texts.lost);
        } else if (!answer.body.started) {
          say(texts.approvedOnly);
          document.getElementById("not-started").hidden = false;
          await openActions();
        } else {
          say(texts.approved);
          await follow(action);
        }
      },
      () => say(texts.refused),
    );
  });

  document.getElementById("cancel-action").addEventListener("click", () => {
    asking = null;
    press("touch-action", false);
    document.getElementById("confirm").hidden = true;
    say(null);
  });

  document.getElementById("run-again").addEventListener("click", async () => {
    const answer = await post("/api/actions/run", {});
    if (answer.status === 200 && answer.body.started) {
      document.getElementById("not-started").hidden = true;
      say(texts.approved);
      await openActions();
    } else {
      say(answer.status === 200 ? texts.notStartedAgain : texts.lost);
    }
  });

  document.getElementById("sign-out").addEventListener("click", async () => {
    await post("/api/sign-out", {});
    say(texts.signedOut);
    await openSignIn();
  });

  // The enrolment's token leaves the address bar before anything else: a link is used once.
  const token = enrolmentToken(window.location.hash);
  if (window.location.hash !== "") {
    history.replaceState(null, "", window.location.pathname);
  }
  if (token !== null) {
    openEnrolment(token);
  } else {
    openHome();
  }
}
