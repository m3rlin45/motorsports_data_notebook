import { test, expect, type Page } from "@playwright/test";
import { randomUUID } from "node:crypto";
import { join } from "node:path";
import type { Snapshot, Operation } from "./sync";
import { project } from "./projection";

const mark = "a".repeat(43);
async function start(page: Page) {
  const errors: string[] = [];
  page.on("pageerror", (e) => errors.push(e.message));
  const teamId = randomUUID(),
    membershipId = randomUUID(),
    personId = randomUUID();
  let state: Snapshot = {
    teamName: "Apex Motorsport",
    teamId,
    personId,
    membershipId,
    admin: true,
    canEdit: true,
    scoped: false,
    role: "owner",
    people: [{ id: personId, name: "Kei", rowVersion: 1 }],
    review: null,
    events: [],
    cars: [],
    sessions: [],
    stints: [],
    templates: [],
    fields: [],
    versions: [],
    values: [],
    notes: [],
    groups: [],
    measurements: [],
    measurementTemplates: [],
    measurementFields: [],
    members: [],
    scopes: [],
  };
  await page.addInitScript((m) => {
    if (!localStorage.getItem("inferno.session.mark"))
      localStorage.setItem("inferno.session.mark", m);
  }, mark);
  let accepted = mark;
  const ops: Operation[] = [];
  let online = true;
  let expired = false;
  let lose = false;
  let conflict = false;
  await page.route("**/api/race/*", async (route) => {
    if (!online) return route.abort();
    if (expired) return route.fulfill({ status: 401 });
    const req = route.request();
    expect(req.headers()["x-inferno-session"]).toBe(accepted);
    if (req.url().endsWith("/read")) return route.fulfill({ json: state });
    if (req.url().endsWith("/push-key"))
      return route.fulfill({ json: { publicKey: "B" + "A".repeat(86) } });
    const op = req.postDataJSON();
    ops.push(op);
    if (conflict) return route.fulfill({ json: { status: "conflict" } });
    if (ops.filter((o) => o.operationId === op.operationId).length === 1)
      state = project(state, [{ op }]);
    if (lose) {
      lose = false;
      return route.abort();
    }
    return route.fulfill({ json: { status: "stored" } });
  });
  await page.goto("/race/desk");
  await expect(page.getByRole("button", { name: "Online" })).toBeVisible();
  expect(errors).toEqual([]);
  return {
    ops,
    expire: (on: boolean) => (expired = on),
    errors,
    signIn: (m: string) => (accepted = m),
    network: (on: boolean) => {
      online = on;
    },
    loseReply: () => (lose = true),
    conflict: (on: boolean) => (conflict = on),
    state: () => state,
  };
}
test("Plan a day and reopen offline", async ({ page }, info) => {
  const env = await start(page);
  const click = (name: string) =>
    page.getByRole("button", { name, exact: true }).first().click();
  const input = (name: string, value: string) =>
    page.getByLabel(name, { exact: true }).first().fill(value);
  const fit = async () =>
    expect(
      await page.evaluate(() => document.body.scrollWidth <= innerWidth),
    ).toBe(true);
  await click("Cars");
  await click("Add car");
  await input("Name", "Apex 86");
  await click("Save");
  await expect(
    page.getByRole("heading", { name: "Apex 86", exact: true }),
  ).toBeVisible();
  await click("Schedule");
  await click("New event");
  await input("Name", "Tsukuba Club Race");
  await input("Venue", "Tsukuba Circuit");
  await input("Start date", "2026-12-26");
  await input("Venue time zone", "Asia/Tokyo");
  await click("Save event");
  await page
    .getByLabel("Event", { exact: true })
    .selectOption({ label: "Tsukuba Club Race" });
  await click("Add session");
  await input("Name", "Morning practice");
  await click("Save session");
  await click("Add stint");
  await page
    .getByRole("combobox", { name: "Car", exact: true })
    .selectOption({ label: "Apex 86" });
  await page
    .getByRole("combobox", { name: "Driver", exact: true })
    .selectOption({ label: "Kei" });
  await input("Planned start", "2026-12-26T09:00");
  await input("Planned end", "2026-12-26T08:15");
  await click("Save stint");
  await expect(page.getByRole("alert")).toBeVisible();
  await input("Planned end", "2026-12-26T09:15");
  await click("Save stint");
  await expect(page.getByText("09:00 – 09:15")).toBeVisible();
  await expect.poll(() => env.ops.length).toBe(4);
  expect(env.ops[3].data.plannedStart).toBe("2026-12-26T00:00:00Z");
  await click("Add stint");
  await page
    .getByRole("combobox", { name: "Car", exact: true })
    .selectOption({ index: 1 });
  await page
    .getByRole("combobox", { name: "Driver", exact: true })
    .selectOption({ index: 1 });
  await input("Planned start", "2026-12-26T09:25");
  await input("Planned end", "2026-12-26T09:40");
  await click("Save stint");
  await expect.poll(() => env.state().stints.length).toBe(2);
  await expect(page.getByText("Saved", { exact: true })).toBeVisible();
  await click("Dismiss");
  await page.evaluate(() => scrollTo(0, 0));
  await fit();
  if (process.env.RACE_SCREENSHOTS)
    await page.screenshot({
      path: join(process.env.RACE_SCREENSHOTS, info.project.name + ".png"),
    });
  await page.evaluate(async () => {
    await navigator.serviceWorker.ready;
  });
  await expect
    .poll(() => page.evaluate(async () => !!(await caches.match("/race/desk"))))
    .toBe(true);
  const changes = page
    .getByRole("banner")
    .getByRole("button", { name: /Unsaved changes/ });
  await expect(changes).toHaveCount(0);
  env.network(false);
  await page.context().setOffline(true);
  await page.reload();
  await expect(page.getByText("09:00 – 09:15")).toBeVisible();
  await page.locator(".run summary").first().click();
  await inputMatching("Understeer at turn one");
  async function inputMatching(text: string) {
    await page.locator(".run textarea").first().fill(text);
  }
  await click("Save note");
  await expect(
    page.locator(".run").first().getByText("Understeer at turn one"),
  ).toBeVisible();
  await expect(changes).toHaveText("Unsaved changes 1");
  await page.evaluate(() => scrollTo(0, 0));
  await fit();
  if (process.env.RACE_SCREENSHOTS)
    await page.screenshot({
      path: join(
        process.env.RACE_SCREENSHOTS,
        "unsaved-" + info.project.name + ".png",
      ),
    });
  await page.reload();
  await page.locator(".run summary").first().click();
  await expect(
    page.locator(".run").first().getByText("Understeer at turn one"),
  ).toBeVisible();
  env.network(true);
  env.loseReply();
  await page.context().setOffline(false);
  await expect.poll(() => env.ops.length).toBeGreaterThan(5);
  await page.reload();
  await expect.poll(() => env.ops.length).toBeGreaterThan(6);
  expect(env.ops[5]).toEqual(env.ops[6]);
  expect(env.state().notes).toHaveLength(1);
  await page.locator(".run summary").first().click();
  await page
    .locator(".run")
    .first()
    .getByRole("button", { name: "Edit note" })
    .click();
  await inputMatching("New feedback");
  env.conflict(true);
  await click("Save note");
  await expect(page.getByText("Needs your input")).toBeVisible();
  await changes.click();
  await expect(page.getByText("Understeer at turn one")).toBeVisible();
  env.conflict(false);
  await page.getByRole("button", { name: /Save mine/ }).click();
  await expect.poll(() => env.state().notes[0].body).toBe("New feedback");
  await expect(changes).toHaveCount(0);
  await expect(page.getByRole("heading", { name: "Schedule" })).toBeVisible();
  await page.locator(".run summary").first().click();
  await click("New setup");
  await click("Create sheet");
  await click("Save sheet");
  await input("Label", "Qualifying");
  const pressure = page
    .locator("section")
    .filter({
      has: page.getByText("Tyres / Target hot pressure", { exact: true }),
    })
    .last();
  await pressure.locator("input[type=number]").first().fill("205");
  page.once("dialog", (d) => d.accept());
  await pressure.getByRole("button", { name: /Copy FL to All/ }).click();
  await page.reload();
  await page.locator(".run summary").first().click();
  await click("Resume");
  await expect(page.getByLabel("Label", { exact: true }).first()).toHaveValue(
    "Qualifying",
  );
  page.once("dialog", (d) => d.accept());
  await click("Save and assign to S1");
  await expect.poll(() => env.state().versions.length).toBe(1);
  expect(env.state().values).toHaveLength(4);
  expect(env.state().stints.find((s) => s.ord === 1)?.setupVersionId).toBe(
    env.state().versions[0].id,
  );
  expect(
    env.state().stints.find((s) => s.ord === 2)?.setupVersionId,
  ).toBeFalsy();
  await click("Add check");
  await click("Create sheet");
  await click("Save sheet");
  const check = page
    .locator(".run form")
    .filter({ has: page.getByRole("button", { name: "Save check" }) });
  await check.locator("input[type=number]").first().fill("193");
  await click("Save check");
  await expect.poll(() => env.state().groups.length).toBe(1);
  expect(env.state().measurements).toHaveLength(1);
  await fit();
  expect(env.errors).toEqual([]);
});

test("A new membership cannot replay an earlier outbox", async ({ page }) => {
  const env = await start(page);
  env.network(false);
  await page.getByRole("button", { name: "Cars", exact: true }).click();
  await page.getByRole("button", { name: "Add car", exact: true }).click();
  await page
    .getByLabel("Name", { exact: true })
    .fill("Private pending vehicle");
  await page.getByRole("button", { name: "Save", exact: true }).click();
  await expect(
    page.getByRole("heading", { name: "Private pending vehicle", exact: true }),
  ).toBeVisible();
  env.state().membershipId = randomUUID();
  env.signIn("b".repeat(43));
  env.network(true);
  await page.evaluate(() =>
    localStorage.setItem("inferno.session.mark", "b".repeat(43)),
  );
  await page.reload();
  await expect(page.getByRole("heading", { name: "Schedule" })).toBeVisible();
  await expect(page.getByText("Private pending vehicle")).toHaveCount(0);
  expect(env.ops).toHaveLength(0);
});

test("Expiry clears sibling views and preserves pending work until reauthentication", async ({
  page,
}) => {
  const env = await start(page);
  const second = await page.context().newPage();
  await second.route("**/api/race/*", (r) => r.abort());
  await second.goto("/race/desk");
  await expect(second.getByRole("heading", { name: "Schedule" })).toBeVisible();
  env.network(false);
  await page.getByRole("button", { name: "Cars", exact: true }).click();
  await page.getByRole("button", { name: "Add car", exact: true }).click();
  await page.getByLabel("Name", { exact: true }).fill("Kept car");
  await page.getByRole("button", { name: "Save", exact: true }).click();
  await expect(
    page.getByRole("heading", { name: "Kept car", exact: true }),
  ).toBeVisible();
  env.network(true);
  env.expire(true);
  await page.reload();
  await expect(page.getByText(/Sign in again to verify/)).toBeVisible();
  await expect(second.getByText(/Sign in again to verify/)).toBeVisible();
  expect(
    await page.evaluate(() => localStorage.getItem("inferno.race.snapshot")),
  ).toBeNull();
  expect(env.ops).toHaveLength(0);
  env.expire(false);
  env.signIn("b".repeat(43));
  await page.evaluate(() =>
    localStorage.setItem("inferno.session.mark", "b".repeat(43)),
  );
  await page.reload();
  await expect.poll(() => env.ops.length).toBe(1);
  expect(env.state().cars[0].name).toBe("Kept car");
});

test("Review a proposed file and fence a stale placement", async ({
  page,
}, info) => {
  const env = await start(page);
  const state = env.state();
  const id = randomUUID(),
    file = randomUUID(),
    car = randomUUID(),
    race = randomUUID(),
    session = randomUUID(),
    run = randomUUID();
  const stamp = "2026-12-26T00:00:00Z";
  const finish = "2026-12-26T00:15:00Z";
  state.cars.push({ id: car, name: "Apex 86", rowVersion: 1 });
  state.events.push({
    id: race,
    name: "Tsukuba Club Race",
    timeZone: "Asia/Tokyo",
    startsOn: "2026-12-26",
    rowVersion: 1,
  });
  state.sessions.push({
    id: session,
    name: "Morning practice",
    eventId: race,
    rowVersion: 1,
  });
  state.stints.push({
    id: run,
    ord: 1,
    carId: car,
    driverId: state.personId,
    sessionId: session,
    state: "planned",
    plannedStart: stamp,
    plannedEnd: finish,
    rowVersion: 1,
  });
  state.review = {
    digest: "pit-snapshot",
    recordings: [
      {
        id: file,
        deviceSerial: "L7",
        fingerprint: "a".repeat(64),
        clockSource: "gps",
        samples: 66600,
        t0Utc: stamp,
        durationMs: 900000,
        channelNames: ["GPS Speed", "Brake front", "Brake backup"],
        channelUnits: ["km/h", "bar", "psi"],
      },
    ],
    periods: [{ id, periodKey: "Practice · 09:00" }],
    fragments: [
      {
        id: randomUUID(),
        periodId: id,
        recordingId: file,
        revision: 1,
        startMs: 60000,
        endMs: 840000,
      },
    ],
    proposals: [
      {
        id,
        start: "2026-12-26T00:01:00Z",
        end: "2026-12-26T00:14:00Z",
        candidates: [run],
        active: [],
        serial: "L7",
        status: "pending",
        disputed: true,
      },
    ],
    sources: [{ id: randomUUID(), vehicle: "Apex 86", recordingId: file }],
    loggers: [],
    assignments: [],
    reviews: [],
    windows: [],
    approvals: [],
    clocks: [],
    profiles: [],
    revisions: [],
    preferences: [],
    defaults: [],
    pins: [],
    overrides: [],
    bindings: [],
  };
  await page.reload();
  const click = (name: string) =>
    page.getByRole("button", { name, exact: true }).first().click();
  await click("Recordings");
  await expect(
    page.getByRole("heading", { name: "Practice · 09:00" }).first(),
  ).toBeVisible();
  await page
    .getByRole("combobox", { name: "Placement" })
    .selectOption({ index: 1 });
  await expect(
    page.getByRole("heading", { name: /09:00/ }).first(),
  ).toBeVisible();
  if (process.env.RACE_SCREENSHOTS && info.project.name === "desktop")
    await page.screenshot({
      path: join(process.env.RACE_SCREENSHOTS, "recordings.png"),
      fullPage: true,
    });
  expect(
    await page.evaluate(() => document.body.scrollWidth <= innerWidth),
  ).toBe(true);
  await click("Files");
  await page.locator("summary").filter({ hasText: "Raw channels" }).click();
  await expect(page.getByText("Brake backup")).toBeVisible();
  await page.locator("summary").filter({ hasText: "Clock correction" }).click();
  await page.locator("input[type=number]").first().fill("3000");
  await page.getByLabel("Reason", { exact: true }).first().fill("GPS fix");
  page.once("dialog", (d) => d.accept());
  await click("Save correction");
  await expect.poll(() => env.ops.length).toBe(1);
  expect(env.ops[0].data.offsetMs).toEqual(3000);
  await click("Periods");
  await page
    .getByRole("combobox", { name: "Placement" })
    .selectOption({ index: 1 });
  await page.getByLabel("Decision reason").fill("Pit sheet");
  env.conflict(true);
  page.once("dialog", (d) => d.accept());
  await click("Confirm match");
  await expect.poll(() => env.ops.length).toBe(2);
  expect(env.ops[1].data.digest).toBe("pit-snapshot");
  expect(env.ops[1].data.stintId).toBe(run);
  await expect(
    page.getByRole("button", { name: /Unsaved changes.*1/ }),
  ).toBeVisible();
  expect(state.review.windows).toHaveLength(0);
  expect(env.errors).toEqual([]);
});

test("Storage and conflict review work without notification permission", async ({
  page,
}) => {
  await page.addInitScript(() => {
    Object.defineProperty(navigator.storage, "persist", {
      value: async () => false,
    });
    Object.defineProperty(window, "Notification", {
      value: { requestPermission: async () => "denied", permission: "denied" },
    });
  });
  const env = await start(page);
  await page.getByRole("button", { name: "Team", exact: true }).click();
  await page
    .getByRole("button", { name: "Request persistent storage" })
    .click();
  await expect(page.getByText(/may clear local work/)).toBeVisible();
  await page.getByRole("button", { name: "Enable conflict alerts" }).click();
  await expect(
    page.getByText(/Alerts unavailable.*Unsaved changes/),
  ).toBeVisible();
  await expect(
    page.getByRole("button", { name: /Unsaved changes/ }),
  ).toHaveCount(0);
  env.conflict(true);
  await page.getByRole("button", { name: "Cars", exact: true }).click();
  await page
    .getByRole("button", { name: "Add car", exact: true })
    .first()
    .click();
  await page.getByLabel("Name", { exact: true }).fill("Backup");
  await page.getByRole("button", { name: "Save", exact: true }).first().click();
  await expect(page.getByText("Needs your input")).toBeVisible();
  await expect(
    page.getByRole("button", { name: /Unsaved changes/ }),
  ).toBeVisible();
  expect(env.ops[0]).not.toHaveProperty("alertEndpoint");
  // A notification can be opened before or after another tab resolves the edit.
  await page.goto("/race/desk#outbox");
  await page.reload();
  await expect(
    page.getByRole("heading", { name: "Unsaved changes" }),
  ).toBeVisible();
  page.once("dialog", (d) => d.accept());
  await page.getByRole("button", { name: "Discard entry" }).click();
  await expect(
    page.getByRole("button", { name: /Unsaved changes/ }),
  ).toHaveCount(0);
  await page.reload();
  await expect(page.getByRole("button", { name: "Online" })).toBeVisible();
  await expect(page.getByRole("heading", { name: "Schedule" })).toBeVisible();

  expect(env.errors).toEqual([]);
});

test("Push subscriptions stay out of device drafts and can be disabled", async ({
  page,
}) => {
  await page.addInitScript(() => {
    Object.defineProperty(window, "Notification", {
      value: {
        requestPermission: async () => "granted",
        permission: "granted",
      },
    });
    let on = false;
    const pushManager = {
      subscribe: async () => {
        on = true;
      },
      getSubscription: async () =>
        on
          ? {
              endpoint: "https://web.push.apple.com/test_endpoint",
              unsubscribe: async () => {
                on = false;
              },
            }
          : null,
    };
    Object.defineProperty(navigator.serviceWorker, "getRegistration", {
      value: async () => ({ active: {}, pushManager }),
    });
  });
  const env = await start(page);
  const click = (name: string) =>
    page.getByRole("button", { name, exact: true }).first().click();
  await click("Team");
  await click("Enable conflict alerts");
  await expect(page.getByText(/Alerts enabled/)).toBeVisible();
  env.conflict(true);
  await click("Cars");
  await click("Add car");
  await page.getByLabel("Name", { exact: true }).fill("A");
  await click("Save");
  await expect(page.getByText("Needs your input")).toBeVisible();
  expect(env.ops[0]).toHaveProperty(
    "alertEndpoint",
    "https://web.push.apple.com/test_endpoint",
  );
  expect(await page.evaluate(() => JSON.stringify(localStorage))).not.toContain(
    "test_endpoint",
  );
  await click("Team");
  await click("Turn off alerts");
  await expect(page.getByText(/Alerts off/)).toBeVisible();
  await click("Cars");
  await click("Add car");
  await page.getByLabel("Name", { exact: true }).fill("B");
  await click("Save");
  await expect.poll(() => env.ops.length).toBe(2);
  expect(env.ops[1]).not.toHaveProperty("alertEndpoint");
  expect(env.errors).toEqual([]);
});
