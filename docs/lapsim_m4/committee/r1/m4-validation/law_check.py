
# The steady-state steering law used in the memo against bicycle.simulate (constant speed, constant steering, flat). No data.
import numpy as np
from motorsports_data_notebook.tire_model.lapsim import bicycle as B
G = 9.80665; L = 2.57; K57 = 180 / np.pi
def law(x, g, u):
    ratio, _, mur, cr, muf, cf = x
    return ratio * K57 * (L * G * g / u**2 + muf / cf * np.arctanh(g / muf) - mur / cr * np.arctanh(g / mur))
for x in ([14.704, 0.098, 2.0, 45.0, 1.151, 36.346], [11.485, 0.113, 1.471, 33.937, 1.313, 18.626]):
    for u, g in [(20., 0.3), (30., 0.3), (30., 0.9), (40., 0.6)]:
        steer = law(x, g, u); t = np.arange(0, 12, 0.04)
        w = B.Turn(t, np.full_like(t, u), np.full_like(t, steer), np.full_like(t, np.degrees(g * G / u)), "Inferno 86 A", np.zeros_like(t), np.zeros_like(t))
        m = B.simulate(w, B.Tire(x[0], x[1], x[2], x[3], x[4], x[5]), "Inferno 86")
        r = np.degrees(m.state[-1, 2]); print(f"ratio {x[0]:.2f} u={u:.0f} g={g}: steer {steer:6.2f} deg  law yaw {np.degrees(g*G/u):7.4f}  ODE yaw {r:7.4f}  rel diff {r/np.degrees(g*G/u)-1:+.2e}  v/u {m.state[-1,1]/u:+.4f}")
