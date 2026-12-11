"""Translate the connector's review summary for this PR head into a commit status."""
import json
import os
import re
import subprocess

APP_ID = 1144995
BOT_ID = 199175422
CONTEXT = "Codex review"
MARKER = "<!-- codex-pull-request-review-summary -->"


def verdict(comments, sha):
    summaries = [
        item for item in comments
        if item.get("user", {}).get("id") == BOT_ID
        and (item.get("performed_via_github_app") or {}).get("id") == APP_ID
        and item.get("body", "").startswith(MARKER)
    ]
    if len(summaries) != 1:
        return "pending", "Waiting for a unique Codex review summary"

    body = summaries[0]["body"]
    match = re.search(r"^<!-- codex-review-state:v1 (.+?) -->\s*$", body, re.MULTILINE)
    try:
        review = json.loads(match[1])["code_review"] if match else {}
        if review["commit_sha"] != sha or review["status"] != "completed":
            return "pending", "Waiting for Codex to finish reviewing this commit"
        if review["has_any_findings"] is False and review["has_unresolved_findings"] is False:
            return "success", "Codex completed this commit with no findings"
        return "failure", "Codex has not returned a clean review for this commit"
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
    state, description = verdict([item for page in pages for item in page], sha)
    api(f"repos/{repo}/statuses/{sha}", "-f", f"state={state}", "-f", f"context={CONTEXT}",
        "-f", f"description={description}", "-f", "target_url=" + pr["html_url"])
    print(f"{sha} {state}: {description}")


if __name__ == "__main__":
    main()
