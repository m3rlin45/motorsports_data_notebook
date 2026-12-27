import sys, numpy as np, pandas as pd
sys.path.insert(0, 'data')
import merit, harness as h
pd.set_option('display.width', 250)
dev = h.dev()
def run(turn, st, yw):
    m = (np.abs(turn.steer) > st) & (np.abs(turn.yaw) > yw) & (np.sign(turn.steer) != np.sign(turn.yaw))
    b = c = 0
    for f in m:
        c = c + 1 if f else 0; b = max(b, c)
    return b
S = {r.window_id: run(r.turn, 30, 5) >= 5 for r in dev.itertuples()}
t = pd.read_pickle('r6/recut.pkl'); t['S'] = t.window_id.map(S)
def fig(x, col):
    s = x.groupby('date')[['samples','yaw2',col]].sum()
    return 100*np.sqrt(s[col]/s.samples).mean()/np.sqrt(s.yaw2/s.samples).mean()
def rmse(x, col):
    s = x.groupby('date')[['samples',col]].sum()
    return np.sqrt(s[col]/s.samples).mean()
def row(name, x):
    return dict(row=name, turns=len(x), fixes_pct=round(100*x.samples.sum()/t.samples.sum(),1), V1=round(fig(x,'sse'),1), formula=round(fig(x,'sse_formula'),1),
                gate=round(rmse(x,'sse')-rmse(x,'sse_formula'),2), share_sq=round(100*x.sse.sum()/t.sse.sum(),1))
rows = [row('all', t), row('S: gripping', t[~t.S])] + [row('S: '+k, t[(t.kind==k)&~t.S]) for k in merit.KINDS] + [row('S: slide', t[t.S])]
rows += [row('old flag: gripping', t[~t.slide]), row('old flag: slide', t[t.slide]), row('old flag only (not S)', t[t.slide & ~t.S])]
print(pd.DataFrame(rows).to_string(index=False))
c = t.groupby('circuit').agg(turns=('S','size'), slides=('S','sum')); c['pct'] = (100*c.slides/c.turns).round(1); print(c)
print('S by kind', t[t.S].kind.value_counts().to_dict(), '| yaw never reverses among S:', int((t.S & ~t.yawrev).sum()), '| remaining DC with yaw reversing: %d of %d' % (int((~t.S & (t.kind=='direction change') & t.yawrev).sum()), int((~t.S & (t.kind=='direction change')).sum())))
t.to_pickle('r6/recut_S.pkl')
