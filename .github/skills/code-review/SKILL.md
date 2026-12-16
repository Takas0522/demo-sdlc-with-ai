---
name: code-review
description: このSaaSデモのPRをレビューし、変更差分を承認済みAC・テナント境界・課金履歴の不変条件と照合する。API、DB、課金、受注・有効化などの業務動作に影響するコードレビューで使う。実装作業やスタイルだけのレビューには使わない。
---

# SaaS service code review

## Review the change against accepted behavior

1. Read the PR diff and its linked Issue/acceptance criteria. Check the relevant approved rules in `docs/requirements.md`, `docs/domain-model.md`, and `docs/billing.md`; do not treat proposed or unapproved behavior as a requirement.
2. Follow affected behavior through the API, persistence, and UI as needed. For billing changes, use `saas-billing-change`; for order, tenant, authorization, or activation changes, use `saas-tenant-lifecycle`.
3. Check changed behavior for the relevant invariants below. Trace the concrete triggering input/state and resulting impact; do not report a theoretical concern without a plausible path.

## High-value service invariants

- Enforce roles, customer ownership, and tenant membership on the API. A UI check or caller-supplied role is not an authorization boundary. Do not allow an order to bind to another customer's tenant.
- Preserve the approved lifecycle and prerequisites. Activation requires the confirmed order line, the matching tenant in an allowed state, and a valid tenant administrator; retries must not create duplicate subscriptions.
- Preserve transactional consistency for state changes, audit records, usage, and invoice close. Check that concurrent operations revalidate their prerequisites under the relevant lock and rely on database constraints for uniqueness and ownership invariants.
- Keep published price versions and confirmed invoices immutable. A future price assignment must not rewrite earlier pricing, usage, or a closed invoice's stored line snapshots.
- For billing, verify the approved Asia/Tokyo half-open month boundaries, contract and tenant state at event time, metric aggregation, decimal arithmetic, and rounding at the specified level. Use `docs/billing.md` for the expected calculation; do not infer amounts from current code.
- Check that tests cover the changed acceptance behavior and relevant denial, boundary, retry, or concurrency case. Distinguish application E2E and database integration evidence from environment-only smoke checks.
- If PR Artifacts are cited, verify they correspond to the reviewed commit and compare their claims with the diff and CI results.

## Findings

- Report only defects introduced by the diff that can cause an observable incorrect result, authorization/ownership violation, data-integrity failure, or regression against an approved AC.
- Anchor each finding to the changed lines and explain the triggering scenario, actual consequence, and relevant AC. State uncertainty rather than presenting an assumption as fact.
- Do not report formatting preferences, speculative risks without a concrete path, or requirements found only in unapproved proposals. If no actionable defect is supported by the evidence, do not invent one.
- This is advisory review. Do not edit the PR or represent the review as human approval; leave the final acceptance decision to a human.
