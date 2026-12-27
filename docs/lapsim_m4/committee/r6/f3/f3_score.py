import pickle, sys, numpy as np, pandas as pd
from pathlib import Path
CM = Path("/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee")
sys.path.insert(0, str(CM / "data"))
import merit
pd.set_option('display.width', 250)
w = merit.windows()[['window_id','date','samples','yaw2']]
c = pd.read_pickle(CM/'r6'/'f3'/'classes.pkl').reset_index()[['window_id','kind','S','D','D1','D2']]
def load(pat, seed):
    return pd.concat([pickle.load(open(str(pat).format(k=k, seed=seed), 'rb'))['check'][['window_id','sse','sse_formula']] for k in (1,2,3)])
def fig(x, col):
    s = x.groupby('date')[['samples','yaw2',col]].sum()
    return 100*np.sqrt(s[col]/s.samples).mean()/np.sqrt(s.yaw2/s.samples).mean()
def rmse(x, col):
    s = x.groupby('date')[['samples',col]].sum()
    return np.sqrt(s[col]/s.samples).mean()
def table(g, cls, a, af):
    out = [dict(row='all without slides', turns=len(g), sim=round(fig(g,a),2), formula=round(fig(g,af),2), gate=round(rmse(g,a)-rmse(g,af),2), share_sq=100.0)]
    for k in merit.KINDS:
        x = g[g[cls]==k]; out.append(dict(row=k, turns=len(x), sim=round(fig(x,a),2), formula=round(fig(x,af),2), gate=round(rmse(x,a)-rmse(x,af),2), share_sq=round(100*x[a].sum()/g[a].sum(),1)))
    return pd.DataFrame(out).to_string(index=False)
rng = np.random.default_rng(814)
for seed in (814, 815, 816):
    f2 = load(CM/'r6'/'f2'/'eval'/'F2_r{k}_{seed}.pkl', seed).rename(columns={'sse':'f2','sse_formula':'f2f'})
    f3 = load(CM/'r6'/'f3'/'eval'/'F3_r{k}_{seed}.pkl', seed).rename(columns={'sse':'f3','sse_formula':'f3f'})
    t = w.merge(c, on='window_id').merge(f2, on='window_id').merge(f3, on='window_id'); assert len(t) == 7668
    g = t[~t.S]
    print('=== seed', seed)
    if seed == 814:
        print('today, F2 predictions'); print(table(g, 'kind', 'f2', 'f2f'))
        print('D2 classes, F2 predictions (reclassification only)'); print(table(g, 'D2', 'f2', 'f2f'))
        print('D1 classes, F2 predictions (reclassification only)'); print(table(g, 'D1', 'f2', 'f2f'))
        mo = g[(g.kind=='direction change') & ~g.D]; mi = g[(g.kind!='direction change') & g.D]
        print('moved out of direction change: %d turns, sim %.1f formula %.1f, %.1f%% of squared error' % (len(mo), fig(mo,'f2'), fig(mo,'f2f'), 100*mo.f2.sum()/g.f2.sum()))
        print('moved in under D1: %d turns, sim %.1f formula %.1f' % (len(mi), fig(mi,'f2'), fig(mi,'f2f')))
        stay = g[(g.kind=='direction change') & g.D]; print('stay direction change: %d turns, sim %.1f formula %.1f' % (len(stay), fig(stay,'f2'), fig(stay,'f2f')))
    print('D1 classes, D1 refit'); print(table(g, 'D1', 'f3', 'f3f'))
    dates = g.date.unique(); by = {d: x for d, x in g.groupby('date')}
    bs = [(lambda b: fig(b,'f3')-fig(b,'f2'))(pd.concat([by[d].assign(date=i) for i, d in enumerate(rng.choice(dates, len(dates)))])) for _ in range(1000)]
    print('refit minus F2, all without slides: %+.2f (%+.2f to %+.2f)' % (fig(g,'f3')-fig(g,'f2'), *np.percentile(bs,[2.5,97.5])))
