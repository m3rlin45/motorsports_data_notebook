"""Classes under rule D, from measured signals only."""
import sys, numpy as np, pandas as pd
from pathlib import Path
CM = Path("/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee")
sys.path.insert(0, str(CM / "data"))
import merit, harness as h
dev = h.dev(); ex = merit.extra(); t = pd.read_pickle(CM/'r6'/'recut_S.pkl').set_index('window_id')
def run(m):
    b = c = 0
    for f in m:
        c = c + 1 if f else 0; b = max(b, c)
    return b
rows = []
for r in dev.itertuples():
    y = r.turn.yaw; e = ex.loc[r.window_id]
    g = np.percentile(np.abs(e.lat_g), 95) / float(np.ravel(e.mu)[0])
    rows.append(dict(window_id=r.window_id, D=bool(run(y > 5) >= 5 and run(y < -5) >= 5), grip='gentle' if g < 0.5 else 'near limit' if g >= 0.8 else 'medium', g=g))
d = pd.DataFrame(rows).set_index('window_id').join(t[['kind','S','circuit','samples']])
nd = d[d.kind != 'direction change']
print('known answer: grip class reproduces the repo class on %d of %d turns that are not direction changes' % ((nd.grip == nd.kind).sum(), len(nd)))
d['D1'] = np.where(d.D, 'direction change', d.grip)
d['D2'] = np.where((d.kind == 'direction change') & d.D, 'direction change', np.where(d.kind == 'direction change', d.grip, d.kind))
g = d[~d.S]
print('without slides:', len(g)); print('today x D1'); print(pd.crosstab(g.kind, g.D1)); print('today x D2'); print(pd.crosstab(g.kind, g.D2))
print('slides (excluded) with rule D true:', int((d.S & d.D).sum()), 'of', int(d.S.sum()))
d.to_pickle(CM/'r6'/'f3'/'classes.pkl')
