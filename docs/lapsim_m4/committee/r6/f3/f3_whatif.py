import pickle, sys, numpy as np, pandas as pd
from pathlib import Path
CM = Path("/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee")
sys.path.insert(0, str(CM / "data"))
import merit
w = merit.windows()[['window_id','date','samples','yaw2','circuit']]
c = pd.read_pickle(CM/'r6'/'f3'/'classes.pkl').reset_index()[['window_id','kind','S','D','D1']]
def fig(x, col):
    s = x.groupby('date')[['samples','yaw2',col]].sum()
    return 100*np.sqrt(s[col]/s.samples).mean()/np.sqrt(s.yaw2/s.samples).mean()
f3 = pd.concat([pickle.load(open(CM/'r6'/'f3'/'eval'/f'F3_r{k}_814.pkl','rb'))['check'][['window_id','sse','sse_formula']] for k in (1,2,3)])
t = w.merge(c, on='window_id').merge(f3, on='window_id'); g = t[~t.S]
mo = (g.kind=='direction change') & ~g.D
x = g[~mo]
print('D1 refit, seed 814: without slides %.2f; also without the %d moved-out turns %.2f (formula %.2f); turns left %d (%.1f%% of all 7,668)' % (fig(g,'sse'), mo.sum(), fig(x,'sse'), fig(x,'sse_formula'), len(x), 100*len(x)/7668))
for k in merit.KINDS: print('  %s %d %.2f' % (k, (x.D1==k).sum(), fig(x[x.D1==k],'sse')))
print('moved-out by D1 class', g[mo].D1.value_counts().to_dict(), 'by circuit', g[mo].circuit.value_counts().to_dict())
