import pytest

from refundsapi.config import MissingSetting, load


def test_loads_required_settings():
    assert load({"PAYMENTS_URL": "http://pay.test", "REFUND_LIMIT": "500"})["REFUND_LIMIT"] == "500"


def test_missing_setting_is_named():
    with pytest.raises(MissingSetting, match="PAYMENTS_URL"):
        load({"REFUND_LIMIT": "500"})
