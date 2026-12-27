"""Y3: print the fit-date selection tables stored in the rule files (three decimals), and the chosen points. Usage: s06_selection.py SEED"""
import sys

import pandas as pd

import y3lib as L

pd.set_option("display.width", 250)
seed = int(sys.argv[1])
for k in (1, 2, 3):
    for arm in ("A0", "A1", "B"):
        path = L.HERE / "rules" / f"{seed}_r{k}_{arm}.pkl"
        if not path.exists():
            continue
        rule = L.load(path)
        sel = rule["selection"]
        print(f"== rotation {k} arm {arm}: point {rule['point']}; fit-date V1 all {rule['base']['all']:.2f} gripping {rule['base']['gripping']:.2f} sliding {rule['base']['sliding']:.2f}; candidate fixes {rule['candidates']}, positive {rule['positives']}")
        chosen = sel[(sel.th_on == rule["point"][0]) & (sel.th_off == rule["point"][1]) & (sel.n_on == rule["point"][2])]
        print("chosen:", chosen.round(3).to_dict("records"))
        print(sel.round(3).to_string())
