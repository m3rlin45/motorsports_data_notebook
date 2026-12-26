import { test, expect, type Page } from "@playwright/test";
import { randomUUID } from "node:crypto";
import { join } from "node:path";
import type { Snapshot, Operation } from "./sync";
import { project } from "./projection";

const mark = "a".repeat(43);
async function start(page: Page, path = "/race/desk") {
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
    members: [
      {
        id: membershipId,
        personId,
        name: "Kei",
        role: "owner",
        scoped: false,
        rowVersion: 1,
      },
    ],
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
  await page.route("**/api/session/read", (route) => {
    if (!online) return route.abort();
    if (expired) return route.fulfill({ status: 401 });
    expect(route.request().headers()["x-inferno-session"]).toBe(accepted);
    return route.fulfill({
      json: {
        team: { id: teamId, name: state.teamName },
        person: { id: personId, name: "Kei" },
        role: state.role,
        uploadsEnabled: true,
        filesEnabled: true,
      },
    });
  });
  await page.route("**/api/files/list", (route) =>
    route.fulfill({ json: { files: [], next: null } }),
  );
  await page.goto(path);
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
test("Home shares a single schedule, files and team", async ({ page }) => {
  const env = await start(page, "/");
  const go = (name: string) =>
    page.getByRole("button", { name, exact: true }).click();
  await expect(page.getByRole("heading", { name: "Schedule" })).toBeVisible();
  await go("Files");
  await expect(page.locator("#team-files")).toBeVisible();
  await page.route("**/api/upload/init", (route) => {
    expect(route.request().headers()["x-inferno-session"]).toBe(mark);
    return route.fulfill({ json: { id: randomUUID(), status: "stored" } });
  });
  await page.locator("#upload-input").setInputFiles({
    name: "test.xrk",
    mimeType: "application/octet-stream",
    buffer: Buffer.from("sample"),
  });
  await expect(page.locator("#upload-files")).toContainText("Already stored");
  await go("Team");
  await expect(page.locator("#members")).toBeVisible();
  await expect(
    page.getByRole("main").getByText("Kei", { exact: true }),
  ).toHaveCount(1);
  await expect(page.getByRole("button", { name: "Delete person" })).toHaveCount(
    0,
  );
  await expect(page.getByRole("button", { name: "Rename" })).toHaveCount(0);
  await go("Files");
  await expect(page.locator("#upload-files")).toContainText("Already stored");
  await go("Schedule");
  await expect(page.getByRole("heading", { name: "Schedule" })).toBeVisible();
  expect(new URL(page.url()).pathname).toBe("/");
  await page.locator("#profile summary").click();
  await expect(
    page.getByRole("button", { name: "Your account" }),
  ).toBeVisible();
  await page.keyboard.press("Escape");
  await expect(page.locator("#sign-out")).toBeHidden();
  await page.route("**/api/session/end", (route) =>
    route.fulfill({ json: {} }),
  );
  await page.route("**/api/sign-in-host", (route) =>
    route.fulfill({ json: { signInHost: "https://auth.example.test" } }),
  );
  await page.locator("#profile summary").click();
  await go("Sign out");
  await expect(page.locator("#sign-in")).toBeVisible();
  await expect(page.getByRole("navigation")).toHaveCount(0);
  await expect(page.locator("#upload-files")).toBeEmpty();
  expect(
    await page.evaluate(() => localStorage.getItem("inferno.race.snapshot")),
  ).toBeNull();
  expect(page.context().pages()).toHaveLength(1);
  expect(env.errors).toEqual([]);
});

test("Plan a session and keep the debrief separate", async ({ page }) => {
  const { ops, network } = await start(page);
  const click = (name: string) =>
    page.getByRole("button", { name, exact: true }).click();
  await click("Schedule");
  await click("New event");
  await page.getByLabel("Name", { exact: true }).fill("Testing");
  await page.getByLabel("Start date", { exact: true }).fill("2026-12-26");
  await click("Save event");
  await page
    .getByLabel("Event", { exact: true })
    .selectOption({ label: "Testing" });
  await click("Add session");
  await page.getByLabel("Name", { exact: true }).fill("Practice");
  const plans = page.getByRole("textbox", { name: "Plans and goals" });
  await plans.pressSequentially("Warm up");
  await plans.press("Enter");
  await click("Bold");
  await page.keyboard.type("Five clean laps");
  await click("Save session");
  await expect
    .poll(() => ops.find((op) => op.kind === "session")?.data.plans)
    .toBe("Warm up\n\n**Five clean laps**");
  expect(ops.at(-1)?.data).not.toHaveProperty("goals");
  await page.reload();
  const brief = page.locator(".session-brief");
  await expect(brief.getByText("Warm up")).toBeVisible();
  await expect(brief.locator("strong")).toHaveText("Five clean laps");
  await page.getByText("Session notes and conditions").click();
  const notes = page
    .locator("details")
    .filter({ hasText: "Session notes and conditions" });
  await notes.getByLabel(/Add note/).fill("Rear grip faded");
  await notes.getByRole("button", { name: "Save note" }).click();
  await expect(page.getByText("Rear grip faded")).toBeVisible();
  await expect(brief.locator("strong")).toHaveText("Five clean laps");
  await expect(brief).not.toContainText("Rear grip faded");
  await page.evaluate(async () => {
    await navigator.serviceWorker.ready;
  });
  network(false);
  await page.context().setOffline(true);
  await page.reload();
  await click("Edit plans and goals");
  await expect(plans).toBeFocused();
  await expect(plans.locator("strong")).toHaveText("Five clean laps");
  await plans.press("ControlOrMeta+a");
  await plans.press("Backspace");
  await click("Save session");
  await expect(
    page.getByRole("button", { name: "Add plans and goals" }),
  ).toBeVisible();
  network(true);
  await page.context().setOffline(false);
  await expect.poll(() => ops.at(-1)?.data.plans).toBeNull();
});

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
  await expect(page.getByText("Saved", { exact: true })).toHaveCount(0);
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
  await expect(page.getByLabel("Notifications, 0 unread")).toBeVisible();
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
  const editor = randomUUID();
  env.state().people.push({ id: editor, name: "Lee", rowVersion: 1 });
  env.state().notes[0].enteredBy = editor;
  env.state().notes[0].body = "Front grip improved after two laps.";
  env.state().notes[0].rowVersion++;
  await inputMatching("Understeer on entry to turn one.");
  env.conflict(true);
  await click("Save note");
  await expect(page.getByText("Needs your input")).toBeVisible();
  const bell = page.getByRole("button", { name: "Notifications, 1 unread" });
  await bell.click();
  const panel = page.getByRole("dialog");
  async function capture(name: string) {
    if (process.env.RACE_SCREENSHOTS)
      await page.screenshot({
        path: join(
          process.env.RACE_SCREENSHOTS,
          name + "-" + info.project.name + ".png",
        ),
      });
  }
  await expect(panel.getByText(/Lee also edited your S1 note/)).toBeVisible();
  await capture("notifications");
  await panel.getByText(/Compare notes/).click();
  await expect(
    panel.getByText("Front grip improved after two laps."),
  ).toBeVisible();
  await expect(panel.getByText("Team note · Lee")).toBeVisible();
  await capture("compare");
  await expect(panel.getByLabel("Your note")).toHaveValue(
    "Understeer on entry to turn one.",
  );
  await panel.getByLabel("Your note").fill("Revised feedback");
  env.conflict(false);
  await page.getByRole("button", { name: /Replace team note/ }).click();
  await expect.poll(() => env.state().notes[0].body).toBe("Revised feedback");
  await expect(changes).toHaveCount(0);
  await expect(page.getByRole("heading", { name: "Schedule" })).toBeVisible();
  await page.getByLabel("Notifications, 0 unread").click();
  await expect(panel.getByText("Nothing needs your attention")).toBeVisible();
  await panel.getByLabel("Close", { exact: true }).click();
  await click("New setup");
  await click("Create sheet");
  await click("Save sheet");
  await input("Label", "Qualifying");
  const pressure = (corner: string) =>
    page.getByLabel(corner + " Target hot pressure kPa", { exact: true });
  const link = page.getByRole("button", {
    name: "Link front Target hot pressure",
    exact: true,
  });
  await expect(link).toHaveAttribute("aria-pressed", "true");
  await pressure("FL").fill("205");
  await expect(pressure("FR")).toHaveValue("205");
  await expect(pressure("RL")).toHaveValue("");
  await link.click();
  await pressure("FR").fill("202");
  await expect(pressure("FL")).toHaveValue("205");
  await pressure("RR").fill("200");
  await expect(pressure("RL")).toHaveValue("200");

  // Both sides of each axle fit side by side even on the phone.
  await fit();
  for (const [left, right] of [
    ["FL", "FR"],
    ["RL", "RR"],
  ]) {
    const a = await pressure(left).boundingBox();
    const b = await pressure(right).boundingBox();
    expect(a!.x + a!.width).toBeLessThanOrEqual(b!.x);
    expect(Math.abs(a!.y - b!.y)).toBeLessThan(a!.height);
  }
  await page.reload();
  await page.locator(".run summary").first().click();
  await click("Resume");
  await expect(page.getByLabel("Label", { exact: true }).first()).toHaveValue(
    "Qualifying",
  );
  await expect(link).toHaveAttribute("aria-pressed", "false");
  await expect(pressure("FR")).toHaveValue("202");
  await link.click();
  page.once("dialog", (d) => d.dismiss());
  await pressure("FL").fill("210");
  await expect(pressure("FR")).toHaveValue("202");
  await expect(pressure("FL")).toHaveValue("205");
  page.once("dialog", (d) => d.accept());
  await click("Save and assign to S1");
  await expect.poll(() => env.state().versions.length).toBe(1);
  expect(
    Object.fromEntries(
      env.state().values.map((v) => [v.position, v.numberValue]),
    ),
  ).toEqual({ fl: 205, fr: 202, rl: 200, rr: 200 });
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
  await expect(page.getByRole("heading", { name: "Cars" })).toBeVisible();
  await expect(page.getByRole("button", { name: "Online" })).toBeVisible();
  await expect(page.getByText("Private pending vehicle")).toHaveCount(0);
  expect(env.ops).toHaveLength(0);
});

test("Expiry clears sibling views and preserves pending work until reauthentication", async ({
  page,
}) => {
  const env = await start(page);
  const second = await page.context().newPage();
  await second.route("**/api/race/*", (r) => r.abort());
  await second.route("**/api/session/read", (r) => r.abort());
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
  await page.getByRole("button", { name: /Sync unavailable|Online/ }).click();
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

function linkedEvidence(state: Snapshot) {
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
    endsOn: "2026-12-26",
    kind: "race",
    rowVersion: 1,
  });
  state.sessions.push({
    id: session,
    name: "Morning practice",
    kind: "practice",
    venueDay: "2026-12-26",
    eventId: race,
    rowVersion: 1,
  });
  state.stints.push({
    id: run,
    ord: 1,
    carId: car,
    driverId: state.personId,
    sessionId: session,
    state: "driven",
    pitOutAt: stamp,
    pitInAt: finish,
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
  state.stints.push({
    ...state.stints[0],
    id: randomUUID(),
    ord: 2,
    state: "planned",
    pitOutAt: null,
    pitInAt: null,
    plannedStart: finish,
    plannedEnd: "2026-12-26T00:30:00Z",
  });
  const third = randomUUID(),
    linked = randomUUID(),
    approved = randomUUID();
  state.stints.push({
    ...state.stints[0],
    id: third,
    ord: 3,
    state: "driven",
    plannedStart: "2026-12-26T00:30:00Z",
    plannedEnd: "2026-12-26T00:44:00Z",
    pitOutAt: "2026-12-26T00:30:00Z",
    pitInAt: "2026-12-26T00:44:00Z",
  });
  state.review.recordings.push({
    ...state.review.recordings[0],
    id: linked,
    t0Utc: "2026-12-26T00:30:00Z",
  });
  state.review.windows.push({
    periodId: approved,
    recordingId: linked,
    stintId: third,
    carId: car,
    start: state.stints[2].pitOutAt,
    end: state.stints[2].pitInAt,
    firstMs: 0,
    limitMs: 840000,
  });
  state.review.reviews.push({
    id: randomUUID(),
    periodId: approved,
    stintId: third,
    decision: "accepted",
    revision: 1,
  });
  state.review.proposals.push({
    id: approved,
    start: state.stints[2].pitOutAt,
    end: state.stints[2].pitInAt,
    status: "accepted",
    serial: "L7",
    active: [linked],
    candidates: [third],
  });
  return { id, file, car, race, session, run, stamp, finish, third, linked };
}

test("The active schedule reads full laps once and drops partial or revoked replies", async ({
  page,
}, info) => {
  const env = await start(page);
  const state = env.state();
  const { race, third, session, car } = linkedEvidence(state);
  const calls: string[] = [];
  let release: () => void;
  const pending = new Promise<void>((resolve) => {
    release = resolve;
  });
  const api = "**/api/telemetry";
  await page.route(api, async (route) => {
    const req = route.request(),
      data = req.postDataJSON();
    expect(req.method()).toBe("POST");
    expect(req.headers()["x-inferno"]).toBe("1");
    expect(req.headers()["x-inferno-session"]).toBe(mark);
    expect(req.headers().origin).toBe(new URL(req.url()).origin);
    expect(data.sessions).toEqual([session + "_" + car]);
    expect(data.channels).toBeNull();
    expect(data.sql).toContain("WHERE lap_type = 'full'");
    expect(data.sql).toMatch(/LIMIT 2001$/);
    calls.push(state.review!.digest);
    const n = calls.length;
    const header = {
      revision: "revision-" + n,
      columns: ["stint_uuid", "lap_num", "start_ms", "end_ms"],
    };
    const row = [third, "8", "30000", "85321"];
    if (n === 3) await pending;
    if (n === 5) return route.fulfill({ status: 404 });
    if (n === 6) return route.fulfill({ status: 401 });
    const lines =
      n === 1
        ? [header, row]
        : n === 4
          ? [header, { complete: true }]
          : [header, row, { complete: true }];
    return route.fulfill({
      contentType: "application/x-ndjson",
      body: lines.map((r) => JSON.stringify(r)).join("\n") + "\n",
    });
  });
  await page.getByRole("button", { name: "Online" }).click();
  expect(calls).toHaveLength(0);
  await page
    .getByRole("button", { name: "Schedule", exact: true })
    .first()
    .click();
  await page.getByRole("combobox", { name: "Event" }).selectOption(race);
  const best = page.getByText("Best L8 · 0:55.321");
  const retry = page.getByRole("button", { name: "Retry lap times" });
  await expect(retry).toBeVisible();
  await expect(best).not.toBeAttached();
  await retry.click();
  await expect(best).toBeVisible();
  if (process.env.RACE_SCREENSHOTS && info.project.name === "desktop")
    await page.screenshot({
      path: join(process.env.RACE_SCREENSHOTS, "queried-laps.png"),
      fullPage: true,
    });
  expect(calls).toHaveLength(2);
  expect(
    await page.evaluate(() => localStorage.getItem("inferno.race.snapshot")),
  ).not.toContain("55321");
  state.review!.digest = "corrected-clock";
  await page.getByRole("button", { name: "Online" }).click();
  await expect(page.getByText("Loading lap times…")).toBeVisible();
  await expect(best).not.toBeAttached();
  state.review!.digest = "updated-link";
  await page.getByRole("button", { name: "Online" }).click();
  await expect(page.getByText("No full laps in this stint")).toBeVisible();
  release!();
  await expect(best).not.toBeAttached();
  expect(calls).toEqual([
    "pit-snapshot",
    "pit-snapshot",
    "corrected-clock",
    "updated-link",
  ]);
  state.review!.digest = "disabled";
  await page.getByRole("button", { name: "Online" }).click();
  await expect.poll(() => calls.length).toBe(5);
  await expect(page.getByText("No full laps in this stint")).not.toBeAttached();
  await expect(retry).not.toBeAttached();
  state.review!.digest = "signed-out";
  await page.getByRole("button", { name: "Online" }).click();
  await expect(page.getByText(/Sign in again to verify/)).toBeVisible();
  await expect(best).not.toBeAttached();
  expect(env.errors).toEqual([]);
});

test("Review a proposed file and fence a stale placement", async ({
  page,
}, info) => {
  const env = await start(page);
  const state = env.state();
  const { id, file, car, race, run, third, linked } = linkedEvidence(state);
  state.review!.laps = [66000, 65200, 64980, 63043, 64000, 65000, 64000].map(
    (durationMs, i) => ({ number: i + 1, durationMs, stintId: third }),
  );
  await page.reload();
  const click = (name: string) =>
    page.getByRole("button", { name, exact: true }).first().click();
  await click("Schedule");
  await page.getByRole("combobox", { name: "Event" }).selectOption(race);
  await expect(page.getByText("Best L4 · 1:03.043")).toBeVisible();
  await page.getByText(/Show 1 more lap/).click();
  await expect(page.getByText("Lap 7")).toBeVisible();
  if (process.env.RACE_SCREENSHOTS && info.project.name === "desktop")
    await page.screenshot({
      path: join(process.env.RACE_SCREENSHOTS, "stint-laps.png"),
      fullPage: true,
    });
  await click("View linked file for S3");
  const review = page.getByRole("dialog");
  await expect(review.getByText("L7 · " + linked.slice(-6))).toBeVisible();
  await expect(review.getByText("Decision reason")).toHaveCount(0);
  await expect(review.getByText("Add another file")).toBeVisible();
  await click("Close dialog");
  await click("Confirm logger data for S1");
  await expect(review.getByText(/Partial coverage/)).toBeVisible();
  if (process.env.RACE_SCREENSHOTS && info.project.name === "desktop")
    await page.screenshot({
      path: join(process.env.RACE_SCREENSHOTS, "stint-data.png"),
    });
  await click("Close dialog");

  await click("Add stint data for S2");
  await page.getByRole("button", { name: /Manual entry/ }).click();
  await page.getByLabel("Pit out (").fill("2026-12-26T09:29");
  await page.getByLabel("Pit in (").fill("2026-12-26T09:19");
  await click("Save pit times");
  await expect(page.getByRole("alert")).toContainText("Pit in must follow");
  await click("Back");
  await page.getByRole("button", { name: /Upload logger data/ }).click();
  await expect(page.locator("#upload-input")).toBeVisible();
  expect(page.context().pages()).toHaveLength(1);
  await page.goBack();
  await expect(page.getByLabel("Event", { exact: true })).toHaveValue(race);
  await click("Add stint data for S2");
  await page.getByRole("button", { name: /Link an existing upload/ }).click();
  await review.getByRole("checkbox").first().check();
  await review.getByLabel("Pit out (").fill("2026-12-26T09:01");
  await review.getByLabel("Pit in (").fill("2026-12-26T09:16");
  await expect(review.getByText(/Partial coverage/)).toBeVisible();
  if (process.env.RACE_SCREENSHOTS && info.project.name === "desktop")
    await page.screenshot({
      path: join(process.env.RACE_SCREENSHOTS, "stint-link.png"),
    });
  await review.getByRole("button", { name: /Practice/ }).click();
  await expect(review.getByLabel("Placement")).toHaveValue(state.stints[1].id);
  await click("Close dialog");
  await click("Add stint data for S2");
  await review.getByRole("button", { name: /Link an existing upload/ }).click();
  await review.getByRole("checkbox").first().check();
  await review.getByLabel("Pit out (").fill("2026-12-26T09:01");
  await review.getByLabel("Pit in (").fill("2026-12-26T09:16");
  await review.getByLabel("Decision reason").fill("Crew log");
  await review.getByRole("button", { name: "Confirm logger data" }).click();
  await expect.poll(() => env.ops.length).toBe(1);
  expect(env.ops[0]).toMatchObject({
    kind: "review.link",
    data: {
      stintId: state.stints[1].id,
      carId: car,
      digest: "pit-snapshot",
      start: "2026-12-26T00:01:00Z",
      end: "2026-12-26T00:16:00Z",
      recordingIds: [file],
      explanation: "Crew log",
    },
  });
  await click("Recordings");
  await expect(
    page.getByRole("heading", { name: "Practice · 09:00" }).first(),
  ).toBeVisible();
  await page
    .getByRole("combobox", { name: "Placement" })
    .first()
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
  await click("Logger files");
  await page
    .locator("summary")
    .filter({ hasText: "Raw channels" })
    .first()
    .click();
  await expect(page.getByText("Brake backup").first()).toBeVisible();
  await page
    .locator("summary")
    .filter({ hasText: "Clock correction" })
    .first()
    .click();
  await page.locator("input[type=number]").first().fill("3000");
  await page.getByLabel("Reason", { exact: true }).first().fill("GPS fix");
  page.once("dialog", (d) => d.accept());
  await click("Save correction");
  await expect.poll(() => env.ops.length).toBe(2);
  expect(env.ops[1].data.offsetMs).toEqual(3000);
  await click("Periods");
  await page
    .getByRole("combobox", { name: "Placement" })
    .first()
    .selectOption({ index: 1 });
  await page.getByLabel("Decision reason").first().fill("Pit sheet");
  env.conflict(true);
  page.once("dialog", (d) => d.accept());
  await click("Confirm logger data");
  await expect.poll(() => env.ops.length).toBe(3);
  expect(env.ops[2].data.digest).toBe("pit-snapshot");
  expect(env.ops[2].data.stintId).toBe(run);
  await expect(
    page.getByRole("button", { name: /Unsaved changes.*1/ }),
  ).toBeVisible();
  expect(state.review.windows).toHaveLength(1);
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
  await page.getByLabel(/Notifications, 0 unread/).click();
  await page.getByLabel("Notification settings").click();
  await expect(page.getByText(/Notifications are blocked/)).toBeVisible();
  await page.getByLabel("Close", { exact: true }).click();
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
  await expect(page.getByText(/may delete unsent changes/)).toBeVisible();
  await page.getByLabel("Notifications, 1 unread").click();
  await page.getByText("Mark all as read").click();
  await page.getByRole("button", { name: "Unread", exact: true }).click();
  await expect(page.getByText("No unread notifications")).toBeVisible();
  // A notification can be opened before or after another tab resolves the edit.
  await page.reload();
  await page.getByLabel("Notifications, 0 unread").click();
  await expect(page.getByText(/Review entry/)).toBeVisible();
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
  async function settings() {
    await page.getByRole("button", { name: /Notifications,/ }).click();
    await click("Notification settings");
  }
  await settings();
  await click("Notify me");
  await expect(page.getByText(/Alerts enabled/)).toBeVisible();
  await click("Close");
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
  await settings();
  await click("Turn off notifications");
  await expect(page.getByText(/Alerts off/)).toBeVisible();
  await click("Close");
  await click("Cars");
  await click("Add car");
  await page.getByLabel("Name", { exact: true }).fill("B");
  await click("Save");
  await expect.poll(() => env.ops.length).toBe(2);
  expect(env.ops[1]).not.toHaveProperty("alertEndpoint");
  expect(env.errors).toEqual([]);
});
