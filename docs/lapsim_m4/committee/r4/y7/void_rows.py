"""Y7 step 6 (added after the header; see the report's deviations). If control 4's fail voids the flagged rows: the all-turns
figure with every flagged turn left at V1's error (the learner's correction applied to gripping turns only). From per_window.csv."""
import numpy as np
import pandas as pd

import y7lib as L

import merit  # noqa: E402

t = pd.read_csv(L.HERE / "per_window.csv")
out = []
rng_seed = L.SEED
for arm in ("T0", "T1", "T2", "loco"):
    mixed = t.assign(sse=np.where(t.group == "sliding", t.V1, t[arm]))
    m = merit.merit(mixed).pct
    g = mixed.groupby("date")[["samples", "yaw2", "sse", "V1"]].sum()
    rng = np.random.default_rng(rng_seed)
    draws = rng.integers(0, len(g), size=(2000, len(g)))
    def fig(d, c):
        return 100 * np.sqrt(g[c].to_numpy()[d] / g.samples.to_numpy()[d]).mean() / np.sqrt(g.yaw2.to_numpy()[d] / g.samples.to_numpy()[d]).mean()
    lev = np.array([fig(d, "sse") for d in draws]); dif = lev - np.array([fig(d, "V1") for d in draws])
    out.append(f"{arm}: all {m['all']:.1f} [{np.percentile(lev, 2.5):.1f}, {np.percentile(lev, 97.5):.1f}], against V1 {m['all'] - 17.2:+.2f}"
               f" [{np.percentile(dif, 2.5):+.2f}, {np.percentile(dif, 97.5):+.2f}]; direction change {m['direction change']:.1f}; gripping {m['gripping']:.1f}; sliding {m['sliding']:.1f}")
text = "== All turns with flagged turns left at V1's error (learner applied to gripping turns only)\n" + "\n".join(out)
print(text)
(L.HERE / "out_void_rows.txt").write_text(text + "\n")
