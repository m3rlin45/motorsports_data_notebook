"""Y3 debugging before the header: the scoring tables on the 200 debug turns, with rules built on the same turns
(in-sample, operating point forced so that holds occur). Plumbing only."""
import y3lib as L

sim = L.load(L.HERE / "sim" / "debug.pkl")
for arm in ("A0", "A1", "B"):
    rule = L.build_rule(sim, arm, 814)
    rule["point"] = (0.9, 0.7, 3)
    L.save(rule, L.HERE / "rules" / f"debug_{arm}.pkl")
