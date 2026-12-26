"""m4-physics, round 4. Check of d12 part B: are any per-date sums negative in the rows quoted (gripping)?"""
import sys
from pathlib import Path
import numpy as np
import pandas as pd
HERE = Path(__file__).parent
sys.path.insert(0, str(HERE.parent.parent / "data"))
import merit
w = merit.windows().set_index("window_id")
m = pd.read_pickle(HERE / "matched.pkl").set_index("window_id").join(w[["date", "group", "kind"]], rsuffix="_w")
for pool in ("cross", "same"):
    x = m[m[f"sse_{pool}3"].notna() & m[f"sse_{pool}1"].notna()]
    own = 1.5 * x[f"sse_{pool}3"] - 0.5 * x[f"sse_{pool}1"]
    for name, sel in (("gripping", x.group == "gripping"), ("sliding", x.group == "sliding"), ("gentle", x.kind == "gentle"), ("all", x.group.notna())):
        s = own[sel].groupby(x.date[sel]).sum()
        print(pool, name, "dates", len(s), "negative date sums", int((s < 0).sum()))
