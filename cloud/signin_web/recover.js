// The page that asks for a recovery's link (#434, "The email address, and recovery"): the
// account's address is sent, and whatever the service did with it the page says the same thing,
// since the service's answer is the same whether or not an account has the address. Loaded after
// common.js. The one answer of the ask that is neither that nor a refused address is 503: the
// service had too many asks in hand to read this one.
//
// A button sends it, not a form: the host's content policy allows no form to be submitted.
"use strict";

const messages = {
  empty: "Give your account's email address.",
  notAnAddress: "That is not an email address a link can be mailed to. Check it and try again.",
  busy: "Too many people are asking for a link right now. Try again in a moment.",
  unavailable: "Something went wrong on our side. Wait a minute, then try again.",
};

const input = document.getElementById("address");
const button = document.getElementById("ask");
const differentEmail = document.getElementById("different-email");
let asking = false;

async function ask() {
  if (asking || button.disabled) {
    return;
  }
  const address = input.value.trim();
  if (address === "") {
    problem(messages.empty);
    return;
  }
  asking = true;
  button.disabled = true;
  problem(null);
  show("sending", true);
  let answer;
  try {
    answer = await post("/api/recovery/ask", { address });
  } catch {
    answer = null;
  }
  show("sending", false);
  asking = false;
  if (answer !== null && answer.status === 200) {
    show("asking", false);
    show("asked", true);
    differentEmail.focus?.();
    return;
  }
  button.disabled = false;
  const status = answer === null ? null : answer.status;
  problem(status === 400 ? messages.notAnAddress : status === 503 ? messages.busy : messages.unavailable);
}

button.addEventListener("click", ask);
differentEmail.addEventListener("click", () => {
  input.value = "";
  button.disabled = false;
  problem(null);
  show("asked", false);
  show("asking", true);
  input.focus?.();
});
input.addEventListener("keydown", (event) => {
  if (event.key === "Enter") {
    event.preventDefault();
    ask();
  }
});
