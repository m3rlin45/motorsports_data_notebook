"""Y7 step 5 (added after the header; see the report's deviations). Per-date paired differences of RMSE against V1 on the same
turns (deg/s), from per_window.csv: harness.paired by type, and the same by flag and run length."""
import numpy as np
import pandas as pd

import y7lib as L

import harness as h  # noqa: E402

pd.set_option("display.width", 250); pd.set_option("display.max_columns", 80); pd.set_option("display.max_rows", 500)
t = pd.read_csv(L.HERE / "per_window.csv")
out = []
for arm in ("T0", "T1", "T2", "placebo", "loco"):
    p = h.paired(t, a=arm, b="V1")
    extra = {}
    for name, mask in (("gripping", t.group == "gripping"), ("sliding", t.group == "sliding"), ("runs 0.3 s or more", t.counter_s >= 0.3 - 1e-9),
                       ("runs 0.12 to 0.3 s", (t.counter_s >= 0.12 - 1e-9) & (t.counter_s < 0.3 - 1e-9))):
        extra[name] = h.paired(t[mask].assign(kind="x"), a=arm, b="V1").loc["all"]
    p = pd.concat([p, pd.DataFrame(extra).T])
    out.append(f"\n== {arm} minus V1, RMSE per date (deg/s): mean over dates, sd, dates, share of dates below zero, se\n" + p.round(3).to_string())
both = pd.concat([t, t.assign(kind="all")])
sums = both[both.kind == "all"].groupby("date")[["samples", "yaw2", "V1", "T0", "T1", "T2", "placebo", "loco"]].sum()
pct = pd.DataFrame({c: 100 * np.sqrt(sums[c] / sums.yaw2) for c in ("V1", "T0", "T1", "T2", "placebo", "loco")})
pct["circuit"] = t.groupby("date").circuit.first(); pct["turns"] = t.groupby("date").size(); pct["sliding turns"] = t[t.group == "sliding"].groupby("date").size()
out.append("\n== All turns by date, RMSE as % of that date's rms yaw rate\n" + pct.round(1).to_string())
out.append("\ndates where the arm is below V1: " + str({c: int((pct[c] < pct.V1).sum()) for c in ("T0", "T1", "T2", "placebo", "loco")}) + f" of {len(pct)}")
text = "\n".join(out)
print(text)
(L.HERE / "out_per_date.txt").write_text(text + "\n")
