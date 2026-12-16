---
name: code-review
description: このSaaSデモのPRをレビューし、変更差分を承認済みAC・テナント境界・課金履歴・Lean形式仕様と照合する。業務動作、形式仕様・証明・シナリオ、適合検査、CI・差分レビューゲート・レビュー指示の変更をレビューするときに使う。実装作業やスタイルだけのレビューには使わない。
---

# SaaS service code review

## Review the change against accepted behavior

1. Read the PR diff and its linked Issue/acceptance criteria. Check the relevant approved rules in `docs/requirements.md`, `docs/domain-model.md`, and `docs/billing.md`; do not treat proposed or unapproved behavior as a requirement.
2. Follow affected behavior through the API, persistence, and UI as needed. For billing changes, use `saas-billing-change`; for order, tenant, authorization, or activation changes, use `saas-tenant-lifecycle`.
3. Check changed behavior for the relevant invariants below. Trace the concrete triggering input/state and resulting impact; do not report a theoretical concern without a plausible path.
4. For model, specification, implementation-conformance, CI, or review-guidance changes, use the Lean checks below. Read `docs/formal-specification.md` for the current modeled scope and omissions; do not invent a requirement to formalize every AC.

## High-value service invariants

- Enforce roles, customer ownership, and tenant membership on the API. A UI check or caller-supplied role is not an authorization boundary. Do not allow an order to bind to another customer's tenant.
- Preserve the approved lifecycle and prerequisites. Activation requires the confirmed order line, the matching tenant in an allowed state, and a valid tenant administrator; retries must not create duplicate subscriptions.
- Preserve transactional consistency for state changes, audit records, usage, and invoice close. Check that concurrent operations revalidate their prerequisites under the relevant lock and rely on database constraints for uniqueness and ownership invariants.
- Keep published price versions and confirmed invoices immutable. A future price assignment must not rewrite earlier pricing, usage, or a closed invoice's stored line snapshots.
- For billing, verify the approved Asia/Tokyo half-open month boundaries, contract and tenant state at event time, metric aggregation, decimal arithmetic, and rounding at the specified level. Use `docs/billing.md` for the expected calculation; do not infer amounts from current code.
- Check that tests cover the changed acceptance behavior and relevant denial, boundary, retry, or concurrency case. Distinguish application E2E and database integration evidence from environment-only smoke checks.
- If PR Artifacts are cited, verify they correspond to the reviewed commit and compare their claims with the diff and CI results.

## Lean specifications, scenarios, and verification gates

- Trace the affected approved AC through the natural-language rule, model state and operation, theorem statement, scenario, and implementation test. Inspect the propositions and definitions, not only proof scripts or a passing build. Distinguish an intentional abstraction from an implementation mismatch and check that newly affected omissions are documented.
- Compare assumptions and conclusions with the base revision. Look for added premises that exclude valid inputs, weaker postconditions or guards, removed operations, deleted required theorems/scenarios, or reduced conformance inputs. Check the approved rationale and resulting lost guarantee rather than treating every deletion as a defect.
- Preserve both safety and usability: operations must preserve the relevant invariants, while normal user scenarios must still reach their expected result. A model that rejects all requests, or a proof made vacuous by an impossible premise, must not replace the required behavior. Check relevant denial, retry, boundary and serial-order scenarios.
- Check that all model modules remain imported and audited, required declarations remain checked, warnings still reject unfinished proofs, and axiom dependencies remain within the approved allowlist. Inspect changes to `Audit.lean`, toolchain/dependencies, build options and negative checks for concrete ways an invalid specification could pass.
- Check the executable-model/C# bridge: currency scaling, rounding, input scope and bounds, generated-vector freshness, fixture loading and assertion coverage. Finite comparison cases are not a proof of implementation equivalence. Abstract atomic transitions do not establish SQLite serialization, audit rollback, JST handling, or browser behavior; retain the corresponding integration/E2E evidence.
- Inspect workflow and review-gate changes for a concrete bypass: privileged review execution must use trusted base/default-branch code, not PR-head code; confirmation normally requires an independent eligible reviewer for the current full head SHA, full base SHA, and base branch, with stale/revoked confirmations rejected, including after retargeting. The approved solo-demo exception in `docs/formal-specification.md` permits only the repository owner's explicit self-review when the repository Actions variable `SPEC_REVIEW_ALLOW_OWNER_SELF_REVIEW` is `true`; it does not establish independent approval or relax tests. AI must not submit `/spec-review` on a human's behalf or claim that repository-side required checks are enabled without evidence.
- Verify CI still fails on proof/conformance failures and reports unsuccessful or unexecuted stages honestly. The merged HTML report counts verification stages, not Lean declarations/theorems, and must not double-count C# conformance in the API suite. Compare report artifacts with the reviewed revision and actual CI results.

## Findings

- Report only defects introduced by the diff that can cause an observable incorrect result, authorization/ownership violation, data-integrity failure, or regression against an approved AC.
- Anchor each finding to the changed lines and explain the triggering scenario, actual consequence, and relevant AC. State uncertainty rather than presenting an assumption as fact.
- For verification-only changes, identify the concrete invalid model, implementation regression, false-success report, or approval bypass the diff would allow. Cite the affected guarantee or documented CI/review requirement when no single AC applies; proof style or the mere existence of documented unmodeled scope is not a finding.
- Do not report formatting preferences, speculative risks without a concrete path, or requirements found only in unapproved proposals. If no actionable defect is supported by the evidence, do not invent one.
- This is advisory review. Do not edit the PR or represent the review as human approval; leave the final acceptance decision to a human.
