import Std

namespace Saas.Billing

inductive Method where
  | fixed | tiered | uniqueUser | block
  deriving DecidableEq, Repr

structure Tier where
  upTo : Option Nat
  unitCents : Nat
  deriving DecidableEq, Repr

-- Money is nonnegative hundredths of a yen; rounding happens only at the line boundary.
structure Price where
  method : Method
  baseCents : Nat := 0
  unitCents : Nat := 0
  blockSize : Nat := 1
  tiers : List Tier := []
  deriving DecidableEq, Repr

def blocks (quantity size : Nat) : Nat :=
  quantity / size + if quantity % size = 0 then 0 else 1

def tierCents (quantity : Nat) (previous : Nat) : List Tier → Nat
  | [] => 0
  | tier :: rest =>
    let upper := tier.upTo.getD quantity
    (min quantity upper - previous) * tier.unitCents + tierCents quantity upper rest

def variableCents (price : Price) (quantity : Nat) : Nat :=
  match price.method with
  | .fixed => 0
  | .tiered => tierCents quantity 0 price.tiers
  | .uniqueUser => quantity * price.unitCents
  | .block => blocks quantity price.blockSize * price.unitCents

def lineYen (price : Price) (quantity : Nat) : Nat :=
  (price.baseCents + variableCents price quantity) / 100

def uniqueUsers (users : List String) : Nat := users.eraseDups.length

def subtotal (lines : List Nat) : Nat := lines.sum
def tax (lines : List Nat) : Nat := subtotal lines / 10
def total (lines : List Nat) : Nat := subtotal lines + tax lines

def team : Price := ⟨.fixed, 1200000, 0, 1, []⟩
def flow : Price :=
  ⟨.tiered, 0, 0, 1, [⟨some 1000, 0⟩, ⟨some 10000, 200⟩, ⟨none, 150⟩]⟩
def insight : Price := ⟨.uniqueUser, 0, 80000, 1, []⟩
def doc : Price := ⟨.block, 0, 20000, 100, []⟩

theorem fixed_ignores_usage (price : Price) (q₁ q₂ : Nat) (h : price.method = .fixed) :
    lineYen price q₁ = lineYen price q₂ := by
  simp [lineYen, variableCents, h]

theorem zero_usage_zero_blocks (size : Nat) : blocks 0 size = 0 := by
  simp [blocks]

theorem blocks_cover_quantity (q size : Nat) (positive : 0 < size) :
    q ≤ blocks q size * size := by
  have division : q % size + q / size * size = q := by
    simpa [Nat.mul_comm] using Nat.mod_add_div q size
  have remainder := Nat.mod_lt q positive
  unfold blocks
  split
  · simp only [Nat.add_zero]
    omega
  · simp only [Nat.add_mul, Nat.one_mul]
    omega

theorem line_rounds_once (price : Price) (q : Nat) :
    lineYen price q * 100 ≤ price.baseCents + variableCents price q ∧
    price.baseCents + variableCents price q < (lineYen price q + 1) * 100 := by
  have division := Nat.mod_add_div (price.baseCents + variableCents price q) 100
  have remainder := Nat.mod_lt (price.baseCents + variableCents price q) (by decide : 0 < 100)
  unfold lineYen
  omega

theorem tax_rounds_subtotal (lines : List Nat) :
    tax lines * 10 ≤ subtotal lines ∧ subtotal lines < (tax lines + 1) * 10 := by
  have division := Nat.mod_add_div (subtotal lines) 10
  have remainder := Nat.mod_lt (subtotal lines) (by decide : 0 < 10)
  unfold tax
  omega

theorem empty_invoice : total [] = 0 := by decide

end Saas.Billing
