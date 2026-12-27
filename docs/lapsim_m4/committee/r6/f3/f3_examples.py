"""Random examples of turns whose class changes under rule D (measured signals only). Seed 814, no selection by error."""
import sys, numpy as np, pandas as pd
from pathlib import Path
import matplotlib; matplotlib.use('Agg')
import matplotlib.pyplot as plt
CM = Path("/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee")
sys.path.insert(0, str(CM / "data"))
import merit, harness as h
dev = h.dev().set_index('window_id'); ex = merit.extra()
c = pd.read_pickle(CM/'r6'/'f3'/'classes.pkl')
g = c[~c.S]
groups = {'out': g[(g.kind=='direction change') & ~g.D], 'in': g[(g.kind!='direction change') & g.D], 'stay': g[(g.kind=='direction change') & g.D]}
def runs(m):
    out, a = [], None
    for i, f in enumerate(m):
        if f and a is None: a = i
        if not f and a is not None: out.append((a, i-1)); a = None
    if a is not None: out.append((a, len(m)-1))
    return out
def longest(m): return max([b-a+1 for a, b in runs(m)] or [0]) * 0.04
# statistics of the minority direction
rows = []
for name, grp in groups.items():
    for wid in grp.index:
        t = dev.loc[wid].turn; y, s = t.yaw, t.steer
        main = 1 if (y > 5).sum() >= (y < -5).sum() else -1
        rows.append(dict(group=name, dur=t.t[-1]-t.t[0], minor_yaw_peak=float(np.max(-main*y)), minor_yaw_s=float(((-main*y) > 5).sum()*0.04), minor_yaw_run=longest((-main*y) > 5),
                         minor_steer_peak=float(np.max(-main*s)), major_yaw_peak=float(np.max(main*y)), speed=float(np.mean(t.speed))*3.6))
st = pd.DataFrame(rows)
pd.set_option('display.width', 220)
print(st.groupby('group').agg(n=('dur','size'), dur=('dur','median'), minor_yaw_peak=('minor_yaw_peak','median'), minor_yaw_run=('minor_yaw_run','median'), minor_steer_peak=('minor_steer_peak','median'), major_yaw_peak=('major_yaw_peak','median'), speed=('speed','median')).round(1).to_string())
mi = st[st.group=='in']
print('moved in: minority yaw peak under 10 deg/s: %d; 10 to 20: %d; over 20: %d' % ((mi.minor_yaw_peak<10).sum(), ((mi.minor_yaw_peak>=10)&(mi.minor_yaw_peak<20)).sum(), (mi.minor_yaw_peak>=20).sum()))
print('moved in: minority steering peak under 10 deg: %d; 10 to 20: %d; 20 to 30: %d; over 30: %d' % ((mi.minor_steer_peak<10).sum(), ((mi.minor_steer_peak>=10)&(mi.minor_steer_peak<20)).sum(), ((mi.minor_steer_peak>=20)&(mi.minor_steer_peak<30)).sum(), (mi.minor_steer_peak>=30).sum()))
print('moved in: minority run 0.2-0.5 s: %d; 0.5-1 s: %d; over 1 s: %d' % ((mi.minor_yaw_run<0.5).sum(), ((mi.minor_yaw_run>=0.5)&(mi.minor_yaw_run<1)).sum(), (mi.minor_yaw_run>=1).sum()))
print('moved in by old class:', groups['in'].kind.value_counts().to_dict(), 'by circuit', groups['in'].circuit.value_counts().to_dict())
BLUE, ORANGE, INK, SEC, GRID = '#257de0', '#f47230', '#191919', '#666666', '#e6e6e6'
plt.rcParams.update({'font.size': 9, 'axes.edgecolor': SEC, 'axes.labelcolor': SEC, 'xtick.color': SEC, 'ytick.color': SEC, 'text.color': INK, 'axes.spines.top': False, 'axes.spines.right': False})
rng = np.random.default_rng(814)
titles = {'out': 'Leave "direction change": the wheel passed 30 deg both ways, the car never reversed (8 random of %d)',
          'in': 'Become "direction change": the car reversed, the wheel never passed 30 deg both ways (8 random of %d)',
          'stay': 'Stay "direction change" under both rules (4 random of %d)'}
for name, n in (('out', 8), ('in', 8), ('stay', 4)):
    grp = groups[name]; pick = sorted(rng.choice(len(grp), n, replace=False))
    fig, axes = plt.subplots(n, 3, figsize=(13, 2.1*n + 0.8), gridspec_kw=dict(width_ratios=[3, 3, 1.4]), squeeze=False)
    for row, i in enumerate(pick):
        wid = grp.index[i]; r = dev.loc[wid]; t = r.turn; tt = t.t - t.t[0]; e = ex.loc[wid]
        a, b, p = axes[row]
        a.plot(tt, t.steer, color=BLUE, lw=2); a.axhline(0, color=SEC, lw=0.6)
        for v in (30, -30): a.axhline(v, color=SEC, lw=0.8, ls=(0, (4, 3)))
        b.plot(tt, t.yaw, color=ORANGE, lw=2); b.axhline(0, color=SEC, lw=0.6)
        for v in (5, -5): b.axhline(v, color=SEC, lw=0.8, ls=(0, (4, 3)))
        main = 1 if (t.yaw > 5).sum() >= (t.yaw < -5).sum() else -1
        for lo, hi in runs((-main*t.yaw) > 5): b.axvspan(tt[lo]-0.02, tt[hi]+0.02, color='#efefef', zorder=0)
        for lo, hi in runs((-main*t.steer) > 30): a.axvspan(tt[lo]-0.02, tt[hi]+0.02, color='#efefef', zorder=0)
        a.set_ylabel('steering, deg'); b.set_ylabel('yaw rate, deg/s')
        a.set_title('%s  %s  %.0f km/h  today: %s -> yaw rule: %s' % (grp.circuit[wid], str(r.date)[:10], np.mean(t.speed)*3.6, grp.kind[wid], grp.D1[wid]), loc='left', fontsize=9, color=INK)
        for ax in (a, b): ax.grid(axis='y', color=GRID, lw=0.6); ax.set_axisbelow(True)
        if row == n-1: a.set_xlabel('time in the turn, s'); b.set_xlabel('time in the turn, s')
        x, y = np.asarray(e.x, float), np.asarray(e.y, float)
        p.plot(x, y, color=SEC, lw=2); p.plot(x[0], y[0], 'o', color=INK, ms=6); p.set_aspect('equal', adjustable='datalim'); p.set_xticks([]); p.set_yticks([])
        for sp in p.spines.values(): sp.set_visible(False)
        if row == 0: p.set_title('path (dot = start)', fontsize=9, color=SEC)
    fig.suptitle(titles[name] % len(grp) + '\nDashed lines: the 30 deg and 5 deg/s thresholds. Grey bands: time spent beyond them on the minority side.', x=0.01, ha='left', fontsize=11)
    fig.tight_layout(rect=(0, 0, 1, 0.98 - 0.25/n)); fig.savefig(CM/'r6'/'f3'/f'examples_{name}.png', dpi=110, facecolor='white'); plt.close(fig)
    print(name, 'picked', [grp.index[i] for i in pick][:3], '...')
