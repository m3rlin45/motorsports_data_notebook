// The Team page reads the active web session's team. The service determines which
// members, invitations, and activity the current role may see. Changes use a fresh
// passkey verification for the account and team shown on this page.
// Loaded after common.js.
"use strict";

const messages = {
  noPasskeys: "Passkeys are unavailable in this browser. Try another browser or device.",
  cancelled: "Passkey verification was canceled or timed out. Try again.",
  notVerified: "We couldn't verify your passkey. Try again.",
  otherAccount: "Use a passkey for the account signed in to the app.",
  pressAgain: "Verification expired. Try again when the button is ready.",
  unavailable: "The service is temporarily unavailable. Try again in a minute.",
  notDone: "We couldn't make that change. Check the latest team information and try again.",
  notNow: "We couldn't send the invitation. Check the team's pending invitations and try again later.",
};

const notActive = "Not active in the last 30 days";

// Only the approval digest (never the uploader's credential) can cross the app
// round trip, in this tab's sign-in-origin storage. Take it once, with its original
// expiry, so signing in again cannot silently extend it.
const pairingKey = "inferno.uploader.approval";
const pairingLifetime = 5 * 60 * 1000;
const isPairingCode = (code) => typeof code === "string" && /^[A-Za-z0-9_-]{42}[AEIMQUYcgkosw048]$/.test(code);

function takePairing() {
  let carried = null;
  try {
    const stored = sessionStorage.getItem(pairingKey);
    sessionStorage.removeItem(pairingKey);
    carried = stored === null ? null : JSON.parse(stored);
  } catch {
    // The form accepts a code pasted from the uploader if storage is disabled.
  }
  const hash = new URLSearchParams(window.location.hash.slice(1));
  const given = hash.getAll("uploader");
  if (given.length !== 0) {
    hash.delete("uploader");
    const remaining = hash.toString();
    window.history.replaceState(null, "", window.location.pathname + (remaining ? "#" + remaining : ""));
    return given.length === 1 && isPairingCode(given[0]) ? { code: given[0], until: Date.now() + pairingLifetime } : null;
  }
  return isPairingCode(carried?.code) && Number.isSafeInteger(carried.until) &&
    carried.until > Date.now() && carried.until <= Date.now() + pairingLifetime
    ? { code: carried.code, until: carried.until }
    : null;
}

let pairing = takePairing();

const view = currentView();
let opened = null;
let leaving = false;
let changing = false;
let closeQuestion = null;

function closeTeam() {
  closeQuestion?.();
  opened = null;
  showRestoreFiles();
  closeAudit();
  document.getElementById("device-code").value = "";
  document.getElementById("device-name").value = "";
  document.getElementById("devices").replaceChildren();
  document.getElementById("clients").replaceChildren();
  show("team", false);
  show("no-team", false);
}

async function returnHome() {
  if (leaving) {
    return;
  }
  leaving = true;
  closeTeam();
  show("reading", false);
  const link = document.getElementById("back-to-app");
  if (!link.hidden || await showAppLink("back-to-app")) {
    window.location.replace(new URL(link.href).origin);
  } else {
    problem(messages.unavailable);
    show("retry", true);
  }
}

function expired() {
  leaving = true;
  closeTeam();
  problem(null);
  show("session-expired", true);
}

async function posted(path, body) {
  try {
    return await post(path, body);
  } catch {
    return null;
  }
}

// Reads and writes already under way cannot be reused with a different browser session.
function checkView() {
  if (!leaving && view !== null && sameView(view)) {
    return true;
  }
  returnHome();
  return false;
}

// A 400 means the web session has ended. A 403 means this session's role cannot
// open the team, even when the same account has access to another team.
async function reread(preserveDrafts = false) {
  const shown = opened;
  if (preserveDrafts && (leaving || shown === null)) {
    return false;
  }
  if (!checkView()) {
    return false;
  }
  if (!preserveDrafts) {
    show("reading", true);
  }
  const answered = await posted("/api/view/team", view);
  if (!preserveDrafts) {
    show("reading", false);
  }
  if (!checkView() || (preserveDrafts && opened !== shown)) {
    return false;
  }
  if (answered?.status === 400) {
    expired();
    return false;
  }
  if (answered?.status === 403) {
    closeTeam();
    show("no-team", true);
    return false;
  }
  if (answered?.status !== 200) {
    if (!preserveDrafts) {
      closeTeam();
    }
    problem(messages.unavailable);
    show("retry", true);
    return false;
  }

  const { account, team } = answered.body;
  if (opened !== null && (account !== opened.account || team.id !== opened.team.id)) {
    returnHome();
    return false;
  }
  const mayRestoreFiles = answered.body.devicesEnabled === true && answered.body.scoped !== true &&
    ["owner", "admin", "engineer"].includes(team.role);
  if (preserveDrafts && team.role === shown.team.role && answered.body.scoped === shown.scoped) {
    opened.mayRestoreFiles = mayRestoreFiles;
    showRestoreFiles();
    return true;
  }
  closeQuestion?.();
  opened = { account, team, scoped: answered.body.scoped, mayRestoreFiles };
  show("no-team", false);
  showTeam(team.name, answered.body);
  return true;
}

function stepButton(label, pressed, second = false) {
  const button = document.createElement("button");
  button.type = "button";
  button.textContent = label;
  if (second) {
    button.className = "second";
  }
  if (pressed !== undefined) {
    button.addEventListener("click", pressed);
  }
  return button;
}

// Prepare the passkey challenge while the person reads the existing confirmation.
// The confirm click opens the browser prompt within its own user gesture.
// The popup over it says `saying`: what the passkey is for, then what happens now.
function ask(entry, words, doIt, saying, act, draft = null) {
  if (changing || opened === null || !checkView()) {
    return;
  }
  closeQuestion?.();
  const target = opened;
  const question = document.createElement("div");
  question.className = "question";
  const text = document.createElement("p");
  text.textContent = words;
  function showDraft(visible) {
    for (const section of draft?.sections ?? []) {
      section.hidden = !visible;
    }
  }
  function close() {
    question.remove();
    showDraft(true);
    if (closeQuestion === close) {
      closeQuestion = null;
    }
    keeper.reset();
  }
  const isCurrent = () => closeQuestion === close && opened === target && checkView();
  const yes = stepButton(doIt);
  const no = stepButton(draft === null ? "Cancel" : "Edit", () => {
    if (!no.disabled && isCurrent()) {
      close();
      draft?.focus();
    }
  }, true);
  const keeper = keepCeremony({
    button: yes,
    open: openSignIn,
    failed: (error) => {
      problem(beginFailure(error, messages.unavailable));
      yes.disabled = false;
    },
    isCurrent,
    check: () => passkeysAvailable() ? null : messages.noPasskeys,
    busy: (busy) => {
      changing = busy;
      no.disabled = busy;
      if (busy) {
        note(null);
      }
    },
    messages,
    words: saying,
    answer: async (used, credential, attempt) => {
      const pass = await confirmTeam(target, attempt.current, used, credential);
      if (!attempt.current()) {
        return;
      }
      if (pass === null) {
        keeper.renew();
        return;
      }
      attempt.accept();
      await act(pass);
      if (isCurrent()) {
        close();
      }
    },
  });
  question.append(text, yes, no);
  showDraft(false);
  entry.append(question);
  closeQuestion = close;
  no.focus();
  keeper.renew();
}

// The credential must belong to the account shown by the active web session. The
// sign-in service binds the fresh pass to the exact team before any write is sent.
async function confirmTeam(target, isCurrent, ceremony, credential) {
  const answered = await finishSignIn(ceremony, credential);
  if (!isCurrent()) {
    return null;
  }
  if (answered?.status !== 200) {
    problem(answered?.status === 400 ? messages.notVerified : messages.unavailable);
    return null;
  }
  if (typeof target.account !== "string" || answered.body.account !== target.account) {
    problem(messages.otherAccount);
    return null;
  }
  // A sign-out on the web app can end this view without changing the sign-in host's
  // browser storage. Check the service before requesting a pass for the write.
  if (!(await reread(true)) || !isCurrent()) {
    return null;
  }
  const picked = await posted("/api/sign-in/team", { pass: answered.body.pass, team: target.team.id });
  if (!isCurrent()) {
    return null;
  }
  if (picked?.status !== 200) {
    problem(picked?.status === 400 ? messages.notDone : messages.unavailable);
    return null;
  }
  return picked.body.pass;
}

// A sensitive change uses the fresh team pass from this confirmation. The next
// page read uses the existing web session, including after a refused change.
async function change(pass, path, body, done, said = {}, refusedRereads = false) {
  const target = opened;
  if (!checkView()) {
    return;
  }
  const answered = await posted(path, { ...body, pass });
  if (!checkView() || opened !== target) {
    return;
  }
  if (answered?.status === 400 || answered?.status === 403) {
    if (!refusedRereads) {
      problem(messages.notDone);
    }
    await reread();
    return;
  }
  if (answered?.status !== 200) {
    problem(said[answered?.status] ?? messages.unavailable);
    await reread();
    return;
  }
  if (await reread()) {
    if (typeof done === "function") {
      done(answered.body);
    } else {
      note(done);
    }
  }
}

function note(text) {
  const element = document.getElementById("done");
  element.textContent = text ?? "";
  element.hidden = text === null;
  if (text === null) {
    document.getElementById("invitation-status").textContent = "";
  }
}

function time(at) {
  const element = document.createElement("time");
  element.dateTime = at;
  element.textContent = new Date(at).toLocaleString();
  return element;
}

function line(...parts) {
  const element = document.createElement("span");
  element.className = "detail";
  element.append(...parts);
  return element;
}

function memberItem(member, role) {
  if (member.supportReason !== null) {
    return supportItem(member, role);
  }
  const name = document.createElement("strong");
  name.textContent = member.name;
  const item = document.createElement("li");
  item.append(name, ", ", roles[member.role] ?? member.role);
  if (member.scoped) {
    item.append(", limited access");
  }
  if (member.address !== null) {
    item.append(line(member.address));
  }
  if (member.endsAt !== null) {
    item.append(line("Ends ", time(member.endsAt)));
  }
  item.append(member.lastActive === null ? line(notActive) : line("Last active ", time(member.lastActive)));
  if (member.lastRecovered !== null) {
    item.append(line("Account recovered by email ", time(member.lastRecovered)));
  }
  if (mayRemove(role, member)) {
    item.append(removeButton(item, member));
  }
  if (mayChangeRole(role, member)) {
    item.append(roleButton(item, member, role));
  }
  if (mayHandOver(role, member)) {
    item.append(handOverButton(item, member));
  }
  return item;
}

function invitationItem(invitation) {
  const address = document.createElement("strong");
  address.textContent = invitation.address;
  const item = document.createElement("li");
  item.append(address, " as " + (roles[invitation.role] ?? invitation.role));
  if (invitation.scoped) {
    item.append(", limited access");
  }
  if (invitation.guardianConsent === true) {
    item.append(", under 16 with parent or guardian consent");
  }
  if (invitation.person !== null) {
    item.append(line("For " + invitation.person));
  }
  if (invitation.invitedBy !== null) {
    item.append(line("Invited by " + invitation.invitedBy));
  }
  item.append(line("Expires ", time(invitation.expiresAt)));
  if (invitation.mayRevoke === true) {
    item.append(revokeButton(item, invitation));
  }
  return item;
}


const supportRules = { reasonLeast: 10, reasonMost: 500, hoursMost: 72, hoursUsual: 24 };

// A support membership, labelled from the membership itself (its reason, and whether the operator
// opened it), never from its person's name, which the web server can write; and named by the
// support list, or by that person's name only where the list has no row for the account:
// "Inferno Racing support: <name>. Reason: <reason>. Ends <time>." The button ends it now, as a
// removal. A break-glass, which the operator opened without the team's consent, says so, and has
// no button: only Inferno Racing ends it, and the service refuses its removal.
function supportItem(member, role) {
  const who = member.supportName ?? member.name;
  const label = document.createElement("strong");
  label.textContent = member.byOperator
    ? "Inferno Racing support: " + who + ", granted emergency access without your team's consent."
    : "Inferno Racing support: " + who + ".";
  const item = document.createElement("li");
  item.className = "support";
  // The reason as the team wrote it, with a full stop unless it ends in one of its own.
  item.append(label, " Reason: " + member.supportReason + (/[.!?]$/.test(member.supportReason) ? "" : "."));
  if (member.endsAt !== null) {
    item.append(" Ends ", time(member.endsAt), ".");
  }
  if (member.address !== null) {
    item.append(line(member.address));
  }
  item.append(member.lastActive === null ? line(notActive) : line("Last active ", time(member.lastActive)));
  if (member.byOperator) {
    item.append(line("Only Inferno Racing can end emergency access."));
  } else if (mayRemove(role, member)) {
    item.append(endSupportButton(item, member, who));
  }
  return item;
}

function endSupportButton(item, member, who) {
  const team = opened?.team.name ?? "the team";
  const words = "End " + who + "'s access to " + team + " now? This signs them out of the team immediately.";
  const actions = document.createElement("span");
  actions.className = "actions";
  actions.append(
    stepButton("End access", () =>
      ask(item, words, "End access", ["end " + who + "'s access", "Ending access…"], (pass) =>
        change(pass, "/api/members/remove", { membership: member.membership }, who + " no longer has access to " + team + ".", {}, true)
      )
    )
  );
  return actions;
}

function showSupport(page) {
  const entry = document.getElementById("support-entry");
  const listed = Array.isArray(page.supportPeople) ? page.supportPeople : null;
  show("support-part", listed !== null);
  if (listed === null) {
    entry.replaceChildren();
    return;
  }
  const begin = () => {
    if (listed.length === 0) {
      const none = document.createElement("p");
      none.textContent = "No support staff can be granted access right now.";
      entry.replaceChildren(none);
      return;
    }
    const actions = document.createElement("span");
    actions.className = "actions";
    actions.append(stepButton("Grant support access", form));
    entry.replaceChildren(actions);
  };
  const field = (label, control) => {
    const element = document.createElement("label");
    element.append(label, control);
    return element;
  };
  const form = () => {
    problem(null);
    note(null);
    const who = document.createElement("select");
    who.id = "support-who";
    who.append(
      ...listed.map((each) => {
        const option = document.createElement("option");
        option.textContent = each.name;
        option.value = each.id;
        return option;
      })
    );
    const reason = document.createElement("textarea");
    reason.id = "support-reason";
    reason.rows = 3;
    const hours = document.createElement("input");
    hours.type = "number";
    hours.id = "support-hours";
    hours.min = "1";
    hours.max = String(supportRules.hoursMost);
    hours.step = "1";
    hours.value = String(supportRules.hoursUsual);
    const missing = document.createElement("p");
    missing.className = "problem";
    missing.hidden = true;
    const asking = document.createElement("div");
    asking.className = "asking";
    asking.append(
      field("Support staff member", who),
      field("Reason for access", reason),
      field("Duration (hours)", hours),
      missing
    );
    const actions = document.createElement("span");
    actions.className = "actions";
    actions.append(
      stepButton("Continue", () => {
        const said = reason.value.trim();
        const given = Number(hours.value);
        const length = [...said].length;
        if (length < supportRules.reasonLeast || length > supportRules.reasonMost) {
          missing.textContent =
            "Describe what support should review in " + supportRules.reasonLeast + " to " + supportRules.reasonMost + " characters.";
          missing.hidden = false;
          return;
        }
        if (/[\p{Cc}\p{Cf}]/u.test(said)) {
          missing.textContent = "Remove any hidden characters from the reason.";
          missing.hidden = false;
          return;
        }
        if (!Number.isInteger(given) || given < 1 || given > supportRules.hoursMost) {
          missing.textContent = "Enter a whole number of hours from 1 to " + supportRules.hoursMost + ".";
          missing.hidden = false;
          return;
        }
        missing.hidden = true;
        const person = listed.find((each) => each.id === who.value);
        const team = opened?.team.name ?? "the team";
        const until = new Date(Date.now() + given * 60 * 60 * 1000).toLocaleString();
        ask(entry, "Give " + person.name + " read-only access to " + team + " until " + until + "?", "Grant access", ["grant access", "Granting access…"], (pass) =>
          change(
            pass,
            "/api/members/support/grant",
            { supportPerson: person.id, reason: said, hours: given },
            person.name + " has access to " + team + " until the time shown below. Contact them where you requested support."
          )
        );
      }),
      stepButton("Cancel", begin, true)
    );
    entry.replaceChildren(asking, actions);
    who.focus();
  };
  begin();
}


function revokeButton(item, invitation) {
  const role = roles[invitation.role] ?? invitation.role;
  const person = invitation.person === null ? "" : ", for " + invitation.person;
  const words =
    "Revoke the invitation for " + invitation.address + " to join as " + role + person + "? " +
    "The invitation link will stop working.";
  const actions = document.createElement("span");
  actions.className = "actions";
  actions.append(
    stepButton("Revoke", () =>
      ask(item, words, "Revoke invitation", ["revoke the invitation", "Revoking invitation…"], (pass) =>
        change(
          pass,
          "/api/members/invitation/revoke",
          { invitation: invitation.invitation },
          "Invitation revoked for " + invitation.address + "."
        )
      )
    )
  );
  return actions;
}


function mayRemove(role, member) {
  if (member.role === "owner") {
    return false;
  }
  return role === "owner" || (role === "admin" && ["engineer", "driver", "viewer"].includes(member.role));
}

function removeButton(item, member) {
  const whom = member.address === null ? member.name : member.name + " (" + member.address + ")";
  const team = opened?.team.name ?? "the team";
  const words =
    "Remove " + whom + " from " + team + "? This signs them out of the team immediately and revokes any pending invitations " +
    "they sent or received for this team. You can invite them again later.";
  const actions = document.createElement("span");
  actions.className = "actions";
  actions.append(
    stepButton("Remove", () =>
      ask(item, words, "Remove " + member.name, ["remove " + member.name, "Removing " + member.name + "…"], (pass) =>
        change(pass, "/api/members/remove", { membership: member.membership }, member.name + " was removed from " + team + ".")
      )
    )
  );
  return actions;
}


const rolesToGive = ["admin", "engineer", "driver", "viewer"];

const rolesInvitedBy = { owner: rolesToGive, admin: rolesToGive, engineer: ["driver", "viewer"] };
const invitesInWords = {
  engineer: "engineers can invite only drivers and viewers",
  driver: "drivers can't invite anyone",
  viewer: "viewers can't invite anyone",
};
const invitedBy = (role) => rolesInvitedBy[role] ?? [];

function mayChangeRole(reader, member) {
  if (member.role === "owner" || member.supportReason !== null || member.address === null) {
    return false;
  }
  return reader === "owner" || (reader === "admin" && ["engineer", "driver", "viewer"].includes(member.role));
}

function roleButton(item, member, reader) {
  const actions = document.createElement("span");
  actions.className = "actions change-role";
  const was = roles[member.role] ?? member.role;
  const offer = (refocus = false) => {
    const begin = stepButton("Change role", choose);
    actions.replaceChildren(begin);
    if (refocus) {
      begin.focus();
    }
  };
  // Picking a role only fills the select; the review opens from its own button.
  const choose = () => {
    const picker = document.createElement("select");
    const option = (label, value) => {
      const element = document.createElement("option");
      element.textContent = label;
      element.value = value;
      return element;
    };
    picker.append(
      option("Choose a role", ""),
      ...rolesToGive.filter((role) => role !== member.role).map((role) => option(roles[role], role))
    );
    picker.value = "";
    const field = document.createElement("label");
    field.append("New role for " + member.name, picker);
    const review = stepButton("Review change", () => {
      const role = picker.value;
      if (!rolesToGive.includes(role) || role === member.role) {
        return;
      }
      offer();
      ask(item, words(role), "Change role", ["change " + member.name + "'s role", "Changing role…"], (pass) =>
        change(pass, "/api/members/role", { membership: member.membership, role }, member.name + " is now " + roles[role] + ".")
      );
    });
    review.disabled = true;
    picker.addEventListener("change", () => {
      review.disabled = picker.value === "";
    });
    actions.replaceChildren(field, review, stepButton("Cancel", () => offer(true), true));
    picker.focus();
  };
  const unscoped = (role) =>
    member.scoped && role === "admin" ? " Their access restrictions will be removed and they will be able to see all team data." : "";
  const uninvited = (role) => {
    const lost = invitedBy(member.role).filter((each) => !invitedBy(role).includes(each));
    if (lost.length === 0) {
      return "";
    }
    const which = invitedBy(role).length === 0 ? "" : " to be " + lost.map((each) => roles[each]).join(" or ");
    return " Any pending invitations they sent" + which + " will be revoked because " + invitesInWords[role] + ".";
  };
  const words = (role) =>
    "Change " + member.name + " (" + member.address + ") from " + was + " to " + roles[role] + "? " +
    "They will stay signed in. The new role applies to their next action." +
    unscoped(role) +
    uninvited(role) +
    (reader === "admin" && role === "admin" ? " Only the team owner can change an admin's role." : "");
  offer();
  return actions;
}


function showInvite(page) {
  const offered = invitedBy(page.role);
  const entry = document.getElementById("invite-entry");
  show("invite-part", offered.length > 0);
  if (offered.length === 0) {
    entry.replaceChildren();
    return;
  }
  const people = Array.isArray(page.people) ? page.people : [];
  const option = (label, value) => {
    const element = document.createElement("option");
    element.textContent = label;
    element.value = value;
    return element;
  };
  const field = (label, control) => {
    const element = document.createElement("label");
    element.append(label, control);
    return element;
  };
  const check = (control, label) => {
    const element = document.createElement("label");
    element.className = "check";
    element.append(control, " ", label);
    return element;
  };
  const begin = () => {
    const actions = document.createElement("span");
    actions.className = "actions";
    actions.append(stepButton("Invite someone", form));
    entry.replaceChildren(actions);
  };
  const form = () => {
    problem(null);
    note(null);
    const address = document.createElement("input");
    address.type = "email";
    address.id = "invite-address";
    address.autocomplete = "off";
    address.spellcheck = false;
    const role = document.createElement("select");
    role.id = "invite-role";
    role.append(...offered.map((each) => option(roles[each] ?? each, each)));
    role.value = offered.includes("driver") ? "driver" : offered[0];
    const name = document.createElement("input");
    name.type = "text";
    name.id = "invite-name";
    name.autocomplete = "off";
    name.maxLength = nameLength;
    const nameField = field("Name shown to the team", name);
    const parts = [field("Email address", address), field("Team role", role)];
    let person = null;
    if (people.length > 0) {
      person = document.createElement("select");
      person.id = "invite-person";
      person.append(option("Someone new", ""), ...people.map((each) => option(each.name, each.person)));
      person.value = "";
      person.addEventListener("change", () => {
        nameField.hidden = person.value !== "";
      });
      parts.push(field("Person", person));
    }
    parts.push(nameField);
    const scoped = document.createElement("input");
    scoped.type = "checkbox";
    scoped.id = "invite-scoped";
    const scopedField = check(scoped, "Limit access (the member cannot view team data while this is enabled)");
    // An admin is never scoped (ruling 103): the mark is not offered for one, nor sent.
    const scopable = () => role.value !== "admin";
    scopedField.hidden = !scopable();
    role.addEventListener("change", () => {
      scopedField.hidden = !scopable();
    });
    parts.push(scopedField);
    const readerScoped = page.scoped === true;
    if (readerScoped) {
      scoped.checked = true;
      scoped.disabled = true;
      const why = document.createElement("p");
      why.className = "why";
      why.textContent = "Your access is limited, so everyone you invite will also have limited access.";
      parts.push(why);
    }
    const consent = document.createElement("input");
    consent.type = "checkbox";
    consent.id = "invite-consent";
    parts.push(check(consent, "A parent or guardian has agreed that this person can join before age 16"));
    const missing = document.createElement("p");
    missing.className = "problem";
    missing.hidden = true;
    const asking = document.createElement("div");
    asking.className = "asking";
    asking.append(...parts, missing);
    const actions = document.createElement("span");
    actions.className = "actions";
    actions.append(
      stepButton("Continue", () => {
        const given = {
          address: address.value.trim(),
          role: role.value,
          person: person !== null && person.value !== "" ? person.value : null,
          name: person !== null && person.value !== "" ? null : name.value.trim(),
          scoped: scopable() && (readerScoped || scoped.checked === true),
          guardianConsent: consent.checked === true,
        };
        const who = given.person === null ? given.name : people.find((each) => each.person === given.person).name;
        if (given.address === "" || who === "") {
          missing.textContent = "Enter their email address and name.";
          missing.hidden = false;
          return;
        }
        const known = knownOf(page, given.address);
        const stop = (given.name === null ? null : nameProblem(given.name)) ?? known.stop;
        if (stop !== null) {
          missing.textContent = stop;
          missing.hidden = false;
          return;
        }
        missing.hidden = true;
        ask(
          entry,
          inviteWords(page.role, who, given) + known.more,
          "Send invitation",
          ["send the invitation", "Sending invitation…"],
          (pass) => change(pass, "/api/members/invite", given, () => {
            document.getElementById("invitation-status").textContent = "Invitation sent to " + given.address + ".";
          }, { 429: messages.notNow }),
          { sections: [asking, actions], focus: () => address.focus() }
        );
      }),
      stepButton("Cancel", begin, true)
    );
    entry.replaceChildren(asking, actions);
    address.focus();
  };
  begin();
}

const nameLength = 80;

function nameProblem(name) {
  if (name.length > nameLength) {
    return "Enter a name with up to " + nameLength + " characters.";
  }
  if (/[\p{Cc}\p{Cs}\u{2028}\u{2029}\u{202A}-\u{202E}\u{2066}-\u{2069}]/u.test(name)) {
    return "Remove any unsupported characters from the name.";
  }
  const plain = Array.from(name)
    .filter((each) => !/\p{Cf}/u.test(each))
    .join("");
  if (plain.includes("@") || plain.includes("://")) {
    return "Remove @ or :// from the name so email apps don't turn it into a link.";
  }
  if (/[\p{L}\p{Nd}][.\u{3002}\u{FF0E}\u{FF61}]\p{L}{2}/u.test(plain)) {
    return "Avoid periods followed by two letters, such as in example.com, because email apps turn them into links. Initials like J.R. or J. R. are fine.";
  }
  return null;
}

function knownOf(page, address) {
  const kept = address.toLowerCase();
  const member = (Array.isArray(page.members) ? page.members : []).find((each) => typeof each.address === "string" && each.address.toLowerCase() === kept);
  if (member !== undefined) {
    return { stop: member.name + " is already on this team with that email address.", more: "" };
  }
  const pending = page.invitations.filter((each) => each.address.toLowerCase() === kept);
  if (pending.some((each) => each.mayRevoke !== true)) {
    return { stop: "This address already has a pending invitation that you don't have permission to replace.", more: "" };
  }
  if (pending.length === 1) {
    return { stop: null, more: " This replaces the pending invitation for " + (roles[pending[0].role] ?? pending[0].role) + "." };
  }
  if (pending.length > 1) {
    return { stop: null, more: " This replaces the " + pending.length + " pending invitations for this address." };
  }
  return { stop: null, more: "" };
}

function inviteWords(reader, who, given) {
  const team = opened?.team.name ?? "the team";
  const role = roles[given.role] ?? given.role;
  return (
    "Invite " + who + " (" + given.address + ") to " + team + " as " + role + "? " +
    "They'll receive a one-time link by email that expires in 7 days." +
    (given.scoped ? " Their access will be limited. They won't be able to view team data." : "") +
    (given.guardianConsent ? " You are confirming that they are under 16 and have a parent or guardian's consent." : "") +
    (reader === "admin" && given.role === "admin" ? " Once they join, only the team owner can change their role." : "")
  );
}


// Whether the reader may hand the team to the member, as the service holds it (#433, ruling 92):
// the owner, to any live member but a support membership. The service decides, and also refuses a
// member who cannot own a team yet (ruling 94), which the page cannot know. A member whose account
// is gone has no address to name, and is not offered.
function mayHandOver(reader, member) {
  return reader === "owner" && member.role !== "owner" && member.supportReason === null && member.address !== null;
}

// Transferring ownership uses the same fresh verification and exact team as
// other changes. The service also enforces the owner's role and two-minute limit.
function handOverButton(item, member) {
  const actions = document.createElement("span");
  actions.className = "actions hand-over";
  const words =
    member.name + " (" + member.address + ") will become the team owner immediately. You will become an admin. " +
    "Only the new owner can transfer ownership back to you." +
    (member.scoped ? " Their access restrictions will be removed and they will be able to see all team data." : "");
  actions.append(stepButton("Transfer ownership", () =>
    ask(item, words, "Transfer ownership", ["transfer ownership", "Transferring ownership…"], (pass) =>
      change(pass, "/api/members/hand-over", { membership: member.membership }, (result) => {
        if (result.handedOver === true) {
          note(member.name + " is now the team owner. You are an admin.");
        } else {
          problem(member.name + " isn't eligible to own a team yet. You are still the owner.");
        }
      })
    )
  ));
  return actions;
}

// --- The team's audit log (#434 B9): shown to an owner and an admin alone, whose page has the
// members; who may see it was built without a ruling. Closed until asked for; once open, read
// again from its newest entry whenever the team is shown afresh. ---

const auditWords = {
  "team made": "Team created",
  "membership made": "Member added",
  "membership changed": "Membership changed",
  "membership removed": "Member removed",
  "invitation made": "Invitation sent",
  "invitation revoked": "Invitation revoked",
  "account recovered": "Account recovered by email",
  "address changed": "Email address changed",
  "support reader entered": "Support accessed team data",
  "team deleted": "Team deleted",
  "team marked for deletion": "Team marked for deletion",
  "team restored": "Team restored",
  "team to be purged now": "Team scheduled for permanent deletion",
  "team mark changed": "Team's deletion changed",
  "file deleted": "File deleted",
  "file restored": "File restored",
};

function auditWho(entry) {
  if (entry.actorKind === "person" || entry.actorKind === "user") {
    return entry.actorName ?? "a former member";
  }
  if (entry.actorKind === "operator" || entry.actorKind === "support reader") {
    return "Inferno Racing support";
  }
  if (entry.actorKind === "database role") {
    return "the service";
  }
  return entry.actorKind;
}

function auditPart(part, entry) {
  const who = part.name ?? "a former member";
  switch (part.kind) {
    case "member":
      return part.name !== null && part.name === entry.target ? null : ["member: ", who];
    case "person":
      return part.name !== null && part.name === entry.target ? null : ["for ", who];
    case "owner":
      return ["owner: ", who];
    case "by invitation":
      return ["invited by email"];
    case "role":
      return ["as ", roles[part.text] ?? part.text];
    case "scoped":
      return ["limited access"];
    case "until":
      return ["until ", time(part.at)];
    case "support":
      return ["reason: ", part.text];
    case "by the operator":
      return ["granted access by Inferno Racing"];
    case "guardian's consent":
      return part.at === null ? ["with parent or guardian consent"] : ["parent or guardian consent confirmed ", time(part.at)];
    case "confirmed by":
      return ["confirmed by ", who];
    case "text":
      return [part.text];
    case "why":
      return ["reason: ", part.text];
    case "other":
      return ["also recorded: ", part.text];
    default:
      return ["also recorded: ", [part.kind, part.text ?? part.name].filter((each) => each !== null && each !== undefined).join(" ")];
  }
}

function auditDetails(entry) {
  const pieces = [];
  for (const part of entry.details.map((each) => auditPart(each, entry))) {
    if (part === null) {
      continue;
    }
    if (pieces.length > 0) {
      pieces.push("; ");
    }
    pieces.push(...part);
  }
  if (typeof pieces[0] === "string") {
    pieces[0] = pieces[0].charAt(0).toUpperCase() + pieces[0].slice(1);
  }
  return pieces;
}

function auditItem(entry) {
  const what = document.createElement("strong");
  what.textContent = auditWords[entry.action] ?? entry.action;
  const item = document.createElement("li");
  item.append(what);
  if (entry.target !== null) {
    item.append(": ", entry.target);
  }
  item.append(line("By ", auditWho(entry), ", ", time(entry.at)));
  const details = auditDetails(entry);
  if (details.length > 0) {
    item.append(line(...details));
  }
  return item;
}

let audit = null;

function closeAudit() {
  audit = null;
  document.getElementById("audit").replaceChildren();
  show("audit-show", true);
  show("audit-none", false);
  show("audit-more", false);
}

// Read the newest audit entries or extend the list from its last cursor.
async function readAudit(older) {
  if (opened === null || !checkView()) {
    return;
  }
  const target = opened;
  const buttons = [document.getElementById("audit-show"), document.getElementById("audit-more")];
  for (const button of buttons) {
    button.disabled = true;
  }
  const answered = await posted("/api/view/audit", { ...view, before: older && audit !== null ? audit.last : null });
  for (const button of buttons) {
    button.disabled = false;
  }
  if (!checkView() || opened !== target) {
    return;
  }
  if (answered?.status === 400) {
    expired();
    return;
  }
  if (answered?.status === 403) {
    closeAudit();
    await reread();
    return;
  }
  if (answered === null || answered.status !== 200) {
    problem(messages.unavailable);
    return undefined;
  }
  const entries = answered.body.entries;
  const list = document.getElementById("audit");
  if (older) {
    list.append(...entries.map(auditItem));
  } else {
    list.replaceChildren(...entries.map(auditItem));
  }
  audit = { last: entries.length > 0 ? entries.at(-1).id : (audit?.last ?? null) };
  show("audit-show", false);
  show("audit-none", !older && entries.length === 0);
  show("audit-more", answered.body.more);
  return undefined;
}

document.getElementById("audit-show").addEventListener("click", () => {
  problem(null);
  readAudit(false);
});
document.getElementById("audit-more").addEventListener("click", () => {
  problem(null);
  readAudit(true);
});

function deviceItem(device) {
  const item = document.createElement("li");
  const name = document.createElement("strong");
  name.textContent = device.name;
  item.append(name, line(device.id), line("Linked ", time(device.createdAt)), line("Last contact ", time(device.lastSeenAt)));
  item.append(stepButton("Revoke uploader", () => {
    const team = opened?.team.name ?? "this team";
    ask(item, "Revoke " + device.name + " (" + device.id + ") from " + team + "? Its future uploads will be refused.", "Revoke uploader",
      ["revoke the uploader", "Revoking uploader…"],
      (pass) => change(pass, "/api/members/device/revoke", { id: device.id }, "Uploader revoked."));
  }, true));
  return item;
}

async function loadDevices() {
  const target = opened;
  const list = document.getElementById("devices");
  const status = document.getElementById("devices-status");
  list.replaceChildren();
  status.hidden = false;
  status.textContent = "Loading upload helpers…";
  const answered = await posted("/api/view/devices", view);
  if (opened !== target || !checkView()) {
    return;
  }
  if (answered?.status === 400) {
    expired();
    return;
  }
  if (answered?.status === 403) {
    show("devices-part", false);
    return;
  }
  if (answered?.status !== 200) {
    status.textContent = "Couldn't load upload helpers. Reopen Team to try again.";
    return;
  }
  list.replaceChildren(...answered.body.devices.map(deviceItem));
  status.textContent = "No linked upload helpers.";
  status.hidden = answered.body.devices.length > 0;
}

function showClients(clients) {
  document.getElementById("clients").replaceChildren(...clients.map((client) => {
    const item = clientItem(client, client.person === null ? "" : ", acts as " + client.person);
    item.append(stepButton("Unlink", () => ask(item, "Unlink " + client.name + "? It stops working at once.", "Unlink program",
      ["unlink the program", "Unlinking…"], (pass) => change(pass, "/api/cli/end", { id: client.id }, "Program unlinked.")), true));
    return item;
  }));
  show("clients-part", clients.length > 0);
}

function showDevices(page) {
  const enabled = page.devicesEnabled === true;
  show("devices-part", enabled);
  const code = document.getElementById("device-code");
  if (!enabled) {
    pairing = null;
    code.value = "";
    document.getElementById("device-name").value = "";
    document.getElementById("devices").replaceChildren();
    return;
  }
  if (pairing !== null) {
    if (pairing.until > Date.now()) {
      code.value = pairing.code;
    }
    pairing = null;
  }
  loadDevices();
}

document.getElementById("device-form").addEventListener("submit", (event) => {
  event.preventDefault();
  if (opened === null || changing || !checkView()) {
    return;
  }
  const form = document.getElementById("device-form");
  const nameField = document.getElementById("device-name");
  const codeField = document.getElementById("device-code");
  const name = nameField.value.trim();
  const code = codeField.value.trim();
  if (name.length === 0 || !isPairingCode(code)) {
    problem("Enter the uploader name and its 43-character pairing code.");
    return;
  }
  problem(null);
  ask(document.getElementById("device-entry"),
    "Approve " + name + " to upload recordings to " + opened.team.name + "? Compare this pairing code with the code shown on that Windows PC: " +
      code + ". Approve only if the codes match. You can revoke it from this page.",
    "Approve uploader",
    ["approve the uploader", "Approving uploader…"],
    (pass) => change(pass, "/api/members/device/approve", { code, name }, () => {
      codeField.value = "";
      nameField.value = "";
      note("Uploader approved. Return to the Windows uploader to confirm the team.");
    }),
    { sections: [form], focus: () => nameField.focus() });
});

// Use the app origin already obtained for Back to app. The restore route carries
// no session binding, upload approval or team identifier across origins.
function showRestoreFiles() {
  const app = document.getElementById("back-to-app");
  if (opened && !app.hidden) {
    app.href = new URL("/#team", app.href).href;
    app.textContent = "Back to Team";
  }
  const link = document.getElementById("restore-files-link");
  link.hidden = opened?.mayRestoreFiles !== true || app.hidden;
  link.href = link.hidden ? "" : new URL("/#team/restore-files", app.href).href;
}

function showTeam(name, page) {
  document.getElementById("team-name").textContent = name;
  document.getElementById("role").textContent = roles[page.role] ?? page.role;
  const hasMembers = Array.isArray(page.members);
  document.getElementById("members").replaceChildren(...(hasMembers ? page.members.map((member) => memberItem(member, page.role)) : []));
  show("members-part", hasMembers);
  document.getElementById("invitations-title").textContent = hasMembers ? "Pending" : "Your pending invitations";
  document.getElementById("invitations").replaceChildren(...page.invitations.map(invitationItem));
  show("no-invitations", page.invitations.length === 0);
  showInvite(page);
  showSupport(page);
  showDevices(page);
  showClients(page.clis ?? []);
  showRestoreFiles();
  show("audit-part", hasMembers);
  if (hasMembers && audit !== null) {
    readAudit(false);
  } else {
    closeAudit();
  }
  show("team", true);
}

function start() {
  show("retry", false);
  problem(null);
  leaving = false;
  reread();
}

async function openOnApp(signIn = false) {
  if (pairing !== null && pairing.until > Date.now()) {
    try {
      sessionStorage.setItem(pairingKey, JSON.stringify({ code: pairing.code, until: pairing.until }));
    } catch {
      // The uploader's paste fallback remains available.
    }
  }
  if (!(await openViewFromApp("team", signIn))) {
    try {
      sessionStorage.removeItem(pairingKey);
    } catch {
      // The browser disallows storage.
    }
    problem(messages.unavailable);
    show("retry", !signIn);
  }
}

showAppLink("back-to-app").then(showRestoreFiles);
document.getElementById("retry").addEventListener("click", () => {
  if (view === null) {
    openOnApp();
  } else {
    start();
  }
});
document.getElementById("sign-in-again").addEventListener("click", () => openOnApp(true));
if (view !== null) {
  document.getElementById("account-link").href = "/account#" + new URLSearchParams({ binding: view.binding });
  watchView(view, returnHome, () => reread(true));
  start();
} else if (hasViewBinding()) {
  expired();
} else {
  openOnApp();
}
