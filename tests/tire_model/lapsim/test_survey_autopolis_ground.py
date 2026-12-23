import numpy as np
import pytest

from motorsports_data_notebook.tire_model.lapsim import survey as sv
from motorsports_data_notebook.tire_model.lapsim import survey_autopolis_ground as ground


def test_crossing_ignores_lower_road_and_void_but_keeps_raw_sections():
    # Synthetic level deck over the first access road. Its ground sections
    # include the lower road's opposite camber and a gap under the deck.
    s = np.arange(101.0)
    lower = abs(s - 50) < 10
    c = {
        "s_m": s,
        "x_m": -2243 + s - 50,
        "y_m": np.full_like(s, 3673),
        "z_section_m": np.where(lower, 791.0, 797.0),
        "cross_slope": np.where(lower, 0.02, -0.01),
    }
    c["z_section_m"][50] = c["cross_slope"][50] = np.nan
    survey = sv.Survey(c, len(s), None, {"line": {}})  # type: ignore[arg-type]
    ground.fit_track_profile(survey)

    np.testing.assert_allclose(c["z_m"], 797, atol=0.002, rtol=0)
    np.testing.assert_allclose(np.tan(c["bank_rad"]), -0.01, atol=0.0001)
    assert np.all(c["height_interpolated"][lower])
    assert not c["height_interpolated"][0]
    assert c["z_section_m"][45] == 791 and np.isnan(c["z_section_m"][50])

    c["z_section_m"][0] = np.nan
    with pytest.raises(ValueError, match="outside the four crossings"):
        ground.fit_track_profile(survey)
