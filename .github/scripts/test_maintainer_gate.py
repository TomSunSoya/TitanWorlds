import unittest
from unittest.mock import patch

import maintainer_gate as gate


def review(state="APPROVED", sha="head", user=gate.OWNER):
    return {"user": {"id": user}, "state": state, "commit_id": sha}


def pull(number, user, sha="head"):
    return {"number": number, "user": {"id": user}, "head": {"sha": sha},
            "html_url": f"https://github.com/example/repo/pull/{number}"}


class MaintainerTests(unittest.TestCase):
    def test_requires_latest_owner_decision_for_head(self):
        for history in ([], [review(user=42)], [review(sha="old")], [review("COMMENTED")],
                        [review(), review("DISMISSED")], [review(), review("CHANGES_REQUESTED")],
                        [review(), review(sha="other")], [dict(review(), user=None)]):
            with self.subTest(history=history):
                self.assertFalse(gate.approved(history, "head"))
        self.assertTrue(gate.approved([review("CHANGES_REQUESTED"), review(),
                                       review("COMMENTED"), review(user=42)], "head"))

    @patch("maintainer_gate.api")
    def test_owner_author_is_exempt_external_pr_waits_even_on_shared_sha(self, api):
        owner = pull(1, gate.OWNER)
        guest = pull(2, 42)
        self.assertEqual(gate.verdict("repo", "head", [owner])[0], "success")
        api.assert_not_called()
        api.return_value = [[]]
        self.assertEqual(gate.verdict("repo", "head", [owner, guest]), (
            "pending", "Waiting for TomSunSoya to approve #2 at this commit", guest))
        api.assert_called_once_with("repo/pulls/2/reviews?per_page=100", "--paginate", "--slurp")

    @patch("maintainer_gate.api")
    def test_all_pages_and_exact_status_target(self, api):
        api.side_effect = [[[pull(2, 42)]], [[review(sha="old")], [review()]], [[]], {}]
        gate.sync("repo")
        args = api.call_args.args
        self.assertEqual(args[0], "repo/statuses/head")
        self.assertIn("state=success", args)
        self.assertIn("context=Maintainer approval", args)

    @patch("maintainer_gate.api")
    def test_dismissal_replaces_success_and_unchanged_status_is_skipped(self, api):
        guest = pull(2, 42)
        status = {"creator": {"login": "github-actions[bot]"}, "context": gate.CONTEXT,
                  "state": "success", "description": "", "target_url": guest["html_url"]}
        api.side_effect = [[[guest]], [[review("DISMISSED")]], [[status]], {}]
        gate.sync("repo")
        self.assertIn("state=pending", api.call_args.args)
        api.side_effect = [[[status]]]
        gate.publish("repo", "head", "success", "", guest["html_url"])
        self.assertEqual(api.call_count, 5)

    @patch("maintainer_gate.api")
    def test_failed_review_lookup_reports_error_and_continues(self, api):
        api.side_effect = [[[pull(2, 42)], [pull(3, gate.OWNER, "next")]],
                           ValueError(), [[]], {}, [[]], {}]
        with self.assertRaises(RuntimeError):
            gate.sync("repo")
        self.assertIn("state=error", api.call_args_list[3].args)
        self.assertIn("state=success", api.call_args.args)
