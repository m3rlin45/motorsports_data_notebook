// The browser step of the acceptance run (#979; Browser.cs starts it): a headless Chrome with a
// virtual authenticator opens an invitation's link, enrols, is handed over to the web app and there
// uploads a file from the page. It is driven over the DevTools protocol, on a pipe that no other
// program can reach.
//
// Standard input: {"link", "file"}, the file's name or null for no upload. Standard output: one line,
// {"stage", "signedIn", "uploaded", "refused"}, of this file's own words, a route and a status. It
// never holds the link, or any text or address of a page. CHROME names a browser other than
// google-chrome.
import { spawn } from "node:child_process";
import { randomBytes } from "node:crypto";
import { mkdtemp, rm, writeFile } from "node:fs/promises";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { text } from "node:stream/consumers";
import { setTimeout as sleep } from "node:timers/promises";

const longestWait = 60_000;
const end = { stage: "starting Chrome", signedIn: false, uploaded: false, refused: null };
const { link, file } = JSON.parse(await text(process.stdin));
const folder = await mkdtemp(join(tmpdir(), "inferno-browser-"));
const chrome = spawn(
  process.env.CHROME ?? "google-chrome",
  ["--headless", "--remote-debugging-pipe", `--user-data-dir=${join(folder, "profile")}`, "--no-first-run", "about:blank"],
  { stdio: ["ignore", "ignore", "ignore", "pipe", "pipe"] },
);
const gone = new Promise((resolve) => {
  chrome.once("exit", resolve);
  chrome.once("error", resolve);
});

// The protocol on the pipe: JSON messages, each ended by a zero byte.
const waiting = new Map();
const asked = new Map();
let sent = 0;
let session;
let rest = "";
chrome.stdio[3].on("error", () => {});
chrome.stdio[4].setEncoding("utf8").on("data", (data) => {
  const messages = (rest + data).split("\0");
  rest = messages.pop();
  messages.map((message) => JSON.parse(message)).forEach(received);
});

function received({ id, method, params, result, error }) {
  if (id !== undefined) {
    const { resolve, reject } = waiting.get(id);
    waiting.delete(id);
    return error ? reject(new Error("refused by Chrome")) : resolve(result);
  }
  if (method === "Network.requestWillBeSent") {
    asked.set(params.requestId, called(params.request.url));
  } else if (method === "Network.responseReceived" && params.response.status >= 400) {
    refused(params.requestId, params.response.status);
  } else if (method === "Network.loadingFailed" && !params.canceled) {
    refused(params.requestId, params.corsErrorStatus ? "blocked by CORS" : "unanswered");
  }
  return undefined;
}

function called(address) {
  const { hostname, pathname } = new URL(address);
  return hostname === "storage.googleapis.com" ? "storage" : pathname.startsWith("/api/") ? pathname : null;
}

function refused(request, how) {
  if (asked.get(request)) {
    end.refused = `${asked.get(request)} ${how}`;
  }
}

function send(method, params = {}) {
  return Promise.race([
    new Promise((resolve, reject) => {
      waiting.set(++sent, { resolve, reject });
      chrome.stdio[3].write(JSON.stringify({ id: sent, method, params, sessionId: session }) + "\0");
    }),
    gone.then(() => Promise.reject(new Error("Chrome ended"))),
    sleep(longestWait, null, { ref: false }).then(() => Promise.reject(new Error("Chrome did not answer"))),
  ]);
}

// In the page, as if by a person's own press.
async function evaluate(expression, returnByValue = true) {
  const { result, exceptionDetails } = await send("Runtime.evaluate", { expression, returnByValue, userGesture: true });
  if (exceptionDetails) {
    throw new Error("the page threw");
  }
  return result;
}

const shown = (id) => `document.getElementById("${id}")?.checkVisibility() === true`;

// Between two pages there is nothing to ask, so a question that fails is asked again.
async function until(condition) {
  for (const last = Date.now() + longestWait; Date.now() < last; await sleep(100)) {
    if ((await evaluate(condition).catch(() => null))?.value === true) {
      return;
    }
  }
  throw new Error("waited too long");
}

async function visit() {
  const { targetId } = await send("Target.createTarget", { url: "about:blank" });
  ({ sessionId: session } = await send("Target.attachToTarget", { targetId, flatten: true }));
  await send("Network.enable");
  await send("WebAuthn.enable");
  await send("WebAuthn.addVirtualAuthenticator", {
    options: { protocol: "ctap2", transport: "internal", hasResidentKey: true, hasUserVerification: true, isUserVerified: true, automaticPresenceSimulation: true },
  });

  end.stage = "opening the invitation";
  await send("Page.navigate", { url: link });
  await until(`location.pathname === "/invitation" && ${shown("invited")} && ${shown("declare")}`);

  end.stage = "making the passkey";
  await evaluate(`for (const [id, value] of [["birth-date", "1985-07-21"], ["country", "JP"]]) {
    const field = document.getElementById(id);
    field.value = value;
    field.dispatchEvent(new Event("change", { bubbles: true }));
  }
  document.getElementById("save").click();`);
  await until(`location.origin === ${JSON.stringify(new URL(link).origin)} || ${shown("going")}`);

  end.stage = "signing in to the web app";
  await until(`location.origin === ${JSON.stringify(new URL(link).origin)} && location.pathname === "/" && ${shown("signed-in")}`);
  end.signedIn = true;
  if (file === null) {
    return;
  }

  end.stage = "uploading the file";
  const path = join(folder, file);
  await writeFile(path, randomBytes(4096));
  await until(shown("upload-input"));
  const { objectId } = await evaluate(`document.getElementById("upload-input")`, false);
  await send("DOM.setFileInputFiles", { files: [path], objectId });
  await until(`document.querySelector("#upload-files [role=status]")?.textContent === "Stored"`);
  end.uploaded = true;
}

try {
  await visit();
} catch {
  // The stage says where; an error's text could hold an address.
} finally {
  chrome.kill();
  await Promise.race([gone, sleep(5_000, null, { ref: false })]);
  await rm(folder, { recursive: true, force: true, maxRetries: 5 }).catch(() => {});
}
process.stdout.write(`${JSON.stringify(end)}\n`, () => process.exit(0));
