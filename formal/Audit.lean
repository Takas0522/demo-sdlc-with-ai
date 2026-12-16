import Saas
import Lean

open Lean Elab Command in
run_cmd do
  let env ← getEnv
  let required := [
    ``Saas.Billing.fixed_ignores_usage, ``Saas.Billing.blocks_cover_quantity,
    ``Saas.Billing.line_rounds_once, ``Saas.Billing.tax_rounds_subtotal,
    ``Saas.Lifecycle.initial_safe, ``Saas.Lifecycle.step_preserves_invariant,
    ``Saas.Lifecycle.run_preserves_invariant, ``Saas.Lifecycle.activation_retry,
    ``Saas.Lifecycle.new_activation_requires_ready,
    ``Saas.Lifecycle.closed_invoice_immutable, ``Saas.Lifecycle.closed_usage_immutable,
    ``Saas.Scenarios.ac01_onboarding, ``Saas.Scenarios.ac02_missing_administrator,
    ``Saas.Scenarios.ac01_onboarding_any_customer,
    ``Saas.Scenarios.ac02_before_activation, ``Saas.Scenarios.ac02_suspended,
    ``Saas.Scenarios.ac03_other_customer, ``Saas.Scenarios.ac04_retry,
    ``Saas.Scenarios.ac05_documented_invoice, ``Saas.Scenarios.ac05_flow_boundaries,
    ``Saas.Scenarios.ac05_block_boundaries, ``Saas.Scenarios.ac06_unique_users,
    ``Saas.Scenarios.ac07_publication_does_not_change_contract,
    ``Saas.Scenarios.ac08_close_retry, ``Saas.Scenarios.ac09_sales_cannot_activate,
    ``Saas.Scenarios.ac10_current_month_cannot_close, ``Saas.Scenarios.ac10_empty_invoice,
    ``Saas.Scenarios.ac11_closed_rejects_usage, ``Saas.Scenarios.ac11_activated_order_cannot_cancel,
    ``Saas.Scenarios.ac12_suspend_then_activate, ``Saas.Scenarios.ac12_activate_then_suspend,
    ``Saas.Scenarios.ac12_usage_then_close]
  for name in required do
    unless env.contains name do
      throwError "Missing required specification declaration {name}"
  let mut checked := 0
  for (name, info) in env.constants.toList do
    let owned := match env.getModuleIdxFor? name with
      | some index => (`Saas).isPrefixOf env.header.moduleNames[index.toNat]!
      | none => false
    if owned && !info.isUnsafe then
      checked := checked + 1
      let axioms ← liftCoreM <| Lean.collectAxioms name
      for dependency in axioms do
        unless [``propext, ``Classical.choice, ``Quot.sound].contains dependency do
          throwError "Unapproved axiom {dependency} in {name}"
  if checked == 0 then
    throwError "No Saas declarations were audited"
  logInfo m!"Audited {checked} Saas declarations"
  let modules := env.header.moduleNames.filter fun name => (`Saas).isPrefixOf name
  let modules := Json.arr <| modules.map fun name => toJson name.toString
  IO.println s!"SAAS_MODULES={modules.compress}"
