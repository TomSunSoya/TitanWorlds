import json
import unittest
from subprocess import CalledProcessError
from unittest.mock import patch

from codex_gate import APP_ID, BOT_ID, MARKER, main, verdict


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


HEAD = "0123456789" * 4
OLD = "f" * 40
AT = "2026-12-25T08:44:03Z"


def receipt(ref=HEAD[:10], when=AT):
    return {"user": {"id": BOT_ID}, "performed_via_github_app": {"id": APP_ID},
            "created_at": when, "updated_at": when,
            "body": "<!-- codex-review-receipt:v1 -->\n\n"
                    "Codex Review: Didn't find any major issues. Keep it up!\n\n"
                    f"**Reviewed commit:** `{ref}`\n\n<details>...</details>"}


def review(when=AT, commit=HEAD, user=BOT_ID):
    return {"user": {"id": user}, "commit_id": commit, "submitted_at": when}


@patch("codex_gate.api")
class ReceiptTests(unittest.TestCase):
    def check(self, *comments):
        return verdict(comments, HEAD, repo="example/repo", number=17)[0]

    def test_resolved_history_accepts_official_receipt_and_checks_all_pages(self, api):
        api.side_effect = [{"sha": HEAD}, [[review(commit=OLD)], [review(user=42)]]]
        result = self.check(summary(HEAD, findings=True), receipt(OLD[:10]), receipt())
        self.assertEqual(result, "success")
        self.assertEqual(api.call_args_list[0].args, ("repos/example/repo/commits/0123456789",))
        api.assert_called_with("repos/example/repo/pulls/17/reviews?per_page=100", "--paginate", "--slurp")

    def test_untrusted_stale_or_unrelated_receipts_do_not_pass(self, api):
        good = receipt()
        for item in (receipt(OLD), receipt(HEAD[:7]), dict(good, user=None),
                     dict(good, user={"id": 42}), dict(good, performed_via_github_app={"id": 1}),
                     dict(good, updated_at="2026-12-25T08:44:05Z"),
                     dict(good, body=good["body"].replace("Codex Review:", "Codex Security Review:")),
                     dict(good, body=good["body"].replace("Didn't find", "Found")),
                     dict(good, body="quoted text\n" + good["body"])):
            with self.subTest(item=item):
                self.assertNotEqual(self.check(summary(HEAD, findings=True), item), "success")
        self.assertNotEqual(self.check(summary(HEAD, findings=True)), "success")
        api.assert_not_called()

    def test_receipt_never_overrides_summary_requirements(self, api):
        for item in (summary(OLD, findings=True), summary(HEAD, status="running", findings=True),
                     summary(HEAD, findings=True, unresolved=True), summary(HEAD, findings=None),
                     summary(HEAD, findings=True, unresolved=None), summary(HEAD, findings=1),
                     summary(HEAD, findings=True, unresolved=0)):
            with self.subTest(item=item):
                self.assertNotEqual(self.check(item, receipt()), "success")
        self.assertEqual(self.check(summary(HEAD), receipt()), "success")
        api.assert_not_called()

    def test_manual_resolution_cannot_reuse_a_pass_before_a_new_review(self, api):
        missing = review()
        del missing["submitted_at"]
        for item in (review(AT), review("2026-12-25T08:44:04Z"), review(None), missing):
            api.return_value = [[], [item]]
            self.assertEqual(self.check(summary(HEAD, findings=True), receipt(HEAD)), "failure")
        api.return_value = [[review()]]
        later = receipt(HEAD, "2026-12-25T08:45:00Z")
        self.assertEqual(self.check(summary(HEAD, findings=True), later, receipt(HEAD)), "success")

    def test_wrong_commit_or_lookup_error_blocks(self, api):
        api.side_effect = [{"sha": HEAD[:10] + "b" * 30}, CalledProcessError(1, "gh"),
                           {"sha": HEAD}, CalledProcessError(1, "gh")]
        for _ in range(3):
            self.assertNotEqual(self.check(summary(HEAD, findings=True), receipt()), "success")

    @patch.dict("os.environ", GITHUB_REPOSITORY="example/repo", PR_NUMBER="17")
    def test_sync_reads_paginated_comments_and_posts_only_to_the_head(self, api):
        pull = {"state": "open", "base": {"ref": "main"}, "head": {"sha": HEAD},
                "html_url": "https://github.com/example/repo/pull/17"}
        api.side_effect = [pull, [[summary(HEAD, findings=True)], [receipt()]],
                           {"sha": HEAD}, [[review(commit=OLD)]], {}]
        main()
        self.assertEqual(api.call_args.args[0], f"repos/example/repo/statuses/{HEAD}")
        self.assertIn("state=success", api.call_args.args)
        self.assertIn("context=Codex review", api.call_args.args)
