import json
import os
from pathlib import Path
import tempfile
import unittest
from unittest.mock import Mock, patch

import spec_review
from spec_review import attesting_reviewers, evaluate, protected_changes


SHA = "a" * 40
BASE_SHA = "c" * 40
BASE_REF = "feature/init"
ATTESTATION = f"/spec-review {SHA} {BASE_SHA} {BASE_REF}"


def comment(login="reviewer", body=None, kind="User", number=1):
    return {
        "id": number, "updated_at": f"2026-12-16T08:00:{number:02d}Z",
        "user": {"login": login, "type": kind},
        "body": body if body is not None else ATTESTATION,
    }


class GitHubStub:
    def __init__(self, permission, repository="author/demo"):
        self.permission = permission
        self.repository = repository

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
        pr = {
            "head": {"sha": SHA}, "base": {"sha": BASE_SHA, "ref": BASE_REF},
            "user": {"login": "author"}, "draft": False,
        }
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

    def test_only_exact_current_head_base_independent_nonbot_attestations_count(self):
        comments = [
            comment(login="author"), comment(login="bot", kind="Bot"),
            comment(login="stale", body=f"/spec-review {'b' * 40} {BASE_SHA} {BASE_REF}"),
            comment(login="legacy", body=f"/spec-review {SHA}"),
            comment(login="quoted", body=f"Please use {ATTESTATION}"),
            comment(),
        ]
        self.assertEqual(["reviewer"], attesting_reviewers(comments, SHA, BASE_SHA, BASE_REF, "Author"))

    def test_base_changes_reject_old_attestation_until_new_confirmation(self):
        files = [{"filename": "formal/Saas.lean"}]
        for base in [
            {"sha": "b" * 40, "ref": BASE_REF},
            {"sha": BASE_SHA, "ref": "another-base"},
        ]:
            pr = {
                "head": {"sha": SHA}, "base": base,
                "user": {"login": "author"}, "draft": False,
            }
            with self.subTest(base=base):
                with self.assertRaisesRegex(ValueError, "Independent"):
                    evaluate(GitHubStub("write"), pr, files, [comment()])
                fresh = comment(body=f"/spec-review {SHA} {base['sha']} {base['ref']}", number=2)
                message, _ = evaluate(GitHubStub("write"), pr, files, [comment(), fresh])
                self.assertIn("attested by reviewer", message)

    def test_revocation_and_deleted_or_edited_attestations_fail_closed(self):
        approved = comment()
        revoked = comment(body=f"/spec-review-revoke {SHA} {BASE_SHA} {BASE_REF}", number=2)
        self.assertEqual([], attesting_reviewers([approved, revoked], SHA, BASE_SHA, BASE_REF, "author"))
        self.assertEqual([], attesting_reviewers([], SHA, BASE_SHA, BASE_REF, "author"))
        self.assertEqual([], attesting_reviewers([comment(body="Withdrawn")], SHA, BASE_SHA, BASE_REF, "author"))
        self.assertEqual(["reviewer"], attesting_reviewers([
            revoked, comment(number=3),
        ], SHA, BASE_SHA, BASE_REF, "author"))

    def test_permission_and_draft_are_checked_not_just_comment_association(self):
        pr = {
            "head": {"sha": SHA}, "base": {"sha": BASE_SHA, "ref": BASE_REF},
            "user": {"login": "author"}, "draft": False,
        }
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

    def test_solo_demo_owner_self_review_is_opt_in_and_explicit(self):
        pr = self.pr()
        files = [{"filename": "formal/Saas.lean"}]
        comments = [comment(login="AUTHOR")]
        with self.assertRaisesRegex(ValueError, "Independent"):
            evaluate(GitHubStub("admin"), pr, files, comments)
        message, changes = evaluate(
            GitHubStub("admin"), pr, files, comments, allow_owner_self_review=True,
        )
        self.assertIn("Solo-demo owner self-review by AUTHOR", message)
        self.assertIn("independent review not performed", message)
        self.assertEqual(["formal/Saas.lean"], changes)

    def test_solo_demo_does_not_skip_identity_permission_or_confirmation_checks(self):
        pr = self.pr()
        approved = comment(login="author")
        for repository, permission, draft, comments in [
            ("another-owner/demo", "admin", False, [approved]),
            ("author/demo", "read", False, [approved]),
            ("author/demo", "triage", False, [approved]),
            ("author/demo", "admin", True, [approved]),
            ("author/demo", "admin", False, []),
            ("author/demo", "admin", False, [comment(login="author", kind="Bot")]),
            ("author/demo", "admin", False, [comment(login="author", body="Reviewed")]),
            ("author/demo", "admin", False, [comment(
                login="author", body=f"/spec-review {'b' * 40} {BASE_SHA} {BASE_REF}",
            )]),
            ("author/demo", "admin", False, [comment(
                login="author", body=f"/spec-review {SHA} {'b' * 40} {BASE_REF}",
            )]),
            ("author/demo", "admin", False, [comment(
                login="author", body=f"/spec-review {SHA} {BASE_SHA} another-base",
            )]),
            ("author/demo", "admin", False, [approved, comment(
                login="author", body=f"/spec-review-revoke {SHA} {BASE_SHA} {BASE_REF}", number=2,
            )]),
        ]:
            with self.subTest(repository=repository, permission=permission, draft=draft, comments=comments):
                with self.assertRaises(ValueError):
                    evaluate(
                        GitHubStub(permission, repository), {**pr, "draft": draft},
                        [{"filename": "formal/Saas.lean"}], comments, allow_owner_self_review=True,
                    )

    def run_event(self, github, event_name="pull_request_target", payload=None, solo_demo="false"):
        with tempfile.TemporaryDirectory() as temporary:
            event = Path(temporary) / "event.json"
            event.write_text(json.dumps(payload if payload is not None else {"number": 42}), encoding="utf-8")
            with patch.dict(os.environ, {
                "GITHUB_EVENT_PATH": str(event), "GITHUB_EVENT_NAME": event_name,
                "GITHUB_STEP_SUMMARY": "",
                "SPEC_REVIEW_ALLOW_OWNER_SELF_REVIEW": solo_demo,
            }), patch.object(spec_review, "GitHub", return_value=github):
                spec_review.main()

    def pr(self, number=42, sha=SHA, base_sha=BASE_SHA, base_ref=BASE_REF, changed_files=1):
        return {
            "number": number, "state": "open", "draft": False, "changed_files": changed_files,
            "user": {"login": "author"}, "head": {"sha": sha},
            "base": {"sha": base_sha, "ref": base_ref, "repo": {"full_name": "example/demo"}},
        }

    def github_for_prs(self, prs, comments, latest=None, files=None):
        github = Mock()
        github.repository = "example/demo"
        first_snapshot = True
        by_number = {pr["number"]: pr for pr in prs}

        def request(path):
            if path.startswith("collaborators/"):
                return {"permission": "write"}
            return by_number[int(path.split("/")[1])]

        def pages(path):
            nonlocal first_snapshot
            if path == "pulls?state=open":
                if first_snapshot:
                    first_snapshot = False
                    return prs
                return prs if latest is None else latest
            kind, number, _ = path.split("/")
            number = int(number)
            if kind == "issues":
                return comments.get(number, [])
            return (files or {}).get(number, [{"filename": "formal/Saas.lean"}])

        github.request.side_effect = request
        github.pages.side_effect = pages
        return github

    def github(self, comments, latest_sha=SHA, latest_base_sha=BASE_SHA, latest_base_ref=BASE_REF, changed_files=1):
        pr = self.pr(changed_files=changed_files)
        latest = {
            **pr, "head": {"sha": latest_sha},
            "base": {**pr["base"], "sha": latest_base_sha, "ref": latest_base_ref},
        }
        return self.github_for_prs([pr], {42: comments}, latest=[latest])

    def test_gate_publishes_status_on_pr_head_not_base(self):
        github = self.github([comment()])
        self.run_event(github)
        self.assertEqual(["pending", "success"], [call.args[1] for call in github.status.call_args_list])
        self.assertTrue(all(call.args[0] == SHA for call in github.status.call_args_list))

    def test_solo_demo_environment_flag_controls_owner_self_review_status(self):
        pr = {**self.pr(), "user": {"login": "example"}}
        for value in ["true", "false", "", "TRUE"]:
            with self.subTest(value=value):
                github = self.github_for_prs([pr], {42: [comment(login="example")]})
                if value == "true":
                    self.run_event(github, solo_demo=value)
                else:
                    with self.assertRaises(RuntimeError):
                        self.run_event(github, solo_demo=value)
                self.assertEqual(
                    "success" if value == "true" else "failure", github.status.call_args.args[1],
                )

    def test_solo_demo_shared_head_still_requires_each_pr_confirmation(self):
        owner_pr = {**self.pr(), "user": {"login": "example"}}
        github = self.github_for_prs([owner_pr, self.pr(number=43)], {
            42: [comment(login="example")],
            43: [comment(login="author")],
        })
        with self.assertRaises(RuntimeError):
            self.run_event(github, solo_demo="true")
        self.assertEqual("failure", github.status.call_args.args[1])

    def test_gate_fails_when_review_missing_or_head_base_changes_during_check(self):
        for github in [
            self.github([]),
            self.github([comment()], latest_sha="d" * 40),
            self.github([comment()], latest_base_sha="d" * 40),
            self.github([comment()], latest_base_ref="another-base"),
        ]:
            with self.subTest(github=github), self.assertRaises(RuntimeError):
                self.run_event(github)
            self.assertEqual(["pending", "failure"], [call.args[1] for call in github.status.call_args_list])

    def test_github_file_limit_cannot_be_treated_as_complete_review(self):
        github = self.github([], changed_files=3001)
        with self.assertRaisesRegex(RuntimeError, "file-list limit"):
            self.run_event(github)
        self.assertEqual(["pulls?state=open"], [call.args[0] for call in github.pages.call_args_list])
        self.assertEqual("failure", github.status.call_args.args[1])

    def test_shared_head_requires_each_pr_review_regardless_of_event_or_pr_order(self):
        first = self.pr()
        second = self.pr(number=43, base_sha="d" * 40, base_ref="release")
        for prs in [[first, second], [second, first]]:
            for number in [42, 43]:
                with self.subTest(order=[pr["number"] for pr in prs], number=number):
                    github = self.github_for_prs(prs, {42: [comment()]})
                    with self.assertRaisesRegex(RuntimeError, "Independent"):
                        self.run_event(github, "issue_comment", {
                            "issue": {"number": number, "pull_request": {}},
                        })
                    self.assertEqual(["pending", "failure"], [
                        call.args[1] for call in github.status.call_args_list
                    ])

    def test_shared_head_succeeds_only_when_both_bases_are_attested(self):
        second = self.pr(number=43, base_sha="d" * 40, base_ref="release")
        github = self.github_for_prs([self.pr(), second], {
            42: [comment()],
            43: [comment(body=f"/spec-review {SHA} {'d' * 40} release")],
        })
        self.run_event(github)
        self.assertEqual(["pending", "success"], [call.args[1] for call in github.status.call_args_list])

    def test_unprotected_sibling_cannot_overwrite_missing_review(self):
        protected = self.pr()
        unprotected = self.pr(number=43, changed_files=0)
        for prs in [[protected, unprotected], [unprotected, protected]]:
            with self.subTest(order=[pr["number"] for pr in prs]):
                github = self.github_for_prs(prs, {}, files={43: []})
                with self.assertRaisesRegex(RuntimeError, "Independent"):
                    self.run_event(github, payload={"number": 43})
                self.assertEqual("failure", github.status.call_args.args[1])

    def test_base_push_invalidates_stale_confirmation_and_accepts_fresh_one(self):
        updated = self.pr(base_sha="d" * 40)
        for comments, state in [
            ([comment()], "failure"),
            ([comment(), comment(body=f"/spec-review {SHA} {'d' * 40} {BASE_REF}", number=2)], "success"),
        ]:
            with self.subTest(state=state):
                github = self.github_for_prs([updated], {42: comments})
                if state == "failure":
                    with self.assertRaisesRegex(RuntimeError, "Independent"):
                        self.run_event(github, "push", {"ref": f"refs/heads/{BASE_REF}"})
                else:
                    self.run_event(github, "push", {"ref": f"refs/heads/{BASE_REF}"})
                self.assertEqual(state, github.status.call_args.args[1])

    def test_pr_set_or_draft_changes_during_review_fail_closed(self):
        pr = self.pr()
        for latest in [
            [pr, self.pr(number=43)],
            [],
            [{**pr, "draft": True}],
        ]:
            with self.subTest(latest=latest):
                github = self.github_for_prs([pr], {42: [comment()]}, latest=latest)
                with self.assertRaisesRegex(RuntimeError, "changed during review"):
                    self.run_event(github)
                self.assertEqual("failure", github.status.call_args.args[1])

    def test_failed_head_does_not_skip_other_heads_on_base_push(self):
        other_sha = "b" * 40
        github = self.github_for_prs([self.pr(), self.pr(number=43, sha=other_sha)], {
            43: [comment(body=f"/spec-review {other_sha} {BASE_SHA} {BASE_REF}")],
        })
        with self.assertRaisesRegex(RuntimeError, "Independent"):
            self.run_event(github, "push", {"ref": f"refs/heads/{BASE_REF}"})
        self.assertEqual([
            (SHA, "pending"), (other_sha, "pending"), (SHA, "failure"), (other_sha, "success"),
        ], [call.args[:2] for call in github.status.call_args_list])

    def test_pr_events_ignore_unrelated_missing_reviews_only_for_job_result(self):
        other_sha = "b" * 40
        for event_name, payload in [
            ("issue_comment", {"issue": {"number": 42, "pull_request": {}}}),
            ("pull_request_target", {"number": 42}),
        ]:
            with self.subTest(event=event_name):
                github = self.github_for_prs([self.pr(), self.pr(number=43, sha=other_sha)], {
                    42: [comment()],
                })
                self.run_event(github, event_name, payload)
                self.assertEqual([
                    (SHA, "pending"), (other_sha, "pending"), (SHA, "success"), (other_sha, "failure"),
                ], [call.args[:2] for call in github.status.call_args_list])

    def test_unrelated_verification_error_still_fails_pr_event(self):
        other_sha = "b" * 40
        github = self.github_for_prs([self.pr(), self.pr(number=43, sha=other_sha, changed_files=2)], {
            42: [comment()],
        })
        with self.assertRaisesRegex(RuntimeError, "file list is incomplete"):
            self.run_event(github, "issue_comment", {"issue": {"number": 42, "pull_request": {}}})
        self.assertEqual("failure", github.status.call_args.args[1])

    def test_unrelated_rejection_does_not_hide_shared_head_verification_error(self):
        other_sha = "b" * 40
        github = self.github_for_prs([
            self.pr(), self.pr(number=43, sha=other_sha),
            self.pr(number=44, sha=other_sha, changed_files=2),
        ], {42: [comment()]})
        with self.assertRaisesRegex(RuntimeError, "file list is incomplete"):
            self.run_event(github, "issue_comment", {"issue": {"number": 42, "pull_request": {}}})
        self.assertEqual((other_sha, "failure"), github.status.call_args.args[:2])

    def test_closed_pr_event_still_checks_open_prs_sharing_its_head(self):
        github = self.github_for_prs([self.pr(number=43)], {})
        with self.assertRaisesRegex(RuntimeError, "Independent"):
            self.run_event(github, "pull_request_target", {
                "number": 42, "pull_request": {"head": {"sha": SHA}},
            })
        self.assertEqual("failure", github.status.call_args.args[1])

    def test_closed_pr_comment_checks_open_prs_sharing_its_head(self):
        github = self.github_for_prs([self.pr(number=43)], {})
        request = github.request.side_effect
        github.request.side_effect = lambda path: self.pr() if path == "pulls/42" else request(path)
        with self.assertRaisesRegex(RuntimeError, "Independent"):
            self.run_event(github, "issue_comment", {"issue": {"number": 42, "pull_request": {}}})
        self.assertEqual("failure", github.status.call_args.args[1])

    def test_base_push_rechecks_all_independent_heads(self):
        other_sha = "b" * 40
        github = self.github_for_prs([self.pr(), self.pr(number=43, sha=other_sha)], {
            42: [comment()],
            43: [comment(body=f"/spec-review {other_sha} {BASE_SHA} {BASE_REF}")],
        })
        self.run_event(github, "push", {"ref": f"refs/heads/{BASE_REF}"})
        self.assertEqual([
            (SHA, "pending"), (other_sha, "pending"), (SHA, "success"), (other_sha, "success"),
        ], [call.args[:2] for call in github.status.call_args_list])

    def test_incomplete_files_fail_closed(self):
        github = self.github_for_prs([self.pr(changed_files=2)], {42: [comment()]})
        with self.assertRaisesRegex(RuntimeError, "file list is incomplete"):
            self.run_event(github)
        self.assertEqual("failure", github.status.call_args.args[1])

    def test_open_pr_pagination_preserves_state_filter(self):
        with patch.dict(os.environ, {"GITHUB_REPOSITORY": "example/demo"}):
            github = spec_review.GitHub()
        with patch.object(github, "request", side_effect=[[{}] * 100, []]) as request:
            self.assertEqual(100, len(github.pages("pulls?state=open")))
        self.assertEqual([
            "pulls?state=open&per_page=100&page=1",
            "pulls?state=open&per_page=100&page=2",
        ], [call.args[0] for call in request.call_args_list])


if __name__ == "__main__":
    unittest.main()
