import Saas.Billing

namespace Saas.Lifecycle

inductive Role where
  | sales | operations | admin
  deriving DecidableEq, Repr

inductive TenantState where
  | provisioned | active | suspended
  deriving DecidableEq, Repr

inductive OrderState where
  | draft | confirmed | cancelled | fulfilled
  deriving DecidableEq, Repr

-- One order line, one tenant and one billing month. Operations are atomic.
structure State where
  orderCustomer : Nat := 1
  order : OrderState := .draft
  tenantCustomer : Option Nat := none
  tenant : Option TenantState := none
  linked : Bool := false
  administrator : Bool := false
  contracts : List Nat := []
  usage : Nat := 0
  invoice : Option Nat := none
  price : Billing.Price := Billing.team
  deriving DecidableEq, Repr

inductive Operation where
  | confirm
  | provision (customer : Nat)
  | attach
  | activateTenant
  | setAdministrator
  | activateService
  | suspend
  | resume
  | cancel
  | addUsage (quantity : Nat)
  | close (monthEnded : Bool)
  | publishPrice (price : Billing.Price)
  deriving DecidableEq, Repr

inductive Failure where
  | forbidden | precondition | customerMismatch | closed | invalidQuantity
  deriving DecidableEq, Repr

deriving instance DecidableEq for Except

def authorized (role : Role) (operation : Operation) : Bool :=
  match operation with
  | .confirm | .cancel => role == .sales || role == .admin
  | .publishPrice _ => role == .admin
  | _ => role == .operations || role == .admin

def step (role : Role) (operation : Operation) (s : State) : Except Failure State :=
  if !authorized role operation then .error .forbidden
  else match operation with
  | .confirm =>
    if s.order = .draft then .ok { s with order := .confirmed } else .error .precondition
  | .provision customer =>
    if s.tenant = none then
      .ok { s with tenant := some .provisioned, tenantCustomer := some customer }
    else .error .precondition
  | .attach =>
    if s.order = .confirmed ∧ s.linked = false ∧ s.tenant ≠ none then
      if s.tenantCustomer = some s.orderCustomer then .ok { s with linked := true }
      else .error .customerMismatch
    else .error .precondition
  | .activateTenant =>
    if s.tenant = some .provisioned then .ok { s with tenant := some .active }
    else .error .precondition
  | .setAdministrator =>
    if s.tenant = some .active ∨ s.tenant = some .suspended then
      .ok { s with administrator := true }
    else .error .precondition
  | .activateService =>
    if s.contracts ≠ [] then .ok s
    else if s.order = .confirmed ∧ s.linked = true ∧
        s.tenantCustomer = some s.orderCustomer ∧
        s.tenant = some .active ∧ s.administrator = true ∧ s.invoice = none then
      .ok { s with contracts := [1], order := .fulfilled }
    else .error .precondition
  | .suspend =>
    if s.tenant = some .active then .ok { s with tenant := some .suspended }
    else .error .precondition
  | .resume =>
    if s.tenant = some .suspended ∧ s.administrator = true then
      .ok { s with tenant := some .active }
    else .error .precondition
  | .cancel =>
    if (s.order = .draft ∨ s.order = .confirmed) ∧ s.contracts = [] then
      .ok { s with order := .cancelled }
    else .error .precondition
  | .addUsage quantity =>
    if s.invoice ≠ none then .error .closed
    else if quantity = 0 then .error .invalidQuantity
    else if s.contracts ≠ [] ∧ s.tenant = some .active ∧ s.price.method ≠ .fixed then
      .ok { s with usage := s.usage + quantity }
    else .error .precondition
  | .close monthEnded =>
    if s.invoice ≠ none then .ok s
    else if monthEnded then
      let lines := if s.contracts = [] then [] else [Billing.lineYen s.price s.usage]
      .ok { s with invoice := some (Billing.total lines) }
    else .error .precondition
  | .publishPrice _ => .ok s

def initial : State := {}

def Invariant (s : State) : Prop :=
  s.contracts.length ≤ 1 ∧
  (s.contracts ≠ [] → s.administrator = true) ∧
  (s.linked = true → s.tenantCustomer = some s.orderCustomer) ∧
  (s.tenant = none → s.linked = false)

theorem initial_safe : Invariant initial := by simp [Invariant, initial]

theorem step_preserves_invariant (role : Role) (operation : Operation) (s next : State)
    (safe : Invariant s) (result : step role operation s = .ok next) : Invariant next := by
  cases operation <;> simp only [step] at result <;>
    (repeat' split at result) <;> simp_all [Invariant] <;>
    subst next <;> simp_all [Invariant]

theorem closed_invoice_immutable (role : Role) (operation : Operation) (s next : State)
    (amount : Nat) (closed : s.invoice = some amount)
    (result : step role operation s = .ok next) : next.invoice = some amount := by
  cases operation <;> simp only [step] at result <;>
    (repeat' split at result) <;> simp_all <;> subst next <;> simp_all

theorem closed_usage_immutable (role : Role) (operation : Operation) (s next : State)
    (closed : s.invoice ≠ none) (result : step role operation s = .ok next) :
    next.usage = s.usage := by
  cases operation <;> simp only [step] at result <;>
    (repeat' split at result) <;> simp_all <;> subst next <;> simp_all

theorem activation_retry (role : Role) (s : State)
    (allowed : authorized role .activateService = true) (existsAlready : s.contracts ≠ []) :
    step role .activateService s = .ok s := by
  simp [step, allowed, existsAlready]

theorem new_activation_requires_ready (role : Role) (s next : State)
    (fresh : s.contracts = []) (result : step role .activateService s = .ok next) :
    authorized role .activateService = true ∧ s.order = .confirmed ∧
    s.linked = true ∧ s.tenantCustomer = some s.orderCustomer ∧
    s.tenant = some .active ∧ s.administrator = true ∧ s.invoice = none := by
  simp only [step] at result
  (repeat' split at result) <;> simp_all

def run : State → List (Role × Operation) → Except Failure State
  | s, [] => .ok s
  | s, (role, operation) :: rest => (step role operation s).bind fun next => run next rest

theorem run_preserves_invariant (actions : List (Role × Operation)) (s next : State)
    (safe : Invariant s) (result : run s actions = .ok next) : Invariant next := by
  induction actions generalizing s with
  | nil =>
    simp only [run, Except.ok.injEq] at result
    subst next
    exact safe
  | cons action rest ih =>
    simp only [run] at result
    cases h : step action.1 action.2 s with
    | error failure => simp [h, Except.bind] at result
    | ok middle =>
      simp [h, Except.bind] at result
      exact ih middle (step_preserves_invariant _ _ _ _ safe h) result

end Saas.Lifecycle
