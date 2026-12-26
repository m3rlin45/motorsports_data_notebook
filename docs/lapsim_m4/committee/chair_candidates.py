"""Chair only: candidate definitions for chair_confirm.py. Each: train_df -> (xs, options, info)."""
import numpy as np

import harness as h
from motorsports_data_notebook.tire_model.lapsim import bicycle


def _x6(t):
    return np.array([t.ratio, t.delay, t.rear_grip, t.rear_stiffness, t.front_grip, t.front_stiffness])


def stable_published(train):
    """#1150 exactly (bicycle.fit with the stable starts): pipeline check against the known 1.450 / 2.080 / 2.937 / 5.616."""
    tires, losses = bicycle.fit(list(train.turn), h.CAR, "stable")
    return {p: _x6(t) for p, t in tires.items()}, h.SHIPPED, dict(best=losses[0], third=losses[2], agree=bool(losses[2] <= 1.01 * losses[0]))
