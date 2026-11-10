# Dormant standalone sale-price capture

This is the first missing capability in the [cart caller activation design](S06D2B1_CALLER_ACTIVATION.md). Inventory prices need the existing standalone valuation rules for loose parts and individual members. The cart Total has a different request boundary. It may require an available car, validates cart rows and uses a different clock entry point. Neither result authorizes disposal or checkout.

## Exact field and operation boundary

- `Valuations.CaptureLooseSalePrices(PlayerProfile profile, ValuationPolicy policy, string buyerId, long nowUtcTicks, ReservedBuildContext reservations, LooseSalePriceRequest[] requests, bool stopOnFirstPriceError)` runs synchronously on the owning thread. Profile and policy are borrowed only for the uninterrupted call. Time and buyer come from the caller. Reject null requests first and null reservations second with `ArgumentNullException`, before borrowing the owner or validating policy. Copy the ordered request array and preserve duplicate, null and empty IDs. A request value has only `AssetId` and `IsUnit`.
- Create one existing `CartQueryOperationScope`. Use its deferred scoped catalogue reader and the existing `CartQuerySalePriceView`. Extract its existing first-lookup validation into `EnsureValidated()` so standalone capture validates once even with an empty list. Existing Total keeps lazy first-sale validation. Validate policy before owner state. Reuse typed ownership, listing, reservation and tire validation. Never import reservation values inside the query.
- For each reached request, run the existing revision check and `DisplayLooseTotal` arithmetic. Preserve per-price time and buyer validation, exact part or unit eligibility, nested tire/wheel behavior, the existing reservation and unfinished-run reads, and rounding. Continue after an item error only when requested. The caller that previously never constructed its price view for an empty list can still skip the entire capture.
- Return `LooseSalePriceBatch` with a common `Error`, a `Count` and an indexer over the reached `LooseSalePriceRow` values. A row owns its `Request`, nullable `Price` and `Error`. Error owns `TypeName`, `Message` and `ParameterName`, preserving fields of deferred `CartQueryCapturedValidationException`. A common error has zero rows. A row error has no price. Return no live domain objects, captured exceptions, delegates, cache ticket or payment authority. Release the scoped reader on every path.

The legacy standalone delegate still serves live callers during this dormant checkpoint. Later inventory capture may stop at its first failed price, while the browser may continue after per-item failures it previously caught. F8 and native cart credits may reuse ordered prices from an already successful Total where that preserves the existing display behavior. Job assignment, owner publication, writer integration and the simultaneous live preview cutover remain separate steps.

## Exclusive source ownership and checks

| Owner | Files | Scope |
| --- | --- | --- |
| Pricing implementer, Luna medium | `Game/Assets/DragLab/Scripts/Domain/Valuation.cs` | Add the finite capture and owned result values. Factor the existing validation only. Keep `LoosePriceView`, valuation arithmetic, Total, and legacy references unchanged. |
| Test implementer, Luna medium | New `Game/Assets/DragLab/Scripts/Runtime/LooseSalePriceCaptureChecks.cs` and matching Unity metadata | Editor-only batch entry `DragLab.Runtime.CartPreviewCharacterizationChecks.RunLooseSalePriceCapture`. Write evidence to the explicit `-draglabLooseSaleReportFolder` path. Reuse existing authored fixtures and independent `LegacyCartQueryValuationReference.LoosePriceView`. |
| Coordinator | Execution ledger, results, Unity runs and Git | Freeze exact source and metadata before verification. Keep the code dormant. |

Use actual authored loose parts, individual members, tire and wheel sets and individual corners. Compare exact ordered price and exception fields with the frozen standalone evaluator on disposable independent state. Check empty and repeated requests, installed and missing IDs, valid and invalid time and buyer, invalid policy before owner rejection, common failure with zero rows, both continuation modes, and fresh values after a same-revision condition edit. Reuse the accepted L1D reserved-build tests for imported-context behavior and keep an actual reservation control in the standalone checker. Check unchanged owner and catalogue values and references, cold tire-cache behavior, no RNG or gameplay IDs, no runtime JSON, and defensive result boundaries. Report actual reached fixture cases and fail when an authored prerequisite is absent.

Run the standalone checks and the relevant L1D sale and business validation regressions. Record a Windows development build and independent Luna-high review before the local checkpoint commit. Native/F8 activation and the 50 ms end-to-end frame gate remain requirements for the later caller cutover.

Independent Luna-high approved the dormant design before source editing. The focused checks must cover the new null-argument precedence above.
