import { useState } from "react";
import { activeAlerts, requestAlerts, stopAlerts } from "./sync";

export function Alerts() {
  const [on, setOn] = useState(activeAlerts);
  const [busy, setBusy] = useState(false);
  const [status, setStatus] = useState("");
  const [storage, setStorage] = useState("");
  async function change() {
    setBusy(true);
    try {
      if (on) {
        await stopAlerts();
        setOn(false);
        setStatus("Alerts off. Review edits in Outbox.");
      } else {
        await requestAlerts();
        setOn(true);
        setStatus("Alerts enabled. Review edits in Outbox.");
      }
    } catch {
      setOn(activeAlerts());
      setStatus(
        "Alerts unavailable. Check permissions or open the installed app. Review edits in Outbox.",
      );
    } finally {
      setBusy(false);
    }
  }
  async function keep() {
    try {
      if (await navigator.storage?.persist()) {
        setStorage("The browser granted persistent storage.");
        return;
      }
    } catch {}
    setStorage("The browser may clear local work. Sync as soon as possible.");
  }
  return (
    <section>
      <h3>On this device</h3>
      <p>
        Keep pending edits here between visits. On iPhone, open Race day from
        the Home Screen.
      </p>
      <button onClick={keep}>Request persistent storage</button>
      <p role="status">{storage}</p>
      <p>
        Get a private alert if this browser finds conflicting edits during sync.
        Anyone using this device can see the alert.
      </p>
      <button disabled={busy} onClick={change}>
        {on ? "Turn off alerts" : "Enable conflict alerts"}
      </button>
      <p role="status">{status}</p>
    </section>
  );
}
