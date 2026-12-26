"""Read-only: extreme and nonfinite counts of the 2.5 ms repeats from tables/part_ii_2p5ms.csv."""
import sys
import pandas as pd
t = pd.read_csv(sys.argv[1])
x = [c for c in t.columns if c.startswith("fitx_") or c.startswith("chkx_")]
print(len(t), "rows;", t[x].sum().to_dict())
