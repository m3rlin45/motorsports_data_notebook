"""Y1 (round 4), step 2. Every reference window against every other window of the same circuit and setup period whose bounding box
touches it: mapping by position, one alignment shift chosen on steering only, input distances, sums of squares. Pairs are kept on
position and steering mismatch only (within the loosest rung, 20%); yaw and the flag never select. Output: pairs.pkl."""
import sys
import time
from multiprocessing import get_context

import numpy as np
import pandas as pd

import y1lib as L

P = None


def work(chunk):
    rows, tried = [], 0
    for i in chunk:
        a = P[i]
        for b in P:
            if b.i == a.i or b.circuit != a.circuit or b.period != a.period:
                continue
            if b.box[0] > a.box[1] + L.LATERAL or b.box[1] < a.box[0] - L.LATERAL or b.box[2] > a.box[3] + L.LATERAL or b.box[3] < a.box[2] - L.LATERAL:
                continue
            tried += 1
            row = L.evaluate(a, b)
            if row is not None:
                row["same_date"], row["fit_date"], row["same_sid"] = a.date == b.date, a.rot != b.rot, a.sid == b.sid
                rows.append(row)
    return rows, tried


if __name__ == "__main__":
    workers = int(sys.argv[1]) if len(sys.argv) > 1 else 4
    dev = L.frame()
    P = L.passes(dev, pd.read_pickle(L.OUT / "pred.pkl").set_index("window_id"))
    L.project(P[0].x, P[0].y, P[1].x, P[1].y)
    order = np.random.default_rng(0).permutation(len(P))
    chunks = [list(c) for c in np.array_split(order, max(workers * 40, 1))]
    started = time.monotonic()
    rows, tried = [], 0
    with get_context("fork").Pool(workers) as pool:
        for k, (r, t) in enumerate(pool.imap_unordered(work, chunks)):
            rows += r; tried += t
            if k % 20 == 0:
                print(f"chunk {k} of {len(chunks)}: {len(rows)} pairs kept of {tried} tried, {time.monotonic() - started:.0f} s", flush=True)
    p = pd.DataFrame(rows)
    p.to_pickle(L.OUT / "pairs.pkl")
    print(f"windows {len(P)} | candidate pairs tried {tried} | kept (steering mismatch within 20% with or without the shift) {len(p)} | {time.monotonic() - started:.0f} s on {workers} workers")
    print("same date", int(p.same_date.sum()), "| other date", int((~p.same_date).sum()), "| other date and a fit date of the reference's rotation", int((~p.same_date & p.fit_date).sum()))
