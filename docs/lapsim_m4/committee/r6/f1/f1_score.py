import pickle, sys, numpy as np, pandas as pd
from pathlib import Path
CM = Path("/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee")
sys.path.insert(0, str(CM / "data"))
import merit
pd.set_option('display.width', 250)
w = merit.windows()[['window_id','date','kind','samples','yaw2','counter_s']]
w['slide'] = w.counter_s >= merit.SLIDE_S
def load(pat, seed):
    parts = []
    for k in (1,2,3):
        o = pickle.load(open(str(pat).format(k=k, seed=seed), 'rb'))
        parts.append(o['check'][['window_id','sse','sse_formula']])
    return pd.concat(parts)
def fig(x, col):
    s = x.groupby('date')[['samples','yaw2',col]].sum()
    return 100*np.sqrt(s[col]/s.samples).mean()/np.sqrt(s.yaw2/s.samples).mean()
def rmse(x, col):
    s = x.groupby('date')[['samples',col]].sum()
    return np.sqrt(s[col]/s.samples).mean()
ROWS = [('all', lambda t: t), ('gripping', lambda t: t[~t.slide]), ('sliding', lambda t: t[t.slide])]
for kd in merit.KINDS:
    ROWS.append((kd, lambda t, kd=kd: t[t.kind==kd]))
    ROWS.append((kd+', no slides', lambda t, kd=kd: t[(t.kind==kd)&~t.slide]))
rng = np.random.default_rng(814)
for seed in (814, 815, 816):
    v = load(CM/'r2'/'z3'/'eval'/'V1_r{k}_{seed}.pkl', seed).rename(columns={'sse':'v1','sse_formula':'v1f'})
    f = load(CM/'r6'/'f1'/'eval'/'F1_r{k}_{seed}.pkl', seed).rename(columns={'sse':'f1','sse_formula':'f1f'})
    t = w.merge(v, on='window_id').merge(f, on='window_id'); assert len(t) == 7668
    dates = t.date.unique(); by = {d: g for d, g in t.groupby('date')}
    out = []
    for name, sel in ROWS:
        x = sel(t)
        diffs = []
        for _ in range(2000 if name in ('all','gripping','sliding') else 0):
            b = pd.concat([by[d].assign(date=i) for i, d in enumerate(rng.choice(dates, len(dates)))]); b = sel(b)
            diffs.append(fig(b,'f1')-fig(b,'v1'))
        ci = '(%+.2f to %+.2f)' % tuple(np.percentile(diffs,[2.5,97.5])) if diffs else ''
        out.append(dict(row=name, turns=len(x), V1=round(fig(x,'v1'),2), F1=round(fig(x,'f1'),2), diff=round(fig(x,'f1')-fig(x,'v1'),2), ci=ci,
                        formula=round(fig(x,'v1f'),2), formula_clean=round(fig(x,'f1f'),2),
                        gate_V1=round(rmse(x,'v1')-rmse(x,'v1f'),2), gate_F1=round(rmse(x,'f1')-rmse(x,'f1f'),2), F1_dps=round(rmse(x,'f1'),2)))
    print('seed', seed); print(pd.DataFrame(out).to_string(index=False)); print()
# fit dates vs check for F1 seed 814 (clean fit frame)
for k in (1,2,3):
    o = pickle.load(open(CM/'r6'/'f1'/'eval'/f'F1_r{k}_814.pkl','rb'))
    tr = w.merge(o['train'][['window_id','sse']], on='window_id'); ck = w.merge(o['check'][['window_id','sse']], on='window_id')
    print('r%d F1 fit dates (clean) %.1f; check gripping %.1f' % (k, fig(tr,'sse'), fig(ck[~ck.slide],'sse')), {a: round(float(b),3) for a,b in o['values'].items()})
