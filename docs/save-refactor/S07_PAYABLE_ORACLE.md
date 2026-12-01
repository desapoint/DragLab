# S07 payable checkout oracle

Freeze the legacy payment route from baseline `f86285d` before modifying it. The comparison uses disposable Editor fixtures and retains the exact current runtime restrictions on JSON, state ownership and bounded work. [Source contract](S07_CHECKOUT_CONTRACT.md).

## Independence and source pins

These Git object IDs match the checkout files and their committed baseline. Preserve the existing raw Apply/query oracles. The new payable oracle has its own fixture runner and sale/receipt shell. Give it the clock and a deterministic identity observation scope. Copy the pinned legacy validation/mutation statements needed for payable behavior, including ordering and errors. Use `LegacyCartQueryReference.Total` and `LegacyCartApplyReference.Apply` for the reachable existing rules. Trace valuation Quote/Validate, reservation clear/release, normalization and receipt helpers. Where an upcoming production change would reach an oracle dependency, freeze or provide the corresponding reference body before that change. A reference call must never dispatch into the candidate checkout or its writer.

| File under `Game/Assets/DragLab/Scripts` | Baseline Git object |
| --- | --- |
| `Domain/PartCart.cs` | `8361095ba648a9d776024574584b6afa58b9f84b` |
| `Domain/SnapshotEquality.cs` | `6dbaa6418ea398cf817045024500f845f4e9f653` |
| `Domain/CartReservations.cs` | `205337f4f022938ae69bb2e176d0fea1da68ab0e` |
| `Domain/Valuation.cs` | `c0c3782ced0e0dffb2929b9d0a64532ea16d9300` |
| `Domain/PaidEconomy.cs` | `cae046c34a52a737c9f6ccc47c98e8486570a66e` |
| `Domain/OrderedCartApplyTransition.cs` | `ccb63715c753ca0b232a55e6a4359ad5aee27cb8` |
| `Domain/InstalledEngineTransition.cs` | `b4dda89ad9a4a52a131390efaed4d71b9cd2b4df` |
| `Domain/AssemblyOperations.cs` | `5fbe7b326a434e322c60810310c95d2f09739f27` |
| `Domain/MechanicsOwnership.cs` | `74e822579ead472940c949d8fe10315b36b50e87` |
| `Domain/SharedInventory.cs` | `1822db4c1ecf5a24c78d0cba279e632364d17c76` |
| `Infrastructure/MechanicsTransactions.cs` | `81f4e5349fe4ce839073edb2bb853762479ebd82` |
| `Runtime/LegacyCartApplyReference.cs` | `1af26332b596b144726b3cca2ab81ee8eb45874e` |
| `Runtime/LegacyCartQueryReference.cs` | `c397cc68687372146f98a24d23a5782c3b3df9f3` |
| `Runtime/LegacyCartQueryValuationReference.cs` | `97336a9ffabf0f02a5b1cde745df30b7d9798d91` |
| `Runtime/NativePartFilters.cs` | `ab502df233b262d92c3aed1caba5481114573335` |
| `Runtime/NativePartsAdapter.cs` | `96d6761dc28b053af4a5334b8ded99c9e568b484` |
| `Runtime/NativeEngineAdapter.cs` | `7b8ec1133dffe73f0b6850e597a53dc322dbfca6` |
| `Runtime/PartsCartGarage.cs` | `d5717207ffa17c7f3cac9211a39f8305e8b0f2ed` |

First verify the new Editor oracle against the live baseline `PartCart.Quote` → `MechanicsTransactions.Try` → `PartCart.Checkout`, using separate clones and a recording persistence callback. Verify the independent result and error rows before converting a caller. Capture quote and checkout on distinct controlled ticks. Freeze expected exceptions or externally visible messages, first failure stage, exact compared files and fixture hashes. Hold the old source and outputs immutable when testing the typed candidate. The owner-thread check covers actual Unity authored catalogue resolution and fixture initialization.

## Exact sequence to characterize

1. Quote rejects clock regression, unsettled runs and invalid duration. Capture copying/defaulting of ordered lines and position lists, checked pricing, sale quote creation then quote identity and expiry. Native confirmation additionally compares the current ordered draft to the one shown.
2. Transaction entry checks selected revision. Legacy candidate normalization runs before checkout and after successful mutation. Separate valid-state required initialization from malformed-state healing. The typed command must preserve required initialization on installed/new components and respect the approved no-healing invariant.
3. Checkout guards time, ledger and receipt first. It compares profile/catalogue freshness before policy, then replays ordered Total, checks quoted total/funds, and validates every sale before any mutation. Sale-specific `ValuationPolicy.quoteSeconds` can differ from outer cart duration. Pin both expiries and their respective error precedence. A failure later in application leaves pre-sale state intact.
4. Relocate sold part and unit roots and descendants while preserving identity and condition. Credit all sales before non-sale application. Apply new, used, install and Move transitions in the original order. Resolve stock against exact checkout hold rather than the owner-reservation display mode. Compare final cash with checked subtraction. Record the original disposed/retained lists and rolling receipt behavior. Exact ID comparisons cover existing items. Map generated IDs by allocation event and use the map consistently in parts, dependent members and receipts.
5. Inspect candidate before persist, after success and after any injected failure. Distinguish storage candidate state from native post-cleanup. Compare a mismatched other-car or same-car changed hold in both places. Characterize earlier live-only hold edits plus old dealer releases against the durable prior record. The prepared engine swap stays one transaction under its existing bridge for S09d.

## Verification groups

| Group | Minimal discriminating cases and evidence |
| --- | --- |
| Actions and order | Each of the six actions, both BuyUsed shapes, sale-funded buy, multiple sales in relative order, reverse move/install precedence, same asset twice, same slot twice, incompatible role, unavailable stock, overflow, exact funds. Include successful and rejected Move targeting car, detached engine and storage. |
| Whole-engine Move | Legacy cart staging accepts engine asset IDs independently of the combined workshop swap. Cover storage-to-storage, attached-to-storage, detached-to-car and attached-to-compatible-empty-car. Include rejection for an occupied or incompatible chassis and partial candidate detach followed by that rejection. Compare reciprocal engine placements, binding order, resolved tune, exact car/detached fluid ownership and retained part IDs. |
| Physical and authored facts | Whole set vs unit, different exact positions, tires/wheels and piston-like types, used wear/condition, components displaced with original IDs, matching/incomplete block, fixed existing ancestors. Include each real creation/changed-field path. Keep parity for pre/post supported initialization and prove unrelated repair is absent from the typed path. |
| Supply and reservation | Mixed old/current-held, free and express units, a product alias, held listing from an older generation, exactly at race +9 and after race +10, edited same-owner hold, unrelated live-only dealer removal, mismatched previous hold, post-success native state. Compare exact old/new stock values, quote per-row amounts and paid result. |
| Freshness and order of failure | Time at issued−1, issued, expiry−1, expiry. Cash, sale condition/price/availability, row or destination, owner and runtime policy changes at unchanged revision. Freeze current responses to an unrelated same-revision profile change and unrelated authored definition change. Probe the legacy four-ULP fallback and the next rejected double, without relying on an unsupported arbitrary profile mutation to justify changing gameplay behavior. Stack two invalid inputs to pin early error stage. |
| Ownership and durability | All writer failure stages, initial commit, reopen and same exact operation retry, divergent intent, accepted duration at worker delay, missing/corrupt stored result, later commit, removed economy receipt, generation reset, detached owner and one-time receipt. Each compares both committed rows and loaded graph, including uninterrupted intervening legacy save and refill behavior. |
| Safety and performance | Assert absence of runtime JSON/full-profile copy in the converted route, no source mutation on quote/preparation failure, exact affected SQL row keys, owner-only native publication, stable result after route changes, no unrelated writes or late visible success. Report capture/read/write/publish allocation and latency including readiness tails, large baskets and S06 scaling. |

The baseline arbitrary same-revision profiles are characterization data. Before wiring production, pin which production writers and navigation/suspend paths can change payable inputs while confirmation is visible or later pending, and exactly how the replacement prevents or detects those changes. Preserve strict stale decisions on reachable behavior. Cover authored model values for each affected owner and the original snapshot's entire part-definition scope through a verified authored-generation proof. A modal fence plus exact typed dependencies must be proved on real entry points. No whole-profile or catalogue copy/hash per quote. If observable behavior requires an intentional stale-rule difference, specify it, obtain authorization and add a discriminating vector before activation.
