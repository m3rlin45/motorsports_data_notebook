import pickle, sys, numpy as np, pandas as pd
from pathlib import Path
CM = Path("/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee")
sys.path.insert(0, str(CM / "data"))
import merit
pd.set_option('display.width', 250)
t0 = pd.read_pickle(CM/'r6'/'recut_S.pkl')[['window_id','date','kind','circuit','period','samples','yaw2','S','yawrev']]
dc = pd.read_pickle(CM/'chair_target_dc.pkl')[['window_id','sse_shift_gain','sse_shift','sse_gain']]
def load(pat, seed):
    return pd.concat([pickle.load(open(str(pat).format(k=k, seed=seed), 'rb'))['check'][['window_id','sse','sse_formula']] for k in (1,2,3)])
def fig(x, col):
    s = x.groupby('date')[['samples','yaw2',col]].sum()
    return 100*np.sqrt(s[col]/s.samples).mean()/np.sqrt(s.yaw2/s.samples).mean()
def rmse(x, col):
    s = x.groupby('date')[['samples',col]].sum()
    return np.sqrt(s[col]/s.samples).mean()
rng = np.random.default_rng(814)
for seed in (814, 815, 816):
    v = load(CM/'r2'/'z3'/'eval'/'V1_r{k}_{seed}.pkl', seed).rename(columns={'sse':'v1','sse_formula':'v1f'})
    f = load(CM/'r6'/'f2'/'eval'/'F2_r{k}_{seed}.pkl', seed).rename(columns={'sse':'f2','sse_formula':'f2f'})
    t = t0.merge(v, on='window_id').merge(f, on='window_id').merge(dc, on='window_id'); assert len(t) == 7668
    g = t[~t.S]
    sel = [('all without slides', g)] + [(k, g[g.kind==k]) for k in merit.KINDS] + [(c, g[g.circuit==c]) for c in sorted(g.circuit.unique())]
    out = [dict(row=n, turns=len(x), dates=x.date.nunique(), share_sq=round(100*x.f2.sum()/g.f2.sum(),1), F2=round(fig(x,'f2'),2), V1_saved=round(fig(x,'v1'),2), formula=round(fig(x,'f2f'),2), formula_saved=round(fig(x,'v1f'),2),
                gate=round(rmse(x,'f2')-rmse(x,'f2f'),2), F2_dps=round(rmse(x,'f2'),2), yaw_rms=round(float(np.sqrt(x.groupby('date').yaw2.sum()/x.groupby('date').samples.sum()).mean()),1)) for n, x in sel]
    print('seed', seed); print(pd.DataFrame(out).to_string(index=False))
    if seed == 814:
        dates = g.date.unique(); by = {d: x for d, x in g.groupby('date')}
        bs = []
        for _ in range(2000):
            b = pd.concat([by[d].assign(date=i) for i, d in enumerate(rng.choice(dates, len(dates)))]); bs.append((fig(b,'f2'), fig(b,'f2')-fig(b,'v1'), fig(b,'f2')-fig(b,'f2f')))
        bs = np.array(bs); print('814 intervals: F2 (%.1f to %.1f); F2 minus saved V1 (%+.2f to %+.2f); F2 minus formula (%+.2f to %+.2f)' % tuple(np.percentile(bs, [2.5,97.5], axis=0).T.ravel()))
        print('oracles on saved V1, slide-free: per-turn time shift %.1f, gain %.1f, shift and gain %.1f' % (fig(g,'sse_shift'), fig(g,'sse_gain'), fig(g,'sse_shift_gain')))
        dcg = g[g.kind=='direction change']
        print('direction change by yaw reversal:', {bool(a): (len(x), round(fig(x,'f2'),1)) for a, x in dcg.groupby('yawrev')})
        print('by period:', {a: (len(x), round(fig(x,'f2'),1)) for a, x in g.groupby('period')})
        d = pd.Series({a: fig(x,'f2') for a, x in g.groupby('date')}); print('by date: min %.1f median %.1f max %.1f; dates at or under 10: %d of %d' % (d.min(), d.median(), d.max(), int((d<=10).sum()), len(d)))
    print()
