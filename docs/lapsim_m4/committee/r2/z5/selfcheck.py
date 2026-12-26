"""Z5: the inversion where the rear saturates first (steering not monotone in lateral g). No data."""
import numpy as np

from z5 import CR, G, K57, L, law_yaw

u0 = 27.0
one = np.ones(1)
for curve in (False, True):
    F = (lambda y: y / (1 - y**4) ** 0.25) if curve else np.arctanh
    for mf, cf, mr in ((1.3, 30.0, 1.0), (1.6, 20.0, 1.1), (1.3, 40.0, 1.2)):
        g = np.linspace(0.0, mr * 0.9995, 4000)
        steer = 15.0 * K57 * (L * G * g / u0**2 + mf / cf * F(g / mf) - mr / CR * F(g / mr))
        peak = int(np.argmax(steer))
        zero = np.zeros(len(g), dtype=np.int64)
        cap = np.zeros(len(g), dtype=np.bool_)
        back = law_yaw(steer, np.full_like(g, u0), zero, 15.0, one * mf, one * cf, one * mr, CR, curve, cap)
        truth = np.degrees(g * G / u0)
        rising = np.arange(len(g)) <= peak
        # past the peak the same steering is first reached on the rising branch: the expected answer is that lower solution
        # (only where the steering past the peak is still positive; where it has gone negative the rising-branch answer is a left turn)
        past = ~rising & (steer > 0)
        lower = np.degrees(np.interp(steer[past], steer[rising], g[rising]) * G / u0)
        beyond = np.array([steer[peak] * 1.05, steer[peak] * 2.0, -steer[peak] * 1.5])
        capb = np.zeros(3, dtype=np.bool_)
        at = law_yaw(beyond, np.full(3, u0), np.zeros(3, dtype=np.int64), 15.0, one * mf, one * cf, one * mr, CR, curve, capb)
        print(f"curve={curve} front {mf}/{cf} rear grip {mr}: peak at g={g[peak]:.4f} (limit {mr}); rising branch max error {np.max(np.abs(back - truth)[rising]):.1e} deg/s; "
              f"past the peak with positive steering ({int(past.sum())} points) max error against the lower solution {np.max(np.abs(back[past] - lower)) if past.any() else 0:.1e}; "
              f"past the peak with negative steering {int((~rising & (steer <= 0)).sum())} points, all predicted as left turns: {bool((back[~rising & (steer < 0)] < 0).all())}; capped among grid {int(cap.sum())}; "
              f"steering beyond the peak -> yaw {np.round(at, 3)} (peak yaw {truth[peak]:.3f}), capped {capb.tolist()}")
