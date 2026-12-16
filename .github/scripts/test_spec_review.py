import json
import os
from pathlib import Path
import tempfile
import unittest
from unittest.mock import Mock, patch

import spec_review
from spec_review import attesting_reviewers, evaluate, protected_changes


SHA = "a" * 40


def comment(login="reviewer", body=None, kind="User", number=1):
    return {
        "id": number, "updated_at": f"2026-12-16T08:00:{number:02d}Z",
        "user": {"login": login, "type": kind},
        "body": body if body is not None else f"/spec-review {SHA}",
    }


class GitHubStub:
    def __init__(self, permission):
        self.permission = permission

    def request(self, path):
        return {"permission": self.permission}


class SpecificationReviewTests(unittest.TestCase):
    def test_rename_cannot_hide_deletion_of_a_protected_file(self):
        self.assertEqual(["formal/Saas.lean"], protected_changes([
            {"filename": "archive.txt", "previous_filename": "formal/Saas.lean"},
        ]))
        self.assertEqual([".github/scripts/spec_review.py"], protected_changes([
            {"filename": ".github/scripts/spec_review.py"},
        ]))
        self.assertEqual([], protected_changes([{"filename": "README.md"}]))

    def test_root_msbuild_changes_require_independent_review(self):
        pr = {"head": {"sha": SHA}, "user": {"login": "author"}, "draft": False}
        for path in ["Directory.Build.props", "Directory.Build.targets"]:
            for change in [
                {"filename": path, "status": "added"},
                {"filename": path, "status": "modified"},
                {"filename": path, "status": "removed"},
                {"filename": "archive.txt", "previous_filename": path, "status": "renamed"},
                {"filename": path, "previous_filename": "archive.txt", "status": "renamed"},
            ]:
                with self.subTest(path=path, change=change):
                    with self.assertRaisesRegex(ValueError, "Independent"):
                        evaluate(GitHubStub("write"), pr, [change], [])
                    message, changes = evaluate(GitHubStub("write"), pr, [change], [comment()])
                    self.assertEqual([path], changes)
                    self.assertIn("attested by reviewer", message)

    def test_only_exact_current_head_independent_nonbot_attestations_count(self):
        comments = [
            comment(login="author"), comment(login="bot", kind="Bot"),
            comment(login="stale", body=f"/spec-review {'b' * 40}"),
            comment(login="quoted", body=f"Please use /spec-review {SHA}"),
            comment(),
        ]
        self.assertEqual(["reviewer"], attesting_reviewers(comments, SHA, "Author"))

    def test_revocation_and_deleted_or_edited_attestations_fail_closed(self):
        approved = comment()
        revoked = comment(body=f"/spec-review-revoke {SHA}", number=2)
        self.assertEqual([], attesting_reviewers([approved, revoked], SHA, "author"))
        self.assertEqual([], attesting_reviewers([], SHA, "author"))
        self.assertEqual([], attesting_reviewers([comment(body="Withdrawn")], SHA, "author"))
        self.assertEqual(["reviewer"], attesting_reviewers([
            revoked, comment(number=3),
        ], SHA, "author"))

    def test_permission_and_draft_are_checked_not_just_comment_association(self):
        pr = {"head": {"sha": SHA}, "user": {"login": "author"}, "draft": False}
        files = [{"filename": "formal/Saas.lean"}]
        for permission in ["read", "triage"]:
            with self.subTest(permission=permission), self.assertRaises(ValueError):
                evaluate(GitHubStub(permission), pr, files, [comment()])
        for permission in ["write", "maintain", "admin"]:
            evaluate(GitHubStub(permission), pr, files, [comment()])
        with self.assertRaises(ValueError):
            evaluate(GitHubStub("admin"), {**pr, "draft": True}, files, [comment()])
        with self.assertRaises(ValueError):
            evaluate(GitHubStub("admin"), pr, files, [])

    def run_event(self, github):
        with tempfile.TemporaryDirectory() as temporary:
            event = Path(temporary) / "event.json"
            event.write_text(json.dumps({"number": 42}), encoding="utf-8")
            with patch.dict(os.environ, {
                "GITHUB_EVENT_PATH": str(event), "GITHUB_EVENT_NAME": "pull_request_target",
                "GITHUB_STEP_SUMMARY": "",
            }), patch.object(spec_review, "GitHub", return_value=github):
                spec_review.main()

    def github(self, comments, latest_sha=SHA, changed_files=1):
        github = Mock()
        github.repository = "example/demo"
        pr = {
            "state": "open", "draft": False, "changed_files": changed_files,
            "user": {"login": "author"}, "head": {"sha": SHA},
            "base": {"sha": "c" * 40, "repo": {"full_name": github.repository}},
        }
        replies = [pr, {"permission": "write"}, {**pr, "head": {"sha": latest_sha}}] if comments else [pr]
        github.request.side_effect = replies
        github.pages.side_effect = [[{"filename": "formal/Saas.lean"}], comments]
        return github

    def test_gate_publishes_status_on_pr_head_not_base(self):
        github = self.github([comment()])
        self.run_event(github)
        self.assertEqual(["pending", "success"], [call.args[1] for call in github.status.call_args_list])
        self.assertTrue(all(call.args[0] == SHA for call in github.status.call_args_list))

    def test_gate_fails_when_review_missing_or_head_changes_during_check(self):
        for github in [self.github([]), self.github([comment()], latest_sha="d" * 40)]:
            with self.subTest(github=github), self.assertRaises(ValueError):
                self.run_event(github)
            self.assertEqual(["pending", "failure"], [call.args[1] for call in github.status.call_args_list])

    def test_github_file_limit_cannot_be_treated_as_complete_review(self):
        github = self.github([], changed_files=3001)
        with self.assertRaisesRegex(ValueError, "file-list limit"):
            self.run_event(github)
        github.pages.assert_not_called()
        self.assertEqual("failure", github.status.call_args.args[1])


if __name__ == "__main__":
    unittest.main()
