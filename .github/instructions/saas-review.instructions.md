---
applyTo: "src/api/**/*.cs,src/api/**/*.csproj,src/api/**/*.sql,src/web/src/**,tests/api/**/*.cs,tests/api/**/*.csproj,tests/e2e/**"
---

# SaaS business rules for code review

- For PR reviews, follow `.github/skills/code-review/SKILL.md`. Treat `docs/requirements.md`, `docs/domain-model.md`, and `docs/billing.md` as the source of truth; distinguish approved rules from proposals.
- Verify authorization and customer/tenant ownership at the API boundary. UI visibility alone does not enforce access or ownership.
- Treat closed invoices and their line snapshots as immutable. Do not recalculate finalized amounts from the current catalog or usage.
- Check idempotent retries, conflicting duplicate requests, and concurrent state changes against the relevant ACs and database constraints.
- Report only actionable defects caused by the diff, with a concrete scenario and the affected AC. Do not invent business rules or report style preferences as defects.
