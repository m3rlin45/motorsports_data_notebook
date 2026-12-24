"""Exercise the actual vault workflow definitions with fixed API replies and clocks.

OpenTofu supplies YAML decoding. Only the simple step types used by these two
definitions are implemented. Google Workflows deployment and actual IAM,
scheduler, metric and notification behavior require the staging checks.
"""

import json
import re
import subprocess
import tempfile
import unittest
from datetime import datetime, timedelta, timezone
from pathlib import Path
from types import SimpleNamespace

MODULE = Path(__file__).resolve().parents[1]
NOW = datetime(2027, 1, 1, tzinfo=timezone.utc)
SOURCE = "projects/example-source/instances/main"
VAULT = "projects/example-vault/locations/asia-northeast2/backupVaults/main"
BUCKET = "example-vault-rehearsals"


class Refused(Exception):
    """The workflow raised an error."""


class Fields(dict):
    """Workflows permits attribute access to map fields."""

    def __getattr__(self, key):
        return self[key]


def fields(item):
    if isinstance(item, dict):
        return Fields({key: fields(val) for key, val in item.items()})
    if isinstance(item, list):
        return [fields(val) for val in item]
    return item


def lookup(obj, path):
    for key in [path] if isinstance(path, str) else path:
        obj = obj.get(key) if isinstance(obj, dict) else None
    return obj


def load(name):
    # A temporary empty root avoids reading any vault state or provider credentials.
    expression = f"jsonencode(yamldecode(file({json.dumps(str(MODULE / name))})))"
    with tempfile.TemporaryDirectory() as scratch:
        result = subprocess.run(
            ["tofu", "console", "-no-color"], input=expression + "\n",
            text=True, capture_output=True, check=True, cwd=scratch, timeout=30,
        )
    return json.loads(json.loads(result.stdout))["main"]["steps"]


def run(steps, body, url, query):
    environment = {"VAULT": VAULT, "SOURCE_INSTANCE": SOURCE, "REHEARSAL_BUCKET": BUCKET}
    names = {
        "sys": SimpleNamespace(now=NOW.timestamp, get_env=environment.__getitem__),
        "time": SimpleNamespace(parse=lambda value: datetime.fromisoformat(value).timestamp()),
        "map": SimpleNamespace(get=lookup),
        "list": SimpleNamespace(concat=lambda values, value: values + [value]),
        "text": SimpleNamespace(match_regex=lambda value, pattern: re.search(pattern, value) is not None),
        "default": lambda value, fallback: fallback if value is None else value,
        "len": len,
    }
    requests = []

    def value(expression):
        if isinstance(expression, str) and expression.startswith("${"):
            assert expression.endswith("}")
            # These expressions come from the checked-in definitions. No builtins
            # are exposed and the fixtures themselves are never evaluated.
            return eval(expression[2:-1], {"__builtins__": {}}, names)
        return expression

    def execute(step):
        if "call" in step:
            assert step["call"] == "http.get"
            args = step["args"]
            assert value(args["url"]) == url
            assert args["auth"] == {"type": "OAuth2"}
            assert args["query"] == query
            assert not requests, "Unexpected second external request"
            requests.append(url)
            names[step["result"]] = Fields(body=fields(body))
        elif "assign" in step:
            for assignment in step["assign"]:
                key, expression = next(iter(assignment.items()))
                names[key] = value(expression)
        elif "for" in step:
            loop = step["for"]
            for element in value(loop["in"]):
                names[loop["value"]] = element
                for nested in loop["steps"]:
                    execute(next(iter(nested.values())))
        elif "switch" in step:
            for branch in step["switch"]:
                if value(branch["condition"]):
                    return execute({key: val for key, val in branch.items() if key != "condition"})
        elif "raise" in step:
            raise Refused(value(step["raise"]))
        elif "return" in step:
            return value(step["return"])
        else:
            raise AssertionError(f"Unsupported workflow step: {step}")

    result = None
    for step in steps:
        result = execute(next(iter(step.values())))
    assert len(requests) == 1
    return result


def backup(hours=1, state="SUCCEEDED", config="ACTIVE", source=SOURCE):
    return {
        "dataSourceGcpResource": {"cloudSqlInstanceDatasourceProperties": {"name": source}},
        "configState": config,
        "backupConfigInfo": {
            "lastBackupState": state,
            # Different UTC offset exercises parsing of absolute times.
            "lastSuccessfulBackupConsistencyTime": (NOW - timedelta(hours=hours)).astimezone(
                timezone(timedelta(hours=9))
            ).isoformat(),
        },
    }


def report(days, passed=True):
    return {
        "name": "reports/quarter-" + ("ok" if passed else "failed") + ".json",
        "timeCreated": (NOW - timedelta(days=days)).isoformat(),
    }


class Workflows(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.backup = load("health.workflow.yaml")
        cls.rehearsal = load("rehearsal.workflow.yaml")

    def check_backup(self, body):
        return run(self.backup, body, f"https://backupdr.googleapis.com/v1/{VAULT}/dataSources", {"pageSize": 100})

    def check_rehearsal(self, body):
        return run(
            self.rehearsal, body, f"https://storage.googleapis.com/storage/v1/b/{BUCKET}/o",
            {"prefix": "reports/", "fields": "items(name,timeCreated),nextPageToken"},
        )

    def test_backup_uses_current_source_and_utc_age(self):
        result = self.check_backup({"dataSources": [backup(source="another"), backup(hours=20 - 1 / 3600)]})
        self.assertEqual(result, "Recent successful database backup")

    def test_backup_refuses_missing_ambiguous_or_incomplete_inventory(self):
        for body in (
            {}, {"dataSources": [backup(source="another")]},
            {"dataSources": [backup(config="INACTIVE")]},
            {"dataSources": [backup(), backup()]},
            {"dataSources": [backup()], "nextPageToken": "another-page"},
        ):
            with self.subTest(body=body), self.assertRaisesRegex(Refused, "exactly one"):
                self.check_backup(body)

    def test_backup_status_and_age(self):
        for state in ("FIRST_BACKUP_PENDING", "FAILED", "PERMISSION_DENIED"):
            with self.subTest(state=state), self.assertRaisesRegex(Refused, "did not succeed"):
                self.check_backup({"dataSources": [backup(state=state)]})
        for hours in (20, 21, -1):
            with self.subTest(hours=hours), self.assertRaisesRegex(Refused, "20 hours old"):
                self.check_backup({"dataSources": [backup(hours=hours)]})

    def test_rehearsal_uses_newest_marker_with_quarterly_window(self):
        for items in (
            [report(100), report(101, False)], [report(101, False), report(95)],
            [report(95), report(101, False)],
        ):
            with self.subTest(items=items):
                self.assertEqual(self.check_rehearsal({"items": items}), "Recent passing rehearsal report")

    def test_rehearsal_refuses_bad_recent_marker_or_incomplete_inventory(self):
        for body in (
            {}, {"items": [report(101), report(120)]}, {"items": [report(-1)]},
            {"items": [report(80), report(5, False)]},
            {"items": [report(5, False), report(5)]},
            {"items": [report(5)], "nextPageToken": "another-page"},
        ):
            with self.subTest(body=body), self.assertRaisesRegex(Refused, "latest restore rehearsal"):
                self.check_rehearsal(body)


if __name__ == "__main__":
    unittest.main()
