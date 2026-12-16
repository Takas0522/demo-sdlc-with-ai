---
applyTo: "src/api/**/*.cs,src/api/**/*.csproj,src/api/**/*.sql,src/web/src/**,tests/api/**/*.cs,tests/api/**/*.csproj,tests/e2e/**,formal/**,docs/**,.github/workflows/**,.github/scripts/**,.github/instructions/**,.github/skills/**,.github/copilot-instructions.md,.github/pull_request_template.md"
---

# SaaS business rules for code review

- For PR reviews, follow `.github/skills/code-review/SKILL.md`. Treat `docs/requirements.md`, `docs/domain-model.md`, and `docs/billing.md` as the source of truth; distinguish approved rules from proposals.
- Verify authorization and customer/tenant ownership at the API boundary. UI visibility alone does not enforce access or ownership.
- Treat closed invoices and their line snapshots as immutable. Do not recalculate finalized amounts from the current catalog or usage.
- Check idempotent retries, conflicting duplicate requests, and concurrent state changes against the relevant ACs and database constraints.
- For formal specifications and affected implementation changes, follow the Lean review checks in `.github/skills/code-review/SKILL.md` and the coverage boundaries in `docs/formal-specification.md`. Trace ACs through model operations, theorem statements, scenarios, and implementation conformance; a successful Lean build alone does not establish C#/SQLite/UI correctness.
- Inspect added assumptions, weakened conclusions or guards, deleted scenarios or conformance cases, and changes to imports, required declarations, axiom policy, CI and review gates. Require approved rationale for changes that reduce an existing guarantee; do not treat a green build or an AI review as that approval.
- Verify the merged report distinguishes Lean verification stages from theorem counts, missing results from success, and conformance tests from API tests without duplicate counting.
- Report only actionable defects caused by the diff, with a concrete scenario and the affected AC. Do not invent business rules or report style preferences as defects.
