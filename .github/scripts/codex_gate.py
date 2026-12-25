"""Translate the connector's review summary for this PR head into a commit status."""
from datetime import datetime
import json
import os
import re
import subprocess

APP_ID = 1144995
BOT_ID = 199175422
CONTEXT = "Codex review"
MARKER = "<!-- codex-pull-request-review-summary -->"
RECEIPT = re.compile(
    r"\A<!-- codex-review-receipt:v1 -->\n\n"
    r"Codex Review: Didn't find any major issues\.[^\n]*\n\n"
    r"\*\*Reviewed commit:\*\* `([0-9a-f]{10}|[0-9a-f]{40})`(?:\n|\Z)"
)


def official(comment):
    return ((comment.get("user") or {}).get("id") == BOT_ID and
            (comment.get("performed_via_github_app") or {}).get("id") == APP_ID)


def timestamp(value):
    return datetime.strptime(value, "%Y-%m-%dT%H:%M:%SZ")


def clean_receipt(comments, sha, repo, number):
    # Clean reviews are issue comments. Findings are submitted as PR reviews.
    # Compare the two histories so resolving a newer review cannot revive an old pass.
    receipts = []
    for item in comments:
        match = RECEIPT.match((item.get("body") or "").replace("\r\n", "\n"))
        if match and sha.startswith(match[1]) and item["created_at"] == item["updated_at"]:
            receipts.append((timestamp(item["created_at"]), match[1]))
    if not receipts:
        return False

    received, ref = max(receipts)
    if ref != sha and api(f"repos/{repo}/commits/{ref}")["sha"] != sha:
        return False
    pages = api(f"repos/{repo}/pulls/{number}/reviews?per_page=100", "--paginate", "--slurp")
    for page in pages:
        for review in page:
            if (review.get("user") or {}).get("id") != BOT_ID or review["commit_id"] != sha:
                continue
            submitted = review.get("submitted_at")
            if not submitted or timestamp(submitted) >= received:
                return False
    return True


def verdict(comments, sha, *, repo=None, number=None):
    trusted = [item for item in comments if official(item)]
    summaries = [item for item in trusted if (item.get("body") or "").startswith(MARKER)]
    if len(summaries) != 1:
        return "pending", "Waiting for a unique Codex review summary"

    body = summaries[0]["body"]
    match = re.search(r"^<!-- codex-review-state:v1 (.+?) -->\s*$", body, re.MULTILINE)
    try:
        review = json.loads(match[1])["code_review"] if match else {}
        if review["commit_sha"] != sha or review["status"] != "completed":
            return "pending", "Waiting for Codex to finish reviewing this commit"
        if review["has_unresolved_findings"] is not False:
            return "failure", "Codex has not confirmed that all findings are resolved"
        if review["has_any_findings"] is False:
            return "success", "Codex completed this commit with no findings"
        if review["has_any_findings"] is not True:
            return "pending", "Waiting for a verified Codex findings result"
        if repo and number and clean_receipt(trusted, sha, repo, number):
            return "success", "Codex findings resolved and clean review receipt verified for this commit"
        return "failure", "Resolved findings require a clean Codex review receipt for this commit"
    except subprocess.CalledProcessError:
        return "pending", "Could not verify the Codex receipt or review history"
    except (ValueError, KeyError, TypeError):
        return "pending", "Unrecognized Codex summary; a verified result is required"


def api(path, *args):
    raw = subprocess.check_output(["gh", "api", path, *args], text=True, encoding="utf-8")
    return json.loads(raw)


def main():
    repo = os.environ["GITHUB_REPOSITORY"]
    number = int(os.environ["PR_NUMBER"])
    pr = api(f"repos/{repo}/pulls/{number}")
    if pr["state"] != "open" or pr["base"]["ref"] != "main":
        return

    sha = pr["head"]["sha"]
    pages = api(f"repos/{repo}/issues/{number}/comments?per_page=100", "--paginate", "--slurp")
    state, description = verdict([item for page in pages for item in page], sha, repo=repo, number=number)
    api(f"repos/{repo}/statuses/{sha}", "-f", f"state={state}", "-f", f"context={CONTEXT}",
        "-f", f"description={description}", "-f", "target_url=" + pr["html_url"])
    print(f"{sha} {state}: {description}")


if __name__ == "__main__":
    main()
