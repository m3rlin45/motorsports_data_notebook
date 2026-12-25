import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import vm from "node:vm";
import { identityPopup } from "./identity-popup.mjs";

const read = (name) => readFileSync(new URL(`../../signin_web/${name}`, import.meta.url), "utf8");

function node(tag, attributes = "") {
  const listeners = {};
  return {
    tag,
    hidden: /\shidden\b/.test(attributes),
    disabled: false,
    textContent: "",
    className: "",
    href: /\bhref="([^"]*)"/.exec(attributes)?.[1] ?? "",
    children: [],
    append(...added) {
      this.children.push(...added);
    },
    replaceChildren(...added) {
      this.children = [...added];
    },
    querySelectorAll(tag) {
      const all = [];
      const walk = (each) => {
        for (const child of each.children ?? []) {
          if (typeof child === "object") {
            if (child.tag === tag) {
              all.push(child);
            }
            walk(child);
          }
        }
      };
      walk(this);
      return all;
    },
    addEventListener(type, listener) {
      (listeners[type] ??= []).push(listener);
    },
    fire(type, event = {}) {
      for (const listener of listeners[type] ?? []) {
        listener(event);
      }
    },
  };
}

function elements(html) {
  const found = new Map();
  for (const [, tag, attributes] of html.matchAll(/<([a-z0-9]+)\b([^>]*\bid="[^"]+"[^>]*)>/g)) {
    found.set(/\bid="([^"]+)"/.exec(attributes)[1], node(tag, attributes));
  }
  return found;
}

const textOf = (shown) => (typeof shown === "string" ? shown : [shown.textContent, ...shown.children.map(textOf)].join(""));

const answer = (status, body = null) => ({ status, ok: status >= 200 && status < 300, json: async () => body });

const settle = async () => {
  for (let i = 0; i < 20; i++) {
    await new Promise((resolve) => setImmediate(resolve));
  }
};

const options = { rpId: "auth.staging.inferno.racing", challenge: "AAAA" };
const credential = {
  id: "cred",
  toJSON: () => ({ id: "cred", rawId: "cred", type: "public-key", response: { clientDataJSON: "x", authenticatorData: "y", signature: "z" }, clientExtensionResults: {} }),
};
const pass = "P".repeat(42) + "w";
const challenge = "C".repeat(42) + "A";
const alpha = "0193b6a0-0000-7000-8000-000000000001";

async function opened({ finished = {}, more = {}, get = async () => credential, hash, visible = true, focused = true } = {}) {
  const asked = [];
  const timers = [];
  const listeners = {};
  const found = elements(read("index.html"));
  const sent = [];
  const answers = {
    "/api/sign-in/begin": answer(200, { ceremony: "c-1", options }),
    "/api/sign-in/finish": answer(200, { pass, ...finished }),
    ...more,
  };
  const context = {
    atob,
    btoa,
    URL,
    URLSearchParams,
    console,
    setTimeout: (run) => timers.push(run),
    clearTimeout: () => {},
    addEventListener: (type, listener) => (listeners[type] ??= []).push(listener),
    document: {
      visibilityState: visible ? "visible" : "hidden",
      hasFocus: () => focused,
      getElementById(id) {
        const element = found.get(id);
        if (element === undefined) {
          throw new Error(`index.html has no element ${id}`);
        }
        return element;
      },
      createElement: (tag) => node(tag),
    },
    location: { hash: hash ?? "#" + new URLSearchParams({ challenge, state: "s" }).toString(), pathname: "/", replace() {} },
    history: { replaceState() {} },
    navigator: { credentials: { get: (options) => { asked.push(options); return get(asked.length); } } },
    PublicKeyCredential: { parseRequestOptionsFromJSON: (json) => ({ parsed: json }) },
    async fetch(path, init) {
      sent.push({ path, body: JSON.parse(init.body) });
      if (answers[path] === undefined) {
        throw new TypeError("no answer");
      }
      return typeof answers[path] === "function" ? answers[path]() : answers[path];
    },
  };
  context.window = context;
  context.AbortController = AbortController;
  const check = identityPopup(context.document);
  vm.createContext(context);
  vm.runInContext(read("common.js"), context, { filename: "common.js" });
  vm.runInContext(read("sign-in.js"), context, { filename: "sign-in.js" });
  await settle();
  return {
    found, check, asked, document: context.document,
    fire: (type, event) => listeners[type]?.forEach((listener) => listener(event)),
    async click(id) { found.get(id).fire("click"); await settle(); },
    async renewal() { timers.at(-1)(); await settle(); },
    paths: () => sent.map((request) => request.path), shown: (id) => !found.get(id).hidden, text: (id) => textOf(found.get(id)),
  };
}

const signedIn = (finished, more) => opened({ finished, more });
const refusal = () => Promise.reject(Object.assign(new Error(), { name: "NotAllowedError" }));
const never = () => new Promise(() => {});
const count = (page, path) => page.paths().filter((each) => each === path).length;

test("a team being deleted is listed under the teams to pick, with no button, and its owner is sent to the account page", async () => {
  const page = await signedIn({
    teams: [{ id: alpha, name: "Alpha Racing", role: "driver" }],
    deleting: [
      { name: "<b>Bravo</b>", own: true },
      { name: "Charlie Racing", own: false },
    ],
  });

  assert.equal(page.shown("teams"), true);
  assert.equal(page.shown("teams-question"), true);
  assert.equal(page.shown("no-team"), false);
  assert.deepEqual(page.paths(), ["/api/sign-in/begin", "/api/web-app", "/api/sign-in/finish"]);
  const items = page.found.get("team-list").children;
  assert.equal(items.length, 3);
  assert.equal(items[0].children[0].tag, "button");
  assert.equal(items[1].className, "deleting");
  assert.equal(textOf(items[1]), "<b>Bravo</b> is scheduled for deletion. Restore team");
  assert.equal(items[1].children[0].textContent, "<b>Bravo</b>");
  assert.equal(items[1].children[2].href, "/account");
  assert.equal(textOf(items[2]), "Charlie Racing is scheduled for deletion by its owner.");
  assert.equal(page.found.get("team-list").querySelectorAll("button").length, 1);
});

test("an account whose one team is being deleted is shown it, not told it has no team, and nothing is picked", async () => {
  const page = await signedIn({ teams: [], deleting: [{ name: "Alpha Racing", own: true }] });

  assert.equal(page.shown("no-team"), false);
  assert.equal(page.shown("teams"), true);
  assert.equal(page.shown("teams-question"), false);
  assert.equal(page.text("team-list"), "Alpha Racing is scheduled for deletion. Restore team");
  assert.deepEqual(page.paths(), ["/api/sign-in/begin", "/api/web-app", "/api/sign-in/finish"]);
});

test("one team to pick and one being deleted: the list is shown and nothing is picked for the account", async () => {
  const page = await signedIn({ teams: [{ id: alpha, name: "Alpha Racing", role: "owner" }], deleting: [{ name: "Bravo Racing", own: false }] });

  assert.equal(page.shown("teams"), true);
  assert.deepEqual(page.paths(), ["/api/sign-in/begin", "/api/web-app", "/api/sign-in/finish"]);
});

test("one team and none being deleted is picked at once; none at all is no team", async () => {
  const one = await signedIn(
    { teams: [{ id: alpha, name: "Alpha Racing", role: "owner" }], deleting: [] },
    { "/api/sign-in/team": answer(400) },
  );
  assert.deepEqual(one.paths(), ["/api/sign-in/begin", "/api/web-app", "/api/sign-in/finish", "/api/sign-in/team", "/api/sign-in/begin"]);

  const none = await signedIn({ teams: [], deleting: [] });
  assert.equal(none.shown("no-team"), true);
  assert.equal(none.shown("teams"), false);
});

test("opened by the app, the page asks for the passkey once by itself, and a refused prompt offers Try again, which signs in", async () => {
  const page = await opened({ finished: { teams: [], deleting: [] }, get: (time) => (time === 1 ? refusal() : credential) });
  assert.equal(page.asked.length, 1);
  assert.equal(page.check.state, "failed");
  assert.equal(page.check.line, "The passkey prompt didn't open, was closed or timed out. Try again.");
  await page.renewal();
  assert.equal(count(page, "/api/sign-in/begin"), 2);
  assert.equal(page.asked.length, 1, "The renewed ceremony waits for a press");

  page.check.press("Try again");
  await settle();
  assert.equal(page.asked.length, 2);
  assert.equal(page.shown("no-team"), true);
});

test("after Cancel, and after a renewal, only the button asks again", async () => {
  const page = await opened({ finished: { teams: [], deleting: [] }, get: (time) => (time === 1 ? never() : credential) });
  assert.equal(page.check.state, "waiting");
  page.check.press("Cancel");
  await settle();
  await page.renewal();
  assert.equal(page.asked.length, 1);
  assert.equal(page.check.open, false);

  await page.click("sign-in");
  assert.equal(page.asked.length, 2);
  assert.equal(page.shown("no-team"), true);
});

test("a passkey the service refuses, and a ceremony that could not begin, are not followed by a prompt", async () => {
  const refused = await opened({ more: { "/api/sign-in/finish": answer(400) } });
  assert.equal(count(refused, "/api/sign-in/begin"), 2);
  assert.equal(refused.asked.length, 1);
  assert.equal(refused.check.open, false);
  assert.equal(refused.text("problem"), "We couldn't verify that passkey. Try again.");
  assert.equal(refused.found.get("sign-in").disabled, false);

  let begins = 0;
  const busy = await opened({ more: { "/api/sign-in/begin": () => (++begins === 1 ? answer(503) : answer(200, { ceremony: "c-2", options })) } });
  await busy.click("retry");
  assert.equal(busy.shown("ready"), true);
  assert.equal(busy.asked.length, 0);
});

test("no prompt without the app's request, in a hidden or unfocused tab, or on a page left before it was ready", async () => {
  const direct = await opened({ hash: "" });
  assert.equal(direct.shown("no-app"), true);
  assert.deepEqual([direct.asked.length, count(direct, "/api/sign-in/begin")], [0, 0]);

  for (const away of [{ visible: false }, { focused: false }]) {
    const page = await opened({ finished: { teams: [], deleting: [] }, ...away });
    page.document.visibilityState = "visible";
    page.document.hasFocus = () => true;
    await page.renewal();
    assert.equal(page.asked.length, 0);
    await page.click("sign-in");
    assert.equal(page.asked.length, 1);
    assert.equal(page.shown("no-team"), true);
  }

  const begun = Promise.withResolvers();
  const left = await opened({ more: { "/api/sign-in/begin": () => begun.promise } });
  left.fire("pagehide", { persisted: true });
  begun.resolve(answer(200, { ceremony: "c-1", options }));
  await settle();
  assert.equal(left.shown("ready"), true);
  assert.equal(left.asked.length, 0);
});
