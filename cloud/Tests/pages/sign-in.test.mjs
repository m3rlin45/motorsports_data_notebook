// The sign-in host's sign-in page (cloud/signin_web/index.html and sign-in.js) outside a browser:
// its script runs after common.js in a context of its own, against the elements its HTML file has
// (by id, hidden or not as the file says), a stand-in for fetch and for the browser's passkey
// dialog. What is held here is the list of the account's teams after the passkey: the teams to
// pick, and apart from them the teams being deleted (#433, ruling 107). Run by
// `just cloud-pages-test` and by build-cloud.yml.
import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import vm from "node:vm";

const read = (name) => readFileSync(new URL(`../../signin_web/${name}`, import.meta.url), "utf8");

// A node the page makes, or one of its HTML file's: text is only ever text.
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

// The elements the page's HTML has, by id: an element the script asks for that the page lacks fails.
function elements(html) {
  const found = new Map();
  for (const [, tag, attributes] of html.matchAll(/<([a-z0-9]+)\b([^>]*\bid="[^"]+"[^>]*)>/g)) {
    found.set(/\bid="([^"]+)"/.exec(attributes)[1], node(tag, attributes));
  }
  return found;
}

// What a node shows, as text: its own and its children's, in order.
const textOf = (shown) => (typeof shown === "string" ? shown : [shown.textContent, ...shown.children.map(textOf)].join(""));

// A response as fetch gives one.
const answer = (status, body = null) => ({ status, ok: status >= 200 && status < 300, json: async () => body });

// Lets every awaited step of the page run.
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

// The page opened by the web app, signed in with the passkey: the finish answers what is given.
async function signedIn(finished, more = {}) {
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
    setTimeout: () => 0,
    clearTimeout: () => {},
    document: {
      getElementById(id) {
        const element = found.get(id);
        if (element === undefined) {
          throw new Error(`index.html has no element ${id}`);
        }
        return element;
      },
      createElement: (tag) => node(tag),
    },
    location: { hash: "#" + new URLSearchParams({ challenge, state: "s" }).toString(), pathname: "/", replace() {} },
    history: { replaceState() {} },
    navigator: { credentials: { get: async () => credential } },
    PublicKeyCredential: { parseRequestOptionsFromJSON: (json) => ({ parsed: json }) },
    async fetch(path, init) {
      sent.push({ path, body: JSON.parse(init.body) });
      if (answers[path] === undefined) {
        throw new TypeError("no answer");
      }
      return answers[path];
    },
  };
  context.window = context;
  vm.createContext(context);
  vm.runInContext(read("common.js"), context, { filename: "common.js" });
  vm.runInContext(read("sign-in.js"), context, { filename: "sign-in.js" });
  await settle();
  found.get("sign-in").fire("click");
  await settle();
  return { found, paths: () => sent.map((request) => request.path), shown: (id) => !found.get(id).hidden, text: (id) => textOf(found.get(id)) };
}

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
  assert.equal(textOf(items[1]), "<b>Bravo</b>: you are deleting it. Restore it on your account page.");
  assert.equal(items[1].children[0].textContent, "<b>Bravo</b>");
  assert.equal(items[1].children[2].href, "/account");
  assert.equal(textOf(items[2]), "Charlie Racing: being deleted by its owner.");
  assert.equal(page.found.get("team-list").querySelectorAll("button").length, 1);
});

test("an account whose one team is being deleted is shown it, not told it has no team, and nothing is picked", async () => {
  const page = await signedIn({ teams: [], deleting: [{ name: "Alpha Racing", own: true }] });

  assert.equal(page.shown("no-team"), false);
  assert.equal(page.shown("teams"), true);
  assert.equal(page.shown("teams-question"), false);
  assert.equal(page.text("team-list"), "Alpha Racing: you are deleting it. Restore it on your account page.");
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
