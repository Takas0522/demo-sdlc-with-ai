import Saas.Lifecycle

namespace Saas.Scenarios

open Lifecycle

def onboarding (customer : Nat) : List (Role × Operation) :=
  [(.sales, .confirm), (.operations, .provision customer), (.operations, .attach),
   (.operations, .activateTenant), (.operations, .setAdministrator),
   (.operations, .activateService)]

def enabled : State :=
  { order := .fulfilled
    tenantCustomer := some 1
    linked := true
    tenant := some .active
    administrator := true
    contracts := [1] }

theorem ac01_onboarding : run initial (onboarding 1) = .ok enabled := by decide

theorem ac01_onboarding_any_customer (customer : Nat) :
    run { initial with orderCustomer := customer } (onboarding customer) =
      .ok { enabled with orderCustomer := customer, tenantCustomer := some customer } := by
  simp [run, onboarding, step, authorized, initial, enabled, Except.bind]

theorem ac02_missing_administrator :
    step .operations .activateService
      { enabled with contracts := [], order := .confirmed, administrator := false } =
      .error .precondition := by decide

theorem ac02_before_activation :
    step .operations .activateService
      { enabled with contracts := [], order := .confirmed, tenant := some .provisioned } =
      .error .precondition := by decide

theorem ac02_suspended :
    step .operations .activateService
      { enabled with contracts := [], order := .confirmed, tenant := some .suspended } =
      .error .precondition := by decide

theorem ac03_other_customer :
    run initial [(.sales, .confirm), (.operations, .provision 2), (.operations, .attach)] =
      .error .customerMismatch := by decide

theorem ac04_retry :
    run enabled [(.operations, .activateService), (.operations, .activateService)] =
      .ok enabled := by decide

theorem ac05_documented_invoice :
    let lines := [Billing.lineYen Billing.team 0, Billing.lineYen Billing.flow 12500,
      Billing.lineYen Billing.insight 3, Billing.lineYen Billing.doc 250]
    lines = [12000, 21750, 2400, 600] ∧
      Billing.subtotal lines = 36750 ∧ Billing.tax lines = 3675 ∧ Billing.total lines = 40425 := by
  decide

theorem ac05_flow_boundaries :
    [0, 1000, 1001, 10000, 10001].map (Billing.lineYen Billing.flow) =
      [0, 0, 2, 18000, 18001] := by decide

theorem ac05_block_boundaries :
    [0, 1, 100, 101].map (Billing.lineYen Billing.doc) = [0, 200, 200, 400] := by decide

theorem ac06_unique_users :
    Billing.uniqueUsers ["a", "a", "b", "b", "a", "c", "a", "b", "c", "c"] = 3 := by decide

theorem ac07_publication_does_not_change_contract :
    step .admin (.publishPrice { Billing.team with baseCents := 2000000 }) enabled =
      .ok enabled := by decide

theorem ac08_close_retry :
    run enabled [(.operations, .close true), (.operations, .close true)] =
      .ok { enabled with invoice := some 13200 } := by decide

theorem ac09_sales_cannot_activate :
    step .sales .activateService enabled = .error .forbidden := by decide

theorem ac10_current_month_cannot_close :
    step .operations (.close false) enabled = .error .precondition := by decide

theorem ac10_empty_invoice :
    step .operations (.close true) initial = .ok { initial with invoice := some 0 } := by decide

theorem ac11_closed_rejects_usage :
    run enabled [(.operations, .close true), (.operations, .addUsage 1)] =
      .error .closed := by decide

theorem ac11_activated_order_cannot_cancel :
    step .sales .cancel enabled = .error .precondition := by decide

-- Both serial orders are checked; actual SQLite serialization remains an integration-test obligation.
theorem ac12_suspend_then_activate :
    run { enabled with contracts := [], order := .confirmed }
      [(.operations, .suspend), (.operations, .activateService)] =
      .error .precondition := by decide

theorem ac12_activate_then_suspend :
    run { enabled with contracts := [], order := .confirmed }
      [(.operations, .activateService), (.operations, .suspend)] =
      .ok { enabled with tenant := some .suspended } := by decide

theorem ac12_usage_then_close :
    run { enabled with price := Billing.flow }
      [(.operations, .addUsage 1001), (.operations, .close true)] =
      .ok { enabled with price := Billing.flow, usage := 1001, invoice := some 2 } := by decide

end Saas.Scenarios
