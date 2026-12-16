"""Trusted-base gate for explicit, current head/base specification diff review."""

import json
import os
from pathlib import Path
import re
import sys
from urllib.error import URLError
from urllib.parse import quote
from urllib.request import Request, urlopen


CONTEXT = "Specification diff review"
PROTECTED_PREFIXES = ("formal/", "src/", "tests/", ".github/", "docs/")
PROTECTED_FILES = {
    "package.json", "package-lock.json", "playwright.config.js",
    "Directory.Build.props", "Directory.Build.targets",
}
COMMAND = re.compile(
    r"/spec-review(?P<revoke>-revoke)? (?P<sha>[0-9a-f]{40}|[0-9a-f]{64}) "
    r"(?P<base_sha>[0-9a-f]{40}|[0-9a-f]{64}) (?P<base_ref>\S+)"
)


class ReviewRequired(ValueError):
    pass


def protected_changes(files):
    return sorted({
        path
        for item in files
        for path in (item["filename"], item.get("previous_filename", item["filename"]))
        if path.startswith(PROTECTED_PREFIXES) or path in PROTECTED_FILES
    })


def attesting_reviewers(comments, sha, base_sha, base_ref, author, *, self_review_owner=None):
    decisions = {}
    for comment in sorted(comments, key=lambda item: (item["updated_at"], item["id"])):
        user = comment["user"]
        if user["type"] != "User":
            continue
        if user["login"].casefold() == author.casefold() and (
            self_review_owner is None or author.casefold() != self_review_owner.casefold()
        ):
            continue
        command = COMMAND.fullmatch(comment["body"].strip())
        if command and (command["sha"], command["base_sha"], command["base_ref"]) == (sha, base_sha, base_ref):
            decisions[user["login"]] = command["revoke"] is None
    return sorted(login for login, approved in decisions.items() if approved)


class GitHub:
    def __init__(self):
        self.api = os.environ.get("GITHUB_API_URL", "https://api.github.com").rstrip("/")
        self.repository = os.environ["GITHUB_REPOSITORY"]

    def request(self, path, body=None):
        request = Request(
            f"{self.api}/repos/{self.repository}/{path}",
            data=None if body is None else json.dumps(body).encode("utf-8"),
            headers={
                "Authorization": f"Bearer {os.environ['GH_TOKEN']}",
                "Accept": "application/vnd.github+json",
                "X-GitHub-Api-Version": "2022-11-28",
                "Content-Type": "application/json",
            },
        )
        with urlopen(request, timeout=30) as response:
            return json.load(response)

    def pages(self, path):
        result = []
        separator = "&" if "?" in path else "?"
        for page in range(1, 101):
            batch = self.request(f"{path}{separator}per_page=100&page={page}")
            result.extend(batch)
            if len(batch) < 100:
                return result
        raise RuntimeError(f"Pagination limit reached for {path}")

    def status(self, sha, state, description):
        server = os.environ["GITHUB_SERVER_URL"]
        run = os.environ["GITHUB_RUN_ID"]
        self.request(f"statuses/{sha}", {
            "state": state, "context": CONTEXT, "description": description,
            "target_url": f"{server}/{self.repository}/actions/runs/{run}",
        })


def evaluate(github, pr, files, comments, *, allow_owner_self_review=False):
    changes = protected_changes(files)
    if not changes:
        return "No protected specification or implementation changes.", changes
    if pr["draft"]:
        raise ReviewRequired("Protected changes need a ready PR and explicit specification diff review.")
    owner = github.repository.split("/")[0] if allow_owner_self_review else None
    reviewers = attesting_reviewers(
        comments, pr["head"]["sha"], pr["base"]["sha"], pr["base"]["ref"], pr["user"]["login"],
        self_review_owner=owner,
    )
    for login in reviewers:
        permission = github.request(f"collaborators/{quote(login, safe='')}/permission")["permission"]
        if permission in {"write", "maintain", "admin"}:
            if login.casefold() == pr["user"]["login"].casefold():
                return f"Solo-demo owner self-review by {login}; independent review not performed.", changes
            return f"Current head/base specification diff attested by {login}.", changes
    reviewer = (
        "Write/maintain/admin reviewer (repository owner self-review allowed in solo-demo mode)"
        if allow_owner_self_review else "Independent write/maintain/admin reviewer"
    )
    raise ReviewRequired(
        f"{reviewer} must comment: "
        "/spec-review <current full head SHA> <current full base SHA> <current base branch>"
    )


def open_prs(github):
    return [
        pr for pr in github.pages("pulls?state=open")
        if pr["state"] == "open" and pr["base"]["repo"]["full_name"] == github.repository
    ]


def review_identity(pr):
    return (
        pr["number"], pr["head"]["sha"], pr["base"]["sha"], pr["base"]["ref"],
        pr["draft"], pr["user"]["login"],
    )


def evaluate_head(github, sha, prs, *, allow_owner_self_review=False):
    try:
        messages = []
        identities = []
        rejections = []
        for listed in prs:
            number = listed["number"]
            pr = github.request(f"pulls/{number}")
            if pr["state"] != "open" or review_identity(pr) != review_identity(listed):
                raise ValueError("Open PR head, base, or review state changed; rerun the gate.")
            if pr["changed_files"] > 3000:
                raise ValueError("GitHub file-list limit exceeded; split the PR before specification review.")
            files = github.pages(f"pulls/{number}/files")
            if len(files) != pr["changed_files"]:
                raise ValueError("PR file list is incomplete or changed during review; rerun the gate.")
            comments = github.pages(f"issues/{number}/comments")
            try:
                message, changes = evaluate(
                    github, pr, files, comments, allow_owner_self_review=allow_owner_self_review,
                )
                messages.append(f"PR #{number}: {message} Protected changed files: {len(changes)}.")
            except ReviewRequired as error:
                rejections.append(f"PR #{number}: {error}")
            identities.append(review_identity(pr))
        latest = [review_identity(pr) for pr in open_prs(github) if pr["head"]["sha"] == sha]
        if sorted(latest) != sorted(identities):
            raise ValueError("Open PR set, head, base, or review state changed during review; rerun the gate.")
        if rejections:
            raise ReviewRequired("\n".join(rejections))
        github.status(sha, "success", f"All {len(prs)} open PR(s) sharing this head meet specification review.")
        message = "\n\n".join(messages)
        summary = os.environ.get("GITHUB_STEP_SUMMARY")
        if summary:
            with Path(summary).open("a", encoding="utf-8") as output:
                output.write(f"## {CONTEXT}\n\n{message}\n")
        print(message)
    except (ValueError, RuntimeError, URLError, TimeoutError) as error:
        print(str(error), file=sys.stderr)
        github.status(sha, "failure", "Specification diff review missing, revoked, or could not be verified.")
        raise


def main():
    event = json.loads(Path(os.environ["GITHUB_EVENT_PATH"]).read_text(encoding="utf-8"))
    if os.environ["GITHUB_EVENT_NAME"] == "issue_comment" and "pull_request" not in event["issue"]:
        return
    github = GitHub()
    allow_owner_self_review = os.environ.get("SPEC_REVIEW_ALLOW_OWNER_SELF_REVIEW") == "true"
    prs = open_prs(github)
    heads = sorted({pr["head"]["sha"] for pr in prs})
    event_name = os.environ["GITHUB_EVENT_NAME"]
    event_number = (
        event["issue"]["number"] if event_name == "issue_comment"
        else event.get("number") if event_name == "pull_request_target"
        else None
    )
    event_heads = {pr["head"]["sha"] for pr in prs if pr["number"] == event_number}
    if event_name == "pull_request_target" and "pull_request" in event:
        event_heads.add(event["pull_request"]["head"]["sha"])
    if event_name == "issue_comment" and not event_heads:
        event_heads.add(github.request(f"pulls/{event_number}")["head"]["sha"])
    for sha in heads:
        github.status(sha, "pending", "Checking every open PR sharing this head and its current base.")
    failures = []
    # Commit statuses are shared across PRs, so never publish a per-PR success.
    for sha in heads:
        try:
            evaluate_head(
                github, sha, [pr for pr in prs if pr["head"]["sha"] == sha],
                allow_owner_self_review=allow_owner_self_review,
            )
        except ReviewRequired as error:
            if event_number is None or sha in event_heads:
                failures.append(f"{sha}: {error}")
        except (ValueError, RuntimeError, URLError, TimeoutError) as error:
            failures.append(f"{sha}: {error}")
    if failures:
        raise RuntimeError("\n".join(failures))


if __name__ == "__main__":
    main()
