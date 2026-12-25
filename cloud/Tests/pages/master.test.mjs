import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import vm from "node:vm";

const source = readFileSync(new URL("../../Master/pages/master.js", import.meta.url), "utf8");
const html = readFileSync(new URL("../../Master/pages/index.html", import.meta.url), "utf8");
const page = vm.createContext();
vm.runInContext(source, page, { filename: "master.js" });
const plain = (value) => JSON.parse(JSON.stringify(value));

class Element {
  hidden = false;
  textContent = "";
  value = "";
  open = false;
  children = [];
  listeners = new Map();

  addEventListener(event, listener) { this.listeners.set(event, listener); }
  setAttribute() {}
  replaceChildren(...children) { this.children = children; }
  append(...children) { this.children.push(...children); }
  reset() {}
  showModal() { this.open = true; }
  close() { this.open = false; }

  trigger(event, extra = {}) {
    this.listeners.get(event)({ target: this, preventDefault() {}, ...extra });
  }
}

const home = { name: "operator@example.test", teams: [{ id: "team-1", name: "Team One", status: "active" }] };
const staff = { id: "staff-1", name: "<b>Staff Member</b>" };
const recent = { actions: [], supportList: [staff] };
const activeSession = [
  ["/api/home", 200, home],
  ["/api/actions", 200, recent],
];

function consoleWith(...responses) {
  const elements = new Map(Array.from(html.matchAll(/id="([^"]+)"/g), ([, id]) => [id, new Element()]));
  const get = (id) => {
    assert.ok(elements.has(id), "missing element #" + id);
    return elements.get(id);
  };
  for (const id of ["identity", "sign-in", "home", "not-started"]) get(id).hidden = true;
  const calls = [];
  const failures = [];
  let clock = 0;
  const context = vm.createContext({
    document: { getElementById: get, createElement: () => new Element() },
    window: new Element(),
    FormData: function (form) { return Object.entries(form.fields); },
    setTimeout: () => 1,
    clearTimeout() {},
    Date: class extends Date { static now() { return clock; } },
    fetch: async (path, request) => {
      calls.push({ path, body: JSON.parse(request.body) });
      const next = responses.shift();
      if (next?.[0] !== path) {
        failures.push("Unexpected request " + path);
        throw new Error("Unexpected request " + path);
      }
      const [, status, body] = next;
      if (status === 0) throw new Error("Connection lost");
      return { status, ok: status === 200, json: async () => body };
    },
  });
  vm.runInContext(source, context, { filename: "master.js" });
  return {
    calls,
    get,
    advance: (milliseconds) => { clock += milliseconds; },
    click: (id) => get(id).trigger("click"),
    submit: (id, fields, submitter) => {
      const form = get(id);
      form.fields = fields;
      form.trigger("submit", { submitter: { id: submitter } });
    },
    settle: async () => {
      await new Promise((resolve) => setImmediate(resolve));
      assert.deepEqual(failures, []);
    },
    assertDone: () => assert.deepEqual(responses, []),
  };
}

test("POST requests send only same-origin credentials and do not follow redirects", () => {
  assert.deepEqual(plain(page.requestOf({ action: "test" })), {
    method: "POST",
    credentials: "same-origin",
    headers: { "Content-Type": "application/json", "X-Inferno": "1" },
    body: '{"action":"test"}',
    cache: "no-store",
    redirect: "error",
  });
});

test("an authorized IAP operator enters automatically and sees their signed-in Google address", async () => {
  const ui = consoleWith(
    ["/api/home", 401],
    ["/api/sign-in", 200, { signedIn: true }],
    ...activeSession,
    ["/api/sign-out", 200, { signedOut: true }],
  );
  await ui.settle();
  assert.deepEqual(ui.calls.map(({ path }) => path), ["/api/home", "/api/sign-in", "/api/home", "/api/actions"]);
  assert.equal(ui.get("name").textContent, home.name);
  assert.equal(ui.get("identity").hidden, false);
  assert.equal(ui.get("home").hidden, false);

  ui.click("sign-out");
  await ui.settle();
  assert.equal(ui.get("identity").hidden, true);
  assert.equal(ui.get("home").hidden, true);
  assert.equal(ui.get("name").textContent, "");
  assert.equal(ui.get("sign-in").hidden, false);
  assert.equal(ui.calls.at(-1).path, "/api/sign-out");
  ui.assertDone();
});

test("refused IAP access stays closed and never calls the sign-in or actions APIs", async () => {
  const ui = consoleWith(["/api/home", 403]);
  await ui.settle();
  assert.equal(ui.get("home").hidden, true);
  assert.equal(ui.get("identity").hidden, true);
  assert.match(ui.get("said").textContent, /access was denied/i);
  ui.assertDone();
});

const fields = { team: "team-1", supportPerson: "staff-1", hours: "4", reason: "Investigating a report of abuse" };

for (const example of [
  {
    id: "break-glass-open",
    verb: "grant",
    route: "/api/actions/break-glass/open",
    body: { ...fields, hours: 4 },
    sentence: "Open emergency access for Staff Member on Team One for 4 hours. Reason: Investigating a report of abuse.",
  },
  {
    id: "break-glass-end",
    verb: "end of access",
    route: "/api/actions/break-glass/end",
    body: { team: fields.team, supportPerson: fields.supportPerson },
    sentence: "End emergency access for Staff Member on Team One.",
  },
]) {
  test("the emergency " + example.verb + " requires review and a dedicated approval click", async () => {
    const approval = { action: "pending-action", confirmation: "opaque-confirmation" };
    const ui = consoleWith(
      ...activeSession,
      [example.route, 200, { ...approval, sentence: example.sentence }],
      ["/api/actions/approve", 200, { approved: true, started: true }],
    );
    await ui.settle();
    ui.submit("break-glass", fields, example.id);
    await ui.settle();

    assert.equal(ui.get("confirm").open, true);
    assert.equal(ui.get("sentence").textContent, example.sentence);
    assert.deepEqual(ui.calls.at(-1), { path: example.route, body: example.body });

    ui.click("approve-action");
    ui.click("approve-action");
    await ui.settle();
    assert.deepEqual(ui.calls.at(-1), { path: "/api/actions/approve", body: approval });
    assert.equal(ui.get("confirm").open, false);
    assert.equal(ui.get("sentence").textContent, "");
    assert.match(ui.get("said").textContent, /approved/i);
    ui.assertDone();
  });
}

test("ending all access is reviewed before it is approved", async () => {
  const ui = consoleWith(...activeSession, [
    "/api/actions/end-all-access", 200, { action: "a", sentence: "Sign out every member.", confirmation: "one" },
  ]);
  await ui.settle();
  ui.click("end-all-access");
  await ui.settle();
  assert.deepEqual(ui.calls.at(-1), { path: "/api/actions/end-all-access", body: {} });
  assert.equal(ui.get("confirm").open, true);
  assert.equal(ui.get("sentence").textContent, "Sign out every member.");
  ui.assertDone();
});

test("canceling a review discards its approval, including an Escape press", async () => {
  const ui = consoleWith(...activeSession, [
    "/api/actions/break-glass/end", 200, { action: "a", sentence: "End access.", confirmation: "one" },
  ]);
  await ui.settle();
  ui.submit("break-glass", fields, "break-glass-end");
  await ui.settle();
  ui.get("confirm").trigger("cancel");
  ui.click("approve-action");
  await ui.settle();
  assert.equal(ui.get("confirm").open, false);
  assert.equal(ui.get("sentence").textContent, "");
  assert.match(ui.get("said").textContent, /canceled/);
  ui.assertDone();
});

test("an expired review cannot be approved even if the expiry timer has not run", async () => {
  const ui = consoleWith(...activeSession, [
    "/api/actions/break-glass/end", 200, { action: "a", sentence: "End access.", confirmation: "one" },
  ]);
  await ui.settle();
  ui.submit("break-glass", fields, "break-glass-end");
  await ui.settle();
  ui.advance(5 * 60 * 1000);
  ui.click("approve-action");
  await ui.settle();
  assert.equal(ui.get("confirm").open, false);
  assert.match(ui.get("said").textContent, /expired/);
  ui.assertDone();
});

for (const status of [0, 401]) {
  test("interrupted approval clears identity, forms, and confirmation (status " + status + ")", async () => {
    const ui = consoleWith(
      ...activeSession,
      ["/api/actions/break-glass/end", 200, { action: "a", sentence: "End access.", confirmation: "one" }],
      ["/api/actions/approve", status],
    );
    await ui.settle();
    ui.submit("break-glass", fields, "break-glass-end");
    await ui.settle();
    ui.click("approve-action");
    await ui.settle();
    ui.click("approve-action");
    assert.equal(ui.get("confirm").open, false);
    assert.equal(ui.get("home").hidden, true);
    assert.equal(ui.get("identity").hidden, true);
    assert.equal(ui.get("name").textContent, "");
    assert.equal(ui.get("sentence").textContent, "");
    assert.equal(ui.get("support-list").children.length, 0);
    ui.assertDone();
  });
}

test("a failed automatic session setup leaves the tool closed", async () => {
  const ui = consoleWith(["/api/home", 401], ["/api/sign-in", 200, { signedIn: false }]);
  await ui.settle();
  assert.equal(ui.get("home").hidden, true);
  assert.equal(ui.get("identity").hidden, true);
  ui.assertDone();
});

test("lists treat names and action outcomes as text", async () => {
  const action = { what: "Make the team <i>New</i>", operator: "Operator", askedAt: "2026-12-17T01:02:03Z", stands: "running", outcome: null };
  const ui = consoleWith(
    ["/api/home", 200, home],
    ["/api/actions", 200, { ...recent, actions: [action] }],
  );
  await ui.settle();
  assert.equal(ui.get("support-list").children[0].children[0].textContent, staff.name);
  assert.match(ui.get("actions-list").children[0].textContent, /^Make the team <i>New<\/i> · Operator · .+ \(running\)$/);
  ui.assertDone();
});

test("the operator page has no client storage, markup injection, or passkey APIs", () => {
  for (const word of ["localStorage", "sessionStorage", "indexedDB", "document.cookie", "innerHTML", "outerHTML", "insertAdjacentHTML", "XMLHttpRequest", "sendBeacon", "WebSocket", "EventSource", 'credentials: "omit"', "navigator.credentials", "/api/enrol", "/api/keys"]) {
    assert.ok(!source.includes(word), "master.js names " + word);
  }
  assert.equal(source.split("fetch(").length - 1, 1);
});
