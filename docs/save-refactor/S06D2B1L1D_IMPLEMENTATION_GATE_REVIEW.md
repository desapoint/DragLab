# S06D2B1L1D implementation gate review

Status: **R2 reference preparation is committed as `f498dd521c5d26e25a25b810c2760212d1593ed7`. Conditional GO for one dormant four-purpose L1D production checkpoint, contingent on this documentation checkpoint being locally committed and the root-owned final pre-edit source/method freeze passing. HOLD for edits until both conditions are confirmed.** No caller conversion or S06/S07–S14 completion is approved.

## Reviewed frozen documents

| Document | Reviewed SHA-256 |
|---|---|
| [Cart query design](S06D2B1L1D_CART_QUERY_DESIGN.md) | `96D840D97EB1DB21B7BB615297C1874A61EC2D609D5F511313307F506176396C` |
| [Cart query test design](S06D2B1L1D_CART_QUERY_TEST_DESIGN.md) | `FF8E308E6B40362731C87E2BF83C22E1F6B2BBBC3AF469034F32B932C4825400` |
| [Implementation method manifest](S06D2B1L1D_IMPLEMENTATION_MANIFEST.md) | `B46308699B04730101E4C28BFEE5B19E2837EDC513E6C0F4770B25FD59FB7A24` |
| [Reservation contract](S06D2B1L1D_RESERVATION_CONTRACT.md) | `6D2C4D02265626061CD914E38BE395E9D58A4AB87680080E918B63B59A1D7822` |
| [Physical dispatch proposal](S06D2B1L1D_PHYSICAL_DISPATCH_PROPOSAL.md) | `6D865902B3C58553AE2FEA629631C01C8AFDCB0EBF6CA79A02C2F65EF8725937` |
| [Physical route review](S06D2B1L1D_PHYSICAL_ROUTE_REVIEW.md) | `642D279C1AF990AEB14457C4D8FD729024BBD50867B78E1FAA167B678F816825` |
| [Validation route review](S06D2B1L1D_VALIDATION_ROUTE_REVIEW.md) | `508DECC08AFCBAB83A1D77808C797970156D8B585305AB668E3962FB503FF971` |
| [Final R2 reference review](S06D2B1L1DR2_REFERENCE_REVIEW.md) | `6DBEA43624AB7883EEC9F9AE7388B3E4FDDE2C9D060DEF657F2FA73C7EF0163D` |

These hashes were re-read after release. The manifest is a bounded proposal with explicit pre-edit and runtime gates; its presence does not authorize production changes.

## Independent source-pin checks

The manifest’s full-file hashes match the current source for the query roots and the critical validation/physical files I checked: `PartCart.cs`, `MechanicsOwnership.cs`, `GarageBusiness.cs`, `PartsMarket.cs`, `CartReservations.cs`, `Valuation.cs`, `CarInspection.cs`, `ConcreteInstalledBuildInput.cs`, and `MechanicalCatalog.cs`. I recomputed normalized declaration/body hashes for `GarageBusiness.Validate` (104–109), `MechanicsOwnership.ValidateForQuote` (21–29), `MechanicsOwnership.ValidateCore` (217–298), `ConcreteInstalledBuildInput.FromTransitionFacts` (58–66), and `CarInspection.PrepareCar` (80–87); each matches the manifest. The six public `PartCart` roots are still at their pinned lines and the complete `PartCart.cs` hash matches its pre-edit pin, so those bodies remain unchanged. The proposed manifest correctly preserves the public roots and S07 Quote as out of scope.

## Route and ownership decision

The revised validation design resolves the earlier duplicate-rule concern. Public validation adapters and the typed query path share reader-taking validation cores. Live adapters pass `LiveCartCatalogRead` and retain public catalog/proof behavior; the candidate uses a scoped reader and bypasses proof publication. Explicit catalog and `profile.catalog` remain separate capabilities through nested checks. `GarageBusiness.Validate` factors only its metadata iteration into one shared core with a callback at the old reservation-comparison point: the live callback retains JSON-backed `Matches`; the query callback uses the already prepared R1 `ReservedBuildContext`. `Snapshot`, `Contents`, `Matches`, snapshot upgrade, assignment/finish commands, profile load/save, and `SnapshotEquality` are not edited. The candidate therefore does not maintain a second copy of the business metadata loop or call JSON at query time.

The listed `ValidateForQuoteTyped` route preserves the two-pass dealer-discriminator retry, with shared validation rules and different explicit/profile catalog readers. The sale view remains lazy at the first reached sale and preserves `policy.Validate → quote validation → revision/time checks → display arithmetic`. No sale receipt, cash mutation, quote authorization, or checkout path enters this checkpoint.

## Limited preparation GO

The following independent reference-only work is authorized before any production edit:

1. Add `Runtime/LegacyCartQueryBusinessReference.cs` and its `.meta` as a literal frozen copy of the pre-edit `GarageBusiness.Validate` metadata/order and its `Matches`/`Snapshot`/`Contents` JSON route. Keep its `SnapshotEquality.Serialized` dependency byte-pinned and unchanged.
2. Route the copied valuation oracle through that frozen business helper, so no new oracle path reaches the production validator that L1D will change. Preserve the original reference behavior and all C0/C1/R1 oracle bytes.
3. Extend only the existing `Runtime/CartQueryReferenceChecks.cs` liveness checker with the focused business-oracle vectors, preserving all existing cases and expectedness. Keep the existing `RunCartQueryReferenceLiveness` entry point and runner wiring; add no checker or Editor-runner source. The only source paths in this preparation are the new business reference plus `.meta`, the single call-routing change in `LegacyCartQueryValuationReference.cs`, and this existing checker extension.
4. Run the complete prior query-reference liveness matrix plus the new isolated authored-fixture cases, then commit the preparation checkpoint. Compare the copied helper/valuation route to the unchanged public path and cover: valid and invalid job metadata; hash-match short circuit (including malformed fallback payload remaining latent); hash miss with exact-text success; decoded fallback/tolerance; true mismatch and malformed payload’s actual legacy error; and metadata-failure precedence before reserved-content comparison. Record exact source/body pins, caller route, outputs/errors, source immutability, and actual process/Editor absence evidence. Unavailable required fixtures are failing OPEN outcomes.

This preparation does not authorize adding or editing Domain production files. Its purpose is to make the sale oracle independent before any shared validation methods move to reader cores.

## Production gate remains closed

After the reference-preparation commit, independently review its exact source/meta hashes and liveness results. Only then may the complete L1D production checkpoint be reconsidered against the released manifest. Before edits, root must refresh the complete source/path set and every listed method pin, join each reached validation leaf to the finite provenance rows, confirm the oracle is independent, and stop for review on any unlisted route. The full checkpoint still requires all four query purposes, the exact guard/mode matrix, source-preservation and no-runtime-JSON checks, required regression groups, Windows build, and final review on the exact source.

This decision makes no global project no-runtime-JSON claim, no performance/frame-budget or mobile/device claim, and no S06 caller or Quote/Checkout acceptance claim. The 428-member physical reuse inventory remains unchanged reuse/provenance, not permission to edit physics or metadata methods.
## Final R2 and finite-scope alignment review — 2026-11-04

The previous preparation-only status above is historical. R2 was locally committed as `f498dd521c5d26e25a25b810c2760212d1593ed7`. The final review in [S06D2B1L1DR2_REFERENCE_REVIEW.md](S06D2B1L1DR2_REFERENCE_REVIEW.md), SHA-256 `6DBEA43624AB7883EEC9F9AE7388B3E4FDDE2C9D060DEF657F2FA73C7EF0163D`, accepts the complete R2 frozen-reference liveness result: 785 PASS, 0 FAIL, 0 OPEN, 0 runner exceptions, plus the separate E54 run at 54 PASS, 0 FAIL, 0 OPEN, 0 runner exceptions. The review records Unity reported exit 0 but not a separately observed launcher OS exit after its handle was lost. This closes the R2 reference-review blocker; it does not remove the 29 retained legacy-purity diagnostics, or grant any JSON/full-profile-clone permission.

### API, reservation and manifest alignment

I re-read the current API/test contracts, reservation contract, finite implementation manifest and existing physical/validation route reviews. The synchronized contract requires a nonnull prebuilt reservation context and seven guards in exact precedence: invalid purpose; null input; null output; purpose/output mismatch; unsupported `validateBlocks`; unsupported `includeOwnerReservation`; null reservations. The test design correctly treats all 128 seven-switch masks as *materialized requests*: it derives the first actually failing guard per request, records masked/inapplicable switches, adds each isolated guard, and adds realizable precedence pairs. It does not claim impossible conjunctions such as null output and a nonnull-purpose output mismatch. It limits zero owner/catalog/context/provider/scope reads and absent mode slots to actual API rejects; materialized valid requests take their normal mode paths. The exact request error type/message/parameter/index and all four purposes remain required.

The current manifest correctly replaces the non-existent `context.MatchCurrent` concept with `ReservedBuildContext.TryGet(jobId, carId, snapshotHash, out result)` followed by `result.MatchCurrent(current, slots, snapshotJson)` at the original reached reservation-validation point. This consumes the already prepared R1 result and does not expand R1 APIs or import/serialize from the query. The manifest SHA is `B46308699B04730101E4C28BFEE5B19E2837EDC513E6C0F4770B25FD59FB7A24`; design SHA is `96D840D97EB1DB21B7BB615297C1874A61EC2D609D5F511313307F506176396C`; test design SHA is `FF8E308E6B40362731C87E2BF83C22E1F6B2BBBC3AF469034F32B932C4825400`.

These remain one coherent dormant checkpoint covering `TotalOnly`, `FeeOnly`, `PhysicalOnly`, and `Combined` plus typed reservation handoff. The six public PartCart roots, `Quote`, physics helpers, and R1 APIs remain unchanged. The manifest's finite allowlist is the edit ceiling; no new path or semantic scope is implied by the 428-member reuse inventory or framework-prefixed OPEN rows. I found no new documentation-level route blocker in the existing physical dispatch/route and validation route reviews. Their constraints remain binding: explicit supported type dispatch, `hasInstalledParts == true`, concrete nonnull actual component sequences including legitimate empty sequences, malformed existing state rejected before private simulation initialization, exact authoritative probe path, lazy sale validation, separate explicit/profile readers, and no proof-publication side effect from candidate validation.

### Decision and exact prerequisites

**Review decision: conditional GO candidate for one dormant production implementation checkpoint; HOLD execution until this documentation checkpoint is locally committed and the final source freeze is confirmed.** This is not permission for a public caller cutover, S06 acceptance, S07, or later phases. The coordinator owns the production commit and must record checks and remaining limits.

Before the first production source edit, all of these must be true:

1. The coordinator confirms the actual R2 preparation commit hash, then locally commits this gate-document alignment. No production editing starts between those two commits.
2. Root publishes the final exact pre-edit source/path freeze after R2, with every manifest method/body pin and prior C0/C1/R1 oracle/API hash matched. The edit list is exactly the existing finite manifest. Any mismatch, unlisted reached method/path, or changed six public PartCart roots, Quote, physics helpers, or R1 API returns to review before edits.
3. The changed methods share authoritative validation rules through the specified reader-taking cores; no parallel cloned validator/rule implementation and no candidate-as-oracle expectedness. Legacy expectations remain independent and fixture-owned. The seven request guards, all four purpose outputs, scope/copy ownership, lazy branch reads, disposal and source/reference/index preservation are implemented as specified.
4. The implementation retains zero runtime JSON manipulation and zero full-profile/catalogue save clones; never invokes import or captures owner reservation data inside evaluation. It preserves COW, actual identities/wear/faults/resources and mode-specific isolation. PhysicalOnly must not trigger Total sale validation; Combined retains independent ordered results/errors.
5. The complete four-purpose differential matrix, exact guard/error/order matrix, reservation and sale paths, physical states/probe fields, stale/deferred/cancellation/source-preservation cases, and no-JSON/no-copy checks pass. Required Windows regression/build and final exact-source/oracle hash review pass before the root-owned local implementation commit. Do not substitute the compile-only reference result or R2 liveness for candidate runtime evidence.

The 29 old-preview purity findings remain explicitly carried as existing legacy findings; they are not counted as evidence of candidate purity and are not a blanket framework-edit authorization. The implementation's own static/runtime no-JSON and no-full-copy gates must pass independently. Android/device, user visual acceptance, caller activation and full S06/S07–S14 gates remain outside this checkpoint.

The production decision is conditional GO for the existing finite dormant checkpoint only. The root must first locally commit this aligned four-document checkpoint, then refresh and pass the final pre-edit manifest/path/method join after R2, confirming the six public PartCart roots, Quote, physics helpers and R1 API hashes are unchanged. The exact existing manifest remains the ceiling. Until both are confirmed, source stays frozen.
