"""Writes the 200 debugging turns (the selection of dbg_schema.py) to dbg_ids.txt."""
import sys
from pathlib import Path
C = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(C / "data"))
import harness as h, merit
fit, check = h.rotation(h.dev(), 1)
w = merit.windows().set_index("window_id")
ids = list(fit.window_id[::max(1, len(fit) // 150)][:150])
ids += [x for x in fit.window_id if w.counter_s[x] >= 0.3 and x not in ids][:50]
assert len(ids) == 200 and len(set(ids)) == 200
open(Path(__file__).parent / "dbg_ids.txt", "w").write("\n".join(ids) + "\n")
print(len(ids))
