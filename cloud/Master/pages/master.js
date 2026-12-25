"use strict";

const reviewLifetime = 5 * 60 * 1000;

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

async function post(path, body) {
  try {
    const response = await fetch(path, requestOf(body));
    return { status: response.status, body: response.ok ? await response.json() : null };
  } catch {
    return { status: 0, body: null };
  }
}

function actionLine(action) {
  const askedAt = new Date(action.askedAt).toLocaleString();
  const line = action.what + " · " + action.operator + " · " + askedAt + " (" + action.stands + ")";
  return action.outcome === null ? line : line + ". " + action.outcome;
}

function breakGlassBody(fields, ending) {
  const chosen = { team: fields.team, supportPerson: fields.supportPerson };
  return ending ? chosen : { ...chosen, hours: Number(fields.hours), reason: fields.reason };
}

function choicesOf(items) {
  return items.map((item) => ({
    value: item.id,
    text: item.name + (item.status === undefined ? "" : " (" + item.status + ")") + " · " + item.id,
  }));
}

function startConsole() {
  const status = document.getElementById("said");
  const element = (id) => document.getElementById(id);
  const home = element("home");
  const actionsPanel = element("actions");
  const identity = element("identity");
  const signInPanel = element("sign-in");
  const signInButton = element("google-sign-in");
  const signOutButton = element("sign-out");
  const dialog = element("confirm");
  const approveButton = element("approve-action");
  const sentence = element("sentence");
  const retry = element("not-started");

  let active = true;
  let working = false;
  let review = null;
  let reviewTimer;
  let followTimer;

  async function send(path, body) {
    const answer = await post(path, body);
    return active ? answer : { status: 0, body: null };
  }

  function say(text) {
    status.textContent = text ?? "";
    status.hidden = text === null;
  }

  function clearReview() {
    review = null;
    clearTimeout(reviewTimer);
    sentence.textContent = "";
    if (dialog.open) dialog.close();
  }

  function leaveConsole() {
    clearReview();
    clearTimeout(followTimer);
    home.hidden = true;
    identity.hidden = true;
    retry.hidden = true;
    element("name").textContent = "";
    for (const id of ["teams", "support-list", "actions-list", "break-glass-team", "break-glass-person"]) {
      element(id).replaceChildren();
    }
    for (const id of ["make-team", "support-add", "break-glass"]) {
      element(id).reset();
    }
  }

  function fail(status) {
    leaveConsole();
    signInPanel.hidden = status === 403;
    if (status === 401) {
      say("Your console session expired. Continue with Google to sign in.");
    } else if (status === 403) {
      say("Access was denied. Open the console with an authorized Google account.");
    } else {
      say("The console couldn't verify your session. Reload if Google asks you to sign in.");
    }
  }

  async function run(task) {
    if (!active || working) return;
    working = true;
    actionsPanel.inert = true;
    signInButton.disabled = signOutButton.disabled = approveButton.disabled = true;
    try {
      await task();
    } catch {
      fail(0);
    } finally {
      working = false;
      actionsPanel.inert = false;
      signInButton.disabled = signOutButton.disabled = approveButton.disabled = false;
    }
  }

  function textList(id, lines, empty) {
    element(id).replaceChildren(
      ...(lines.length === 0 ? [empty] : lines).map((line) => Object.assign(document.createElement("li"), { textContent: line })),
    );
  }

  function fill(id, items, placeholder) {
    const select = element(id);
    const chosen = select.value;
    const options = [{ value: "", text: placeholder }, ...choicesOf(items)];
    select.replaceChildren(...options.map((option) => Object.assign(document.createElement("option"), { value: option.value, textContent: option.text })));
    select.value = options.some((option) => option.value === chosen) ? chosen : "";
  }

  async function refreshActions() {
    const answer = await send("/api/actions", {});
    if (answer.status !== 200 || !Array.isArray(answer.body?.supportList) || !Array.isArray(answer.body?.actions)) {
      fail(answer.status);
      return null;
    }

    const { supportList, actions } = answer.body;
    const list = element("support-list");
    if (supportList.length === 0) {
      textList("support-list", [], "No staff on the support list.");
    } else {
      list.replaceChildren(...supportList.map((person) => {
        const item = document.createElement("li");
        const name = Object.assign(document.createElement("span"), { textContent: person.name });
        const remove = Object.assign(document.createElement("button"), { type: "button", textContent: "Review removal" });
        remove.setAttribute("aria-label", "Review removing " + person.name + " from the support list");
        remove.addEventListener("click", () => ask("/api/actions/support-person/remove", { supportPerson: person.id }));
        item.append(name, remove);
        return item;
      }));
    }
    fill("break-glass-person", supportList, "Choose a staff member");
    textList("actions-list", actions.map(actionLine), "No recent actions.");
    return actions;
  }

  async function openHome(enterIfNeeded) {
    let answer = await send("/api/home", {});
    if (answer.status === 401 && enterIfNeeded) {
      const signed = await send("/api/sign-in", {});
      if (signed.status !== 200 || signed.body?.signedIn !== true) {
        fail(signed.status);
        return;
      }
      answer = await send("/api/home", {});
    }
    if (answer.status !== 200 || typeof answer.body?.name !== "string" || !answer.body.name || !Array.isArray(answer.body.teams)) {
      fail(answer.status);
      return;
    }
    if (await refreshActions() === null) return;

    const { name, teams } = answer.body;
    element("name").textContent = name;
    textList("teams", teams.map((team) => team.name + " (" + team.status + ")"), "No teams.");
    fill("break-glass-team", teams, "Choose a team");
    say(null);
    signInPanel.hidden = true;
    identity.hidden = false;
    home.hidden = false;
  }

  function expireReview() {
    clearReview();
    say("This review expired. Review the action again to approve it.");
  }

  function ask(route, body) {
    if (home.hidden || review !== null) return;
    return run(async () => {
      const expires = Date.now() + reviewLifetime;
      const answer = await send(route, body);
      if (answer.status === 400) {
        say("The action was refused. Check the details and review again.");
        return;
      }
      if (answer.status !== 200 || ![answer.body?.action, answer.body?.sentence, answer.body?.confirmation]
        .every((value) => typeof value === "string" && value.length > 0)) {
        fail(answer.status);
        return;
      }
      if (Date.now() >= expires) {
        expireReview();
        return;
      }
      const { action, confirmation } = answer.body;
      review = { action, confirmation, expires };
      sentence.textContent = answer.body.sentence;
      say(null);
      dialog.showModal();
      reviewTimer = setTimeout(expireReview, expires - Date.now());
    });
  }

  function follow(id, remaining = 40) {
    clearTimeout(followTimer);
    if (home.hidden) return;
    if (remaining === 0) {
      say("Action pending. Check recent actions for updates.");
      return;
    }
    followTimer = setTimeout(() => {
      if (home.hidden) return;
      if (working || review !== null) {
        follow(id, remaining);
        return;
      }
      run(async () => {
        const actions = await refreshActions();
        if (actions === null) return;
        const action = actions.find((each) => each.id === id);
        if (action?.stands === "ended") {
          say(action.outcome ?? "The action ended. Check recent actions for details.");
        } else {
          follow(id, remaining - 1);
        }
      });
    }, 3000);
  }

  function cancelReview() {
    clearReview();
    say("Approval canceled.");
  }

  element("cancel-action").addEventListener("click", cancelReview);
  dialog.addEventListener("cancel", (event) => {
    event.preventDefault();
    cancelReview();
  });

  approveButton.addEventListener("click", () => {
    if (home.hidden || working || review === null) return;
    if (Date.now() >= review.expires) {
      expireReview();
      return;
    }
    const { action, confirmation } = review;
    clearReview();
    say("Approving action…");
    run(async () => {
      const answer = await send("/api/actions/approve", { action, confirmation });
      if (answer.status === 400) {
        say("Approval was refused. Review the action again.");
      } else if (answer.status !== 200 || answer.body?.approved !== true || typeof answer.body.started !== "boolean") {
        fail(answer.status);
        if (answer.status !== 401 && answer.status !== 403) {
          say("The approval result is unknown. Reopen the console and check recent actions before trying again.");
        }
      } else if (answer.body.started) {
        retry.hidden = true;
        say("Action approved. Job started.");
        follow(action);
      } else {
        retry.hidden = false;
        say("Action approved. The job couldn't start.");
        await refreshActions();
      }
    });
  });

  for (const [form, route] of [
    ["make-team", "/api/actions/make-team"],
    ["support-add", "/api/actions/support-person/add"],
  ]) {
    element(form).addEventListener("submit", (event) => {
      event.preventDefault();
      ask(route, Object.fromEntries(new FormData(event.target)));
    });
  }

  element("break-glass").addEventListener("submit", (event) => {
    event.preventDefault();
    const ending = event.submitter?.id === "break-glass-end";
    const fields = Object.fromEntries(new FormData(event.target));
    if (!fields.team || !fields.supportPerson) {
      say("Choose a team and a staff member.");
      return;
    }
    ask(ending ? "/api/actions/break-glass/end" : "/api/actions/break-glass/open", breakGlassBody(fields, ending));
  });

  element("end-all-access").addEventListener("click", () => ask("/api/actions/end-all-access", {}));

  element("run-again").addEventListener("click", () => {
    if (home.hidden || retry.hidden || review !== null) return;
    run(async () => {
      const answer = await send("/api/actions/run", {});
      if (answer.status !== 200 || typeof answer.body?.started !== "boolean") {
        fail(answer.status);
      } else if (answer.body.started) {
        retry.hidden = true;
        say("Job started.");
        await refreshActions();
      } else {
        say("The job still couldn't start.");
      }
    });
  });

  signInButton.addEventListener("click", () => run(() => openHome(true)));
  signOutButton.addEventListener("click", () => run(async () => {
    leaveConsole();
    say("Signing out…");
    const answer = await send("/api/sign-out", {});
    if (answer.status === 200 && answer.body?.signedOut === true) {
      signInPanel.hidden = false;
      say("Signed out of the console.");
    } else {
      fail(answer.status);
    }
  }));

  window.addEventListener("pagehide", () => {
    active = false;
    leaveConsole();
  });
  window.addEventListener("pageshow", (event) => {
    if (event.persisted) window.location.reload();
  });
  run(() => openHome(true));
}

if (typeof document !== "undefined") startConsole();
