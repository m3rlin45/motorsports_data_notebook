
import pandas as pd, numpy as np
pd.set_option('display.width', 250); pd.set_option('display.max_columns', 40)
D = '/home/dev/worktrees/motorsports_data_notebook/m4-base/docs/lapsim_m4/'
c = pd.read_csv(D + 'M4-calibration.csv')
c = c[c.car == 'Inferno 86']
u = c[c.reason.astype(str).str.startswith('used')]
print(u.groupby('period')[['scale','extra','tau','balance','slope','delay','zero']].agg(['median','std','count']).T)
print(u.groupby(['period','layout'])[['scale','extra','tau','balance','slope']].median())
print('implied ratio = scale/(57.2958*2.57):'); print((u.groupby('period').scale.median()/(57.2958*2.57)))
b = pd.read_csv(D + 'M4-balanced.csv')
print(b.columns.tolist())
sel = b.sort_values('training_loss').groupby(['arm','fold']).head(1).sort_values(['arm','fold'])
print(sel[['arm','fold','start','training_loss','pooled','group','fcalls','status','x0','x1','x2','x3','x4','x5','x6','x7','x8','x9']].round(3).to_string())
for name in ['M4-refit.csv','M4-curve.csv']:
    r = pd.read_csv(D + name)
    s = r[r.selected]
    print(name); print(s.filter(regex='fold|rmse|fitted|^x').round(3).to_string())
f = pd.read_csv(D + 'M4-fits.csv')
print(f.round(3).to_string())
t = pd.read_csv(D + 'M4-turn-diagnostics.csv')
print(t.groupby(['circuit','kind']).size().unstack())
print(t.groupby('circuit')[['published_extreme_5ms','refit_extreme_5ms','braking']].agg(['sum','mean']))
print(t.groupby(['period','kind'])[['duration_s']].agg(['median','count']).unstack())
