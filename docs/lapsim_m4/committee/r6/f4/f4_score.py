import pickle, sys, numpy as np, pandas as pd
from pathlib import Path
CM = Path("/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee")
sys.path.insert(0, str(CM / "data"))
import merit
pd.set_option('display.width', 250)
w = merit.windows()[['window_id','date','samples','yaw2','circuit']]
c = pd.read_pickle(CM/'r6'/'f3'/'classes.pkl').reset_index()[['window_id','kind','S','D','D2']]
def load(tag, seed):
    return pd.concat([pickle.load(open(CM/'r6'/tag.lower()/'eval'/f'{tag}_r{k}_{seed}.pkl', 'rb'))['check'][['window_id','sse','sse_formula']] for k in (1,2,3)])
def fig(x, col):
    s = x.groupby('date')[['samples','yaw2',col]].sum()
    return 100*np.sqrt(s[col]/s.samples).mean()/np.sqrt(s.yaw2/s.samples).mean()
def rmse(x, col):
    s = x.groupby('date')[['samples',col]].sum()
    return np.sqrt(s[col]/s.samples).mean()
rng = np.random.default_rng(814)
for seed in (814, 815, 816):
    t = w.merge(c, on='window_id').merge(load('F4', seed), on='window_id').merge(load('F2', seed).rename(columns={'sse':'f2','sse_formula':'f2f'}), on='window_id'); assert len(t) == 7668
    g = t[~t.S]
    sel = [('all without slides', g)] + [(k, g[g.D2==k]) for k in merit.KINDS] + ([(cc, g[g.circuit==cc]) for cc in sorted(g.circuit.unique())] if seed == 814 else [])
    out = [dict(row=n, turns=len(x), sim=round(fig(x,'sse'),2), formula=round(fig(x,'sse_formula'),2), gate=round(rmse(x,'sse')-rmse(x,'sse_formula'),2), sim_dps=round(rmse(x,'sse'),2), share_sq=round(100*x.sse.sum()/g.sse.sum(),1)) for n, x in sel]
    print('=== seed', seed); print(pd.DataFrame(out).to_string(index=False))
    dates = g.date.unique(); by = {d: x for d, x in g.groupby('date')}
    bs = np.array([(lambda b: (fig(b,'sse'), fig(b,'sse')-fig(b,'f2')))(pd.concat([by[d].assign(date=i) for i, d in enumerate(rng.choice(dates, len(dates)))])) for _ in range(1000)])
    print('all without slides %.2f (%.1f to %.1f); minus F2 %+.2f (%+.2f to %+.2f)' % (fig(g,'sse'), *np.percentile(bs[:,0],[2.5,97.5]), fig(g,'sse')-fig(g,'f2'), *np.percentile(bs[:,1],[2.5,97.5])))
    if seed == 814:
        mo = g[(g.kind=='direction change') & ~g.D]; print('the 103 jab turns: %.1f, %.1f%% of squared error' % (fig(mo,'sse'), 100*mo.sse.sum()/g.sse.sum()))
        s = t[t.S]; print('excluded slides: %d turns, sim %.1f formula %.1f; all 7,668 turns: sim %.1f formula %.1f' % (len(s), fig(s,'sse'), fig(s,'sse_formula'), fig(t,'sse'), fig(t,'sse_formula')))
