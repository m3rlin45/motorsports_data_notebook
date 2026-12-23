import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import vm from "node:vm";

const read = (name) => readFileSync(new URL(`../../signin_web/${name}`, import.meta.url), "utf8");

function elements(html) {
  const found = new Map();
  for (const [, tag, attributes] of html.matchAll(/<([a-z]+)\b([^>]*\bid="[^"]+"[^>]*)>/g)) {
    const id = /\bid="([^"]+)"/.exec(attributes)[1];
    const listeners = {};
    found.set(id, {
      tag,
      hidden: /\shidden\b/.test(attributes),
      disabled: false,
      textContent: "",
      value: "",
      href: /\bhref="([^"]*)"/.exec(attributes)?.[1] ?? "",
      listeners,
      addEventListener(type, listener) {
        (listeners[type] ??= []).push(listener);
      },
      fire(type, event = {}) {
        for (const listener of listeners[type] ?? []) {
          listener(event);
        }
      },
    });
  }
  return found;
}

const answer = (status, body = null) => ({ status, ok: status >= 200 && status < 300, json: async () => body });

function load(page, { hash = "", answers = {}, create } = {}) {
  const found = elements(read(`${page}.html`));
  const sent = [];
  const replaced = [];
  const asked = [];
  const context = {
    atob,
    btoa,
    URL,
    URLSearchParams,
    console,
    Date,
    setTimeout: () => 0,
    clearTimeout: () => {},
    document: {
      getElementById(id) {
        const element = found.get(id);
        if (element === undefined) {
          throw new Error(`${page}.html has no element ${id}`);
        }
        return element;
      },
    },
    location: { hash, pathname: `/${page}` },
    history: { replaceState: (state, title, address) => replaced.push(address) },
    navigator: {
      credentials: {
        create(options) {
          asked.push(options);
          return create();
        },
      },
    },
    PublicKeyCredential: { parseCreationOptionsFromJSON: (json) => ({ parsed: json }) },
    async fetch(path, init) {
      sent.push({ path, init, body: JSON.parse(init.body) });
      const next = answers[path];
      const given = typeof next === "function" ? next() : next;
      if (given === undefined) {
        throw new TypeError("no answer");
      }
      return given;
    },
  };
  context.window = context;
  vm.createContext(context);
  vm.runInContext(read("common.js"), context, { filename: "common.js" });
  vm.runInContext(read(`${page}.js`), context, { filename: `${page}.js` });
  return { found, sent, replaced, asked, shown: (id) => !found.get(id).hidden, text: (id) => found.get(id).textContent };
}

const settle = async () => {
  for (let i = 0; i < 20; i++) {
    await new Promise((resolve) => setImmediate(resolve));
  }
};

const token = "A".repeat(42) + "w";

test("the ask sends the address as typed and says one thing whatever became of it", async () => {
  const page = load("recover", { answers: { "/api/recovery/ask": answer(200, {}) } });
  page.found.get("address").value = "  Ada@Example.com ";

  page.found.get("ask").fire("click");
  assert.equal(page.shown("sending"), true);
  assert.equal(page.found.get("ask").disabled, true);
  await settle();

  assert.deepEqual(
    page.sent.map((request) => [request.path, request.body, request.init.headers["X-Inferno"], request.init.credentials]),
    [["/api/recovery/ask", { address: "Ada@Example.com" }, "1", "omit"]],
  );
  assert.equal(page.shown("asking"), false);
  assert.equal(page.shown("sending"), false);
  assert.equal(page.shown("asked"), true);
  assert.equal(page.shown("problem"), false);
});

test("an address the service refuses can be corrected, and a service that does not answer is said", async () => {
  const answers = { "/api/recovery/ask": answer(400) };
  const page = load("recover", { answers });
  page.found.get("address").value = "ada";

  page.found.get("address").fire("keydown", { key: "Enter", preventDefault() {} });
  await settle();
  assert.equal(page.shown("asked"), false);
  assert.equal(page.found.get("ask").disabled, false);
  assert.match(page.text("problem"), /Check the email address/);

  answers["/api/recovery/ask"] = undefined;
  page.found.get("ask").fire("click");
  await settle();
  assert.match(page.text("problem"), /The service is temporarily unavailable/);
  assert.equal(page.sent.length, 2);
});

test("an ask the service had no room for says to try again in a moment, and can be sent again", async () => {
  const answers = { "/api/recovery/ask": answer(503, { error: "busy" }) };
  const page = load("recover", { answers });
  page.found.get("address").value = "ada@example.com";

  page.found.get("ask").fire("click");
  await settle();
  assert.equal(page.shown("asked"), false);
  assert.equal(page.found.get("ask").disabled, false);
  assert.match(page.text("problem"), /Try again in a moment/);

  answers["/api/recovery/ask"] = answer(200, {});
  page.found.get("ask").fire("click");
  await settle();
  assert.equal(page.shown("asked"), true);
  assert.equal(page.shown("problem"), false);
  assert.equal(page.sent.length, 2);
});

test("an empty address is not sent", async () => {
  const page = load("recover");
  page.found.get("address").value = "   ";

  page.found.get("ask").fire("click");
  await settle();

  assert.equal(page.sent.length, 0);
  assert.match(page.text("problem"), /Enter your account's email address/);
});

test("Use a different email reopens the form and sends only after a new submission", async () => {
  const page = load("recover", { answers: { "/api/recovery/ask": answer(200, {}) } });
  assert.equal(page.found.get("back-to-sign-in").href, "/account");
  const email = page.found.get("address");
  email.value = "ada@example.com";
  page.found.get("ask").fire("click");
  await settle();
  assert.equal(page.shown("asked"), true);

  page.found.get("different-email").fire("click");
  await settle();
  assert.equal(page.shown("asking"), true);
  assert.equal(page.shown("asked"), false);
  assert.equal(email.value, "");
  assert.equal(page.sent.length, 1);

  email.value = "new@example.com";
  page.found.get("ask").fire("click");
  await settle();
  assert.deepEqual(page.sent.map((request) => request.body), [{ address: "ada@example.com" }, { address: "new@example.com" }]);
});

const options = { rp: { id: "auth.staging.inferno.racing" }, challenge: "AAAA", user: { id: "AAAA", name: "ada@example.com", displayName: "ada@example.com" } };

const credential = { id: "cred", toJSON: () => ({ id: "cred", rawId: "cred", type: "public-key", response: { clientDataJSON: "x", attestationObject: "y" }, clientExtensionResults: {} }) };

test("the link's token is taken out of the address bar, opens the ceremony, and saves the new passkey", async () => {
  const page = load("recovery", {
    hash: `#${token}`,
    answers: {
      "/api/recovery/open": answer(200, { ceremony: "c-1", options, address: "ada@example.com" }),
      "/api/recovery/finish": answer(200, { recovered: true }),
      "/api/web-app": answer(200, { webApp: "https://staging.inferno.racing" }),
    },
    create: async () => credential,
  });
  await settle();

  assert.deepEqual(page.replaced, ["/recovery"]);
  assert.deepEqual(page.sent.map((request) => [request.path, request.body]), [["/api/recovery/open", { token }]]);
  assert.equal(page.shown("recovering"), true);
  assert.equal(page.text("account"), "ada@example.com");
  assert.equal(page.found.get("save").disabled, false);

  page.found.get("save").fire("click");
  assert.deepEqual(JSON.parse(JSON.stringify(page.asked)), [{ publicKey: { parsed: options } }]);
  await settle();

  assert.equal(page.sent[1].path, "/api/recovery/finish");
  assert.equal(page.sent[1].body.token, token);
  assert.equal(page.sent[1].body.ceremony, "c-1");
  assert.equal(page.sent[1].body.credential.id, "cred");
  assert.equal(page.shown("recovering"), false);
  assert.equal(page.shown("saved"), true);
  assert.equal(page.found.get("app").href, "https://staging.inferno.racing");
});

test("a link that is used, replaced or expired says so and offers a new one", async () => {
  const page = load("recovery", { hash: `#${token}`, answers: { "/api/recovery/open": answer(400) } });
  await settle();

  assert.equal(page.shown("recovering"), false);
  assert.match(page.text("problem"), /recovery link is no longer valid/);
  assert.equal(page.shown("ask-again"), true);
  assert.equal(page.found.get("ask-again").href, "/recover");
});

test("a page opened without a token asks for the mail's link and sends nothing", async () => {
  for (const hash of ["", "#", "#short", `#${token}x`, `#${token.slice(1)}.`]) {
    const page = load("recovery", { hash });
    await settle();

    assert.equal(page.sent.length, 0, hash);
    assert.match(page.text("problem"), /Open the link from your recovery email/, hash);
    assert.equal(page.shown("ask-again"), true, hash);
  }
});

test("a passkey the service did not take is not kept, and a fresh ceremony is opened", async () => {
  let opened = 0;
  const page = load("recovery", {
    hash: `#${token}`,
    answers: {
      "/api/recovery/open": () => answer(200, { ceremony: `c-${++opened}`, options, address: "ada@example.com" }),
      "/api/recovery/finish": answer(400),
    },
    create: async () => credential,
  });
  await settle();

  page.found.get("save").fire("click");
  await settle();

  assert.match(page.text("problem"), /couldn't save your new passkey/);
  assert.equal(page.shown("saved"), false);
  assert.deepEqual(page.sent.map((request) => request.path), ["/api/recovery/open", "/api/recovery/finish", "/api/recovery/open"]);
});

test("recovery protection distinguishes a refused change from a committed or uncertain recovery", async () => {
  for (const [error, message, retry] of [
    ["protection-not-applied", /Previous access may remain in effect/, true],
    ["protection-incomplete", /Your change was made.*Do not repeat the change/, false],
    ["protection-unknown", /uncertain.*before trying again/, false],
  ]) {
    const page = load("recovery", {
      hash: `#${token}`,
      answers: {
        "/api/recovery/open": answer(200, { ceremony: "c-1", options, address: "ada@example.com" }),
        "/api/recovery/finish": answer(503, { error }),
      },
      create: async () => credential,
    });
    await settle();

    page.found.get("save").fire("click");
    await settle();
    assert.match(page.text("problem"), message);
    assert.equal(page.shown("recovering"), false);
    assert.equal(page.shown("saved"), false);
    assert.equal(page.shown("retry"), retry);
    assert.equal(page.shown("check-account"), !retry);
    assert.equal(page.found.get("save").disabled, true);
    page.found.get("save").fire("click");
    await settle();
    assert.deepEqual(page.sent.map((request) => request.path), ["/api/recovery/open", "/api/recovery/finish"]);
  }
});
