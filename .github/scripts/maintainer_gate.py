"""Require TomSunSoya's approval of external PRs targeting main."""
import json
import os
import subprocess
from collections import defaultdict

OWNER = 91646071  # TomSunSoya
CONTEXT = "Maintainer approval"


def approved(reviews, sha):
    # GitHub lists reviews chronologically. Comments do not revoke a decision.
    for review in reversed(reviews):
        if (review.get("user") or {}).get("id") != OWNER:
            continue
        if review["state"] in ("COMMENTED", "PENDING"):
            continue
        return review["state"] == "APPROVED" and review.get("commit_id") == sha
    return False


def api(path, *args):
    result = subprocess.check_output(["gh", "api", path, *args], text=True, encoding="utf-8")
    return json.loads(result)


def pages(path):
    return [item for page in api(path, "--paginate", "--slurp") for item in page]


def verdict(repo, sha, pulls):
    # Statuses belong to a commit, so an owner PR cannot exempt a second
    # open PR that happens to point to the same commit.
    for pr in pulls:
        if (pr.get("user") or {}).get("id") == OWNER:
            continue
        number = pr["number"]
        reviews = pages(f"{repo}/pulls/{number}/reviews?per_page=100")
        if not approved(reviews, sha):
            return "pending", f"Waiting for TomSunSoya to approve #{number} at this commit", pr
    return "success", "Owner-authored or approved by TomSunSoya at this commit", pulls[0]


def publish(repo, sha, state, description, url):
    # GitHub limits writes per commit/context. Other PRs' events often
    # wake this job without changing this decision.
    statuses = pages(f"{repo}/commits/{sha}/statuses?per_page=100")
    latest = next((s for s in statuses if s["context"] == CONTEXT), None)
    if (latest and (latest.get("creator") or {}).get("login") == "github-actions[bot]"
            and latest["state"] == state and latest["description"] == description
            and latest["target_url"] == url):
        return
    api(f"{repo}/statuses/{sha}", "-f", f"state={state}", "-f", f"context={CONTEXT}",
        "-f", f"description={description}", "-f", f"target_url={url}")


def sync(repo):
    heads = defaultdict(list)
    for pr in pages(f"{repo}/pulls?state=open&base=main&per_page=100"):
        heads[pr["head"]["sha"]].append(pr)
    errors = []
    for sha, pulls in heads.items():
        try:
            state, description, pr = verdict(repo, sha, pulls)
        except (subprocess.CalledProcessError, ValueError, KeyError, TypeError):
            state, description, pr = "error", "Could not verify owner approval", pulls[0]
            errors.append(sha)
        print(sha, state, description, flush=True)
        try:
            publish(repo, sha, state, description, pr["html_url"])
        except (subprocess.CalledProcessError, ValueError, KeyError, TypeError):
            errors.append(sha)
    if errors:
        raise RuntimeError(f"Approval sync failed for {errors}")


if __name__ == "__main__":
    sync("repos/" + os.environ["GITHUB_REPOSITORY"])
