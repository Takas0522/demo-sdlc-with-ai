import Saas
import Lean

open Saas.Billing
open Lean

def priceJson (price : Price) : Lean.Json :=
  Lean.Json.mkObj [
    ("method", toJson (match price.method with
      | .fixed => "Fixed" | .tiered => "Tiered" | .uniqueUser => "UniqueUser" | .block => "Block")),
    ("baseCents", toJson price.baseCents), ("unitCents", toJson price.unitCents),
    ("blockSize", toJson price.blockSize),
    ("tiers", toJson (price.tiers.map fun tier => Lean.Json.mkObj [
      ("upTo", toJson tier.upTo), ("unitCents", toJson tier.unitCents)]))]

def main : IO Unit := do
  let quantities := [0, 1, 2, 99, 100, 101, 199, 200, 201, 999, 1000, 1001,
    9999, 10000, 10001, 12500]
  let prices := [team, flow, insight, doc,
    { doc with baseCents := 1050, unitCents := 35025, blockSize := 200 },
    { flow with baseCents := 30, tiers := [⟨some 1, 35⟩, ⟨none, 35⟩] }]
  let cases := prices.flatMap fun price => quantities.map fun quantity => Lean.Json.mkObj [
    ("price", priceJson price), ("quantity", toJson quantity),
    ("expectedYen", toJson (lineYen price quantity)),
    ("expectedBlocks", if price.method = .block then toJson (blocks quantity price.blockSize) else .null)]
  let userLists := [[], ["a"], ["a", "a", "a"], ["a", "A", "b", "a"]]
  let invoiceLines := [[], [5, 17], [12000, 21750, 2400, 600]]
  let output := Lean.Json.mkObj [
    ("schemaVersion", toJson (1 : Nat)),
    ("cases", toJson cases),
    ("users", toJson (userLists.map fun users => Lean.Json.mkObj [
      ("ids", toJson users), ("expectedCount", toJson (uniqueUsers users))])),
    ("invoices", toJson (invoiceLines.map fun lines => Lean.Json.mkObj [
      ("lines", toJson lines), ("subtotal", toJson (subtotal lines)),
      ("tax", toJson (tax lines)), ("total", toJson (total lines))]))]
  (← IO.getStdout).putStrLn output.compress
