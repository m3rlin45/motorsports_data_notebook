"""Stable, session-date based holdout assignments."""

import hashlib

import numpy as np
import pandas as pd


def hash_fold(dates, k: int = 10, seed: int = 0) -> np.ndarray:
    if k <= 0:
        raise ValueError("k must be positive")

    def fold(day):
        key = f"{seed}:{pd.Timestamp(day).date().isoformat()}".encode("ascii")
        return int.from_bytes(hashlib.sha256(key).digest(), "big") % k

    return np.fromiter(map(fold, dates), dtype=np.int64)
