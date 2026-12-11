import json
import unittest

from codex_gate import APP_ID, BOT_ID, MARKER, verdict


def summary(sha="head", status="completed", findings=False, unresolved=False):
    data = {"code_review": {"commit_sha": sha, "status": status,
                            "has_any_findings": findings, "has_unresolved_findings": unresolved}}
    return {"user": {"id": BOT_ID}, "performed_via_github_app": {"id": APP_ID},
            "body": f"{MARKER}\n<!-- codex-review-state:v1 {json.dumps(data)} -->"}


class GateTests(unittest.TestCase):
    def test_clean_current_review_passes(self):
        self.assertEqual(verdict([summary()], "head")[0], "success")

    def test_every_other_result_blocks(self):
        for comments in ([], [summary(), summary()], [summary(sha="old")],
                         [summary(status="running")], [summary(findings=True)],
                         [summary(unresolved=True)], [summary(findings=None)],
                         [dict(summary(), body=MARKER)], [dict(summary(), user={"id": 1})],
                         [dict(summary(), performed_via_github_app=None)]):
            with self.subTest(comments=comments):
                self.assertNotEqual(verdict(comments, "head")[0], "success")
