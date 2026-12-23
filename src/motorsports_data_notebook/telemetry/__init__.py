"""Shared motorsport telemetry reader."""

from .corrections import DEFAULT, RAW, SIM, FIXES, CorrectionContext, Corrections
from .folds import hash_fold
from .reader import Settings, Telemetry
