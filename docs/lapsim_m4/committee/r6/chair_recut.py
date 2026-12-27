
import pickle, sys, numpy as np, pandas as pd
sys.path.insert(0, 'data')
import merit, harness as h
pd.set_option('display.width', 250); pd.set_option('display.max_columns', 30)
w = merit.windows()
dc = pd.read_pickle('chair_target_dc.pkl')[['window_id','sse','sse_formula']]
t = w.merge(dc, on='window_id')
assert len(t) == 7668
t['slide'] = t.counter_s >= merit.SLIDE_S
t['long'] = t.counter_s >= 0.3
t['new'] = np.where(t.slide, 'slide', t.kind)

def fig(x, col):
    s = x.groupby('date')[['samples','yaw2',col]].sum()
    return 100*np.sqrt(s[col]/s.samples).mean()/np.sqrt(s.yaw2/s.samples).mean()
def rmse(x, col):
    s = x.groupby('date')[['samples',col]].sum()
    return np.sqrt(s[col]/s.samples).mean()
def row(name, x):
    return dict(row=name, turns=len(x), dates=x.date.nunique(), fixes=int(x.samples.sum()), V1=round(fig(x,'sse'),1), formula=round(fig(x,'sse_formula'),1),
                V1_dps=round(rmse(x,'sse'),2), formula_dps=round(rmse(x,'sse_formula'),2), margin=round(rmse(x,'sse')-rmse(x,'sse_formula'),2),
                share_sq=round(100*x.sse.sum()/t.sse.sum(),1))
rows = [row('all, as today', t)]
for k in merit.KINDS: rows.append(row('today: '+k, t[t.kind==k]))
rows.append(row('NEW all gripping', t[~t.slide]))
for k in merit.KINDS: rows.append(row('new: '+k, t[(t.kind==k)&~t.slide]))
rows.append(row('new: slide', t[t.slide]))
rows.append(row('  slide 0.3 s+', t[t.long]))
rows.append(row('  slide 0.12-0.3', t[t.slide&~t.long]))
print(pd.DataFrame(rows).to_string(index=False))
print()
print('slides by old kind'); print(pd.crosstab(t.kind, t.slide))
print('by circuit'); c = t.groupby('circuit').agg(turns=('slide','size'), slides=('slide','sum'), long=('long','sum')); c['pct']=(100*c.slides/c.turns).round(1); print(c)
print('by date: share of slides min/median/max', (100*t.groupby('date').slide.mean()).describe().round(1).to_dict())
# yaw reversal diagnostic
dev = h.dev()
def rev(turn, thr=8.0, n=3):
    def run(m):
        b = r = 0
        for f in m:
            r = r+1 if f else 0; b = max(b, r)
        return b
    return run(turn.yaw > thr) >= n and run(turn.yaw < -thr) >= n
rv = {r.window_id: rev(r.turn) for r in dev.itertuples()}
t['yawrev'] = t.window_id.map(rv)
print('yaw reverses (both signs beyond 8 deg/s for 0.12 s) by old kind and slide'); print(pd.crosstab([t.kind, t.slide], t.yawrev))
# unflagged, swing > 5
g = t[~t.slide]
print('unflagged swing>5: turns', int((g.swing>5).sum()), 'share of gripping sq err %.1f' % (100*g[g.swing>5].sse.sum()/g.sse.sum()), 'fig without them %.1f' % fig(g[g.swing<=5],'sse'), 'formula %.1f' % fig(g[g.swing<=5],'sse_formula'))
# corners
from scipy.cluster.vq import kmeans2
ex = merit.extra()
t['mx'] = t.window_id.map(lambda i: float(np.nanmean(ex.loc[i].x))); t['my'] = t.window_id.map(lambda i: float(np.nanmean(ex.loc[i].y)))
out = []
for cname, x in t.groupby('circuit'):
    cen, lab = kmeans2(x[['mx','my']].to_numpy(), 12, seed=814, minit='++')
    x = x.assign(cell=lab)
    a = x.groupby('cell').agg(turns=('slide','size'), slides=('slide','sum')); a['pct'] = (100*a.slides/a.turns).round(0); a['circuit']=cname
    out.append(a)
a = pd.concat(out); print('corner cells (12 per circuit): slide share'); print(a.sort_values('pct', ascending=False).head(8).to_string()); print('cells over 50%:', int((a.pct>50).sum()), 'over 25%:', int((a.pct>25).sum()), 'of', len(a))
t.drop(columns=['mx','my']).to_pickle('r6/recut.pkl')
