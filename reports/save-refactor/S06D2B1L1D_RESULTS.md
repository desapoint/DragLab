# S06d2b1l1d dormant cart query — implementation diagnostics

The independent Luna-high reviewer accepted the dormant TotalOnly, FeeOnly, PhysicalOnly and Combined query after the final matrix, prerequisite regressions and Windows build. Live caller conversion remains a separate checkpoint. Runtime JSON manipulation and full-profile save clones remain prohibited completion gates for the complete refactor.

## Source preparation and review

R2 reference preparation is committed as `f498dd5`. Reviewed contract alignment and bounded support seams are committed as `299f874`, `a6fb5e2` and `3cf48a3`. [Pre-edit evidence](S06D2B1L1D_PRE_IMPLEMENTATION.md) records the baseline and method pins. Source contributors released their leases before each Unity run. Root owns process launches, integrity comparisons and local commits.

Preliminary integration review corrected two shared-validator defects: public quote validation recursively selected ownership validation rather than vehicle-listing validation, and the dealer-tolerance retry incorrectly hardcoded the typed listing validator instead of reusing its selected public/typed callback. Independent Luna-high read-only review found no additional concrete blocker in the eight validation adapters. This preliminary review is not final implementation acceptance.

Twelve stable source files pass Roslyn syntax-only parsing. All six original PartCart roots (Total, DeliveryFee, Apply, Preview, PreviewProfile and Quote) retain identical syntax bodies. These static checks do not replace compilation, differential execution, source-purity tests or player builds.

## Diagnostic A

Local artifacts: `S06D2B1L1D/diagnostic-a-20261104-130405267/`.

Unity exited **1** at compilation with CS0246 in the projection's ledger helper: `ScopedSupplyLedger` needed its existing containing type qualification, `ScopedMarketReadSet.ScopedSupplyLedger`. No test assertions executed. Root verified all **2,183 frozen source hashes unchanged** after the run. The launcher persisted its actual exit code and timestamps in `exit.txt`.

After this failed run, the query author corrected that reference and two Total unit-branch read-order defects: used-unit purchases no longer unconditionally compute a new-unit count, and invalid/empty position selections short-circuit before position resolution. Static diff checks pass; runtime verification of these changes remains pending.

## Diagnostic B

Local artifacts: `S06D2B1L1D/diagnostic-b-20261104-130703320/`.

Unity exited **1** at compilation, before assertions: the projection was missing its checked operation-scope Owner accessor, its block-check call used a concrete-catalog overload with a typed reader, and the checker used ErrorStage instead of the request error DTO's Stage field. All **2,183 frozen hashes remained unchanged** after execution. The fixes retain the existing authoritative typed installed-build resolver; no frozen concrete-input helper is edited. Further runtime evidence remains pending.

## Diagnostic C

Local artifacts: `S06D2B1L1D/diagnostic-c-20261104-131150972/`.

Unity compiled and exited **1** after **3,609 assertions: 3,607 PASS / 2 FAIL**. The runner stopped at its first FeeOnly differential case: the legitimate-case helper supplied `validateBlocks=true` to every mode, causing the correctly guarded FeeOnly query to return an API rejection; the checker then dereferenced the absent mode result. This is a checker setup/runner failure, not evidence that FeeOnly passed. The remaining runtime matrix did not execute and the intentional final OPEN gate was not reached.

All **2,183 frozen source hashes remained unchanged**. A default-symbol Roslyn parse of the new Editor checker has zero declarations and zero errors; this proves conditional exclusion only, not a player build. The checker is being corrected to pass legitimate per-purpose options and retain later-case diagnostics rather than abort on a missing slot. The inspection expected-value path must also compare the raw authoritative inspection through an independent field mapping rather than the new candidate snapshot constructor.

## Diagnostic D

Local artifacts: `S06D2B1L1D/diagnostic-d-20261104-131632541/`.

Unity compiled and exited **1** after the current runner completed **4,273 assertions: 4,267 PASS / 6 FAIL**, with no runner exception. All **2,183 frozen hashes remained unchanged**. Current physical inspection comparisons use independent raw authoritative results and pass their executed field/array/warning/mass checks.

Two failures expose the same real Fee null-row discrepancy: an explicitly constructed NullReferenceException has different runtime message punctuation from the legacy implicit field dereference. Root changed the candidate to trigger the equivalent implicit dereference rather than hardcode an exception message; verification is pending. Three failures are unfulfilled fixture prerequisites (an actual held-supply reservation and two ready proof-cache certificates). The sixth is the deliberate final OPEN assertion. Partial-stock coverage also reports OPEN because the chosen authored part has only one required unit. These are unfinished tests, not waived gates: the fixtures must establish their prerequisites before their behavior can be credited.

## Diagnostic E

Local artifacts: `S06D2B1L1D/diagnostic-e-20261104-175432667/`.

Unity exited **1** at compilation with CS0266 in a newly added checker mutation: Math.Max used double literals while assigning remaining condition to a float field. No assertions or performance samples executed. All **2,183 frozen source hashes remained unchanged**. Correcting the fixture literals to float is required before crediting any of the expanded tests.

The provenance design amendment is independently reviewed and committed as `9d767fd`. Production results now name their selected observations `ReadProvenance`; this is diagnostic same-turn data, not an exhaustive read set or future cache/action authority. Functional, source-purity, fresh-evaluation, four-mode and final implementation gates remain unchanged.

## Diagnostic F — intentionally stopped, incomplete

Local artifacts: `S06D2B1L1D/diagnostic-f-20261104-175651460/`. The launcher was exec session **71896**, Unity PID **61684**, started **2026-11-04T17:56:52.1193536Z**. Root repeatedly re-observed the live session and active/responding process. At approximately eighteen minutes, root intentionally stopped only the PID after verifying its isolated batch/project/method command line. The parent is terminal with actual **exit -1**, completed **2026-11-04T18:14:39.5737971Z**. `intentional-stop.txt` records the decision; no final checker trace exists and no assertion or measurement from this attempt is credited. Post-stop verification confirms all **2,183 frozen source hashes unchanged**.

The source included the expanded business-context matrix, repaired stock/proof fixtures, fresh evaluations, independent inspection data, and descriptive performance measurements. The benchmark is bounded: eleven series with one warmup and seven measured calls each, including eight full unassisted probes. Source review also identified an unnecessary test prerequisite: the proof fixture exhausts WarmSteps through the entire product/model fitment layout even though its required ready content token becomes available before that work. Because the trace was buffered, no current-stage claim is possible. Root stopped the incomplete diagnostic to narrow that fixture to its actual certificate prerequisite and add phase/series log markers, rather than assume the long run proved completion or a specific hotspot. The next full diagnostic must execute those corrected tests.

## Diagnostic G — completed with failures

Local artifacts: `S06D2B1L1D/diagnostic-g-20261104-182140953/`. Launcher exec session **24748**, Unity PID **69384**, started **2026-11-04T18:21:41.6950485Z** and completed **2026-11-04T18:46:19.1101134Z**, actual exit **1**. Final trace: **5,063 assertions / 5,033 PASS / 30 FAIL**, no runner exception. Root verified all **2,183 frozen source hashes unchanged** after execution.

Failure disposition: fifteen null-owner expectations used an explicitly constructed NullReferenceException rather than the native frozen dereference message; four assertions exposed the real Total captured-null-source parameter mismatch (`rows` versus frozen `source`); one business fixture bought a spare after assigning a job and was correctly blocked; two physical expected results used raw invalid cash instead of the preview's private sentinel; six reservation source/ref assertions mixed oracle reads into the candidate profile; one dealer retry expected one proof hit instead of the two preserved callback passes; one assertion is the deliberate incomplete-coverage gate. The business fixture failure aborted its candidate context matrix, so that matrix is unproven. These were corrected in working source/checker before H2; they are not waived failures.

Root also briefly sampled managed stack names through the isolated batch's existing Mono debugger, then resumed/detached without invoking or changing game data. The .NET Core host cannot run that bundled legacy debugger; a .NET Framework child host with the matching bundled Cecil assembly connected successfully. The stack is retained as `managed-stack-1.txt`; it exposes waiting service threads and zero frames for the remaining native-active threads, with no useful DragLab hot frame. This is inconclusive and does not identify a CPU cause. Cleanup's redundant Dispose reported an already-closed socket after successful resume/detach; the test subsequently advanced phases. No performance acceptance can be based on this sampled run without an untouched measurement rerun.

## H and H2 focused diagnostics

H (`diagnostic-h-20261104-185826674/`) exited **1** at compilation: a new fixture captured an out parameter in two lambdas (CS1628). No runtime evidence was produced; all 2,183 source hashes remained unchanged. Root changed those lambdas to use the acquired local identity while returning the same out value.

H2 (`diagnostic-h2-20261104-190158384/`, launcher **6827**, PID **58272**) ran `guards,input,clock,scope,proof,perf` without debugger sampling. Actual exit **1**, **4,349 assertions / 4,347 PASS / 2 deliberate incomplete-suite failures**, no other failed assertion or runner exception. All **2,183 frozen hashes remained unchanged**. This verifies the selected functional fixes and injected/trusted clock boundaries; it does not execute or accept the whole L1D matrix. Subset routing is explicitly fail-closed and the full final run remains mandatory.

The same clean fixture has **6,238 stock rows**, **9,294 authored definitions**, and the actual `starter-hatch` car. Each series has one warmup and seven measured calls:

| Editor operation | H2 median ms | H2 maximum ms |
|---|---:|---:|
| TotalOnly | 1,156.5418 | 1,174.8840 |
| FeeOnly | 1,155.6723 | 1,182.4323 |
| PhysicalOnly, current/proposed without race probe | 14.5035 | 14.7906 |
| Combined | 2,337.5670 | 2,375.6346 |
| Total with sale validation | 1,360.1392 | 1,393.0871 |
| Total with Move scratch | 1,156.7839 | 1,189.8986 |
| Physical with unassisted probe | 397.1790 | 403.5587 |

The per-thread allocation API returned zero even for a deliberate 65,536-byte allocation. H2 correctly records allocation values as **NA-counter-calibration-failed**, not zero allocation. G's earlier uncalibrated zero values must not be used as memory evidence. All these are descriptive Editor samples, not native/device or frame-budget acceptance.

Source review identifies quadratic candidate-ledger initialization: every source row requested a full SnapshotStock positions scan and linear reverse group lookups despite already being visited in order. Independent Luna-high approved only reference-group registration plus direct same-row overlay reads; the finite scope is committed as `020e335`, with pin-history clarification `911c0a7`. The medium implementer verified pre-edit SHA `717FE5B0071B2C642DD0C9C9A3B26560FC8DE25EF81403863527AC622F1C8E0A` and delivered post-edit SHA `EF711095EC3068F5D0580E0167C7F0651A691F81B5183A300EF48194CAE1321C`. No after-performance, constructor parity or full regression evidence exists yet. Other stock snapshots, positions, price/hold rules and public APIs remain outside that edit scope.

## Remaining gates

The runner retains an OPEN/failure until all required malformed-state/no-heal, changed-block and final source-closure gates are complete. Focused H2 validates the optional closed-allowlist phase selector and clock success/missing/throwing-provider cases; subsets deliberately fail checkpoint acceptance and cannot replace the final complete run. The independent physical ownership/raw fluid/source-reference graph patch is applied but has not yet executed. Existing C1 raw DTO helpers remain unchanged independent comparators.

On 2026-11-05 UTC the Luna-high reviewer gave code-only GO for the delivered ledger optimization (`EF711095...`): first null-row dereference, first-seen reference-group order, duplicate-reference reuse, distinct alias groups and same-reference overlays are preserved. Constructor parity tests and a clean identical after benchmark remain pending; code review is not runtime acceptance.

Still required: physical ownership and candidate business matrix reruns, constructor parity and prior L1B/C1 regressions, duplicate positions/offers, changed-block readiness success/rejection/unprepared/validation-disabled cases, and reached malformed/no-heal closure checks. Final source/oracle integrity, full differential run, independent Luna-high implementation review, Windows build and implementation commit remain pending. No Android, native-frame-time, visual acceptance, global no-JSON, full S06 or S07–S14 completion is claimed.

## Diagnostic I — checker compile correction

Run `diagnostic-i-20261105-024653392` exited 1 before checks: the new constructor parity helper used an unqualified nested `ScopedSupplyLedger` type (CS0246). Root qualified it as `ScopedMarketReadSet.ScopedSupplyLedger`. All 2,183 source hashes were unchanged during execution. No runtime/performance evidence is credited to I.

Diagnostic I2 (`diagnostic-i2-20261105-024810653`) also ended before checks (exit 1): four constructor-suite call sites passed a `List<string>` to an array-only helper. Root changed that checker helper parameter to `IEnumerable<string>`; its one traversal and oracle logic are unchanged. All 2,183 frozen hashes matched. No runtime/performance evidence is credited.

## Production closure source review — 2026-11-05 UTC

The Luna-high reviewer traced Total sale pricing, typed reservation matching, stock/reservation/inventory/setup/listing/ownership validation and reserved-business validation. No actionable production bug, runtime JSON encode/decode, profile/catalogue mirror or owner mutation was found in those typed paths. Legacy JSON helpers remain outside the typed call graph. Clock invocation and separate mode failure/output handling received code-only GO. This does not replace full runtime checks, six-root pin verification, final exact-source review or a player build.

## Diagnostic I3 — clean after benchmark, not checkpoint acceptance

`diagnostic-i3-20261105-024901802` exited 1 at 2026-11-05T02:55:17.9058644Z: 4,381 assertions, 4,378 PASS and 3 FAIL. One is the new ledger fixture's positive-stock prerequisite (it bounded to the first three rows before selecting a stocked row); two are the deliberate diagnostic-only/incomplete-checkpoint gates. No runner exception occurred. All 2,183 frozen source hashes matched after execution. The new input failure-boundary and existing selected functional checks otherwise pass. The constructor suite returned at that guard, so its unexecuted cases are not credited.

Identical benchmark fixture: 6,238 stock rows, 9,294 authored definitions, starter-hatch, one warmup and seven samples, no debugger:

| Editor operation | H2 median ms | I3 median ms | I3 maximum ms |
|---|---:|---:|---:|
| TotalOnly | 1156.5418 | 27.1209 | 53.2896 |
| FeeOnly | 1155.6723 | 42.9739 | 67.5802 |
| PhysicalOnly, no race probe | 14.5035 | 15.0237 | 15.4186 |
| Combined | 2337.5670 | 97.4877 | 123.3197 |
| Total, sale validation | 1360.1392 | 253.7740 | 284.3363 |
| Total, Move scratch | 1156.7839 | 29.5511 | 69.7018 |
| Physical, unassisted probe | 397.1790 | 403.9763 | 410.9003 |

The constructor optimization materially removes the measured quadratic cost. Sale validation and the physical race probe remain substantial separate costs; no broader source optimization is implied. Active-reservation construction performance has not been accepted. Allocation counters still fail calibration and remain NA. These descriptive Editor samples do not establish native/device/frame-time acceptance or activate any query caller.

The fixture clone was checked and does preserve repeated references through its copy map; no topology repair is required. The duplicate-row case will assert that directly. The medium implementer is correcting the positive-stock fixture and adding explicit source/index/reference preservation and independent quantity-delta checks before a rerun.

The remaining-vectors checker artifact SHA `27CB966BF99D4D9CF0E0491DA54A6BC6ACA3E3E36C2DC38DC32C4F38E719F142` has Luna-high checker-only integration GO. Its malformed sale fixtures reach pure legacy validation (no Ensure), and exact TotalRow/0 rejection is appropriate. Prepared-ready/incomplete block probes use independent frozen controls and deliberately fail OPEN if actual authored candidates cannot supply them; no gate is waived. The patch is not applied while J is live. Root also reverified all six existing PartCart method syntax declarations byte-for-byte equal to HEAD after newline normalization (`implementation-static/six-roots-current.txt`).

## Diagnostic J — constructor coverage reached, business fixture corrected next

`diagnostic-j-20261105-025917961` exited 1 at 2026-11-05T03:10:59.0069912Z: 383 assertions, 367 PASS / 16 FAIL, no runner exception. All 2,183 source hashes matched. Twelve business assertions were blocked at TotalSetup by querying the job-reserved car; a thirteenth stale-payload control used the ordinary rather than independently decoded baseline. One stock fixture assumed there was an unstocked equivalent alias, but actual generated rows contain every product alias. Two explicit incomplete-suite gates remain. Other reached constructor/error/hold/overlay/source/reference/delta checks pass; the absent alias fallback case is not credited.

Root applied the Luna-high reviewed remaining block/duplicate/malformed vectors, preserving existing phase timing markers and correcting patch-format prefixes only. The reviewed business query-target patch now adds a real second car before assigning the job; original job IDs/content controls remain intact. The medium alias fixture uses a copy with one actual alias omitted from stock (catalogue/specifications/units unchanged), and stale-payload now uses the already independently verified decoded fixture. Editor-enabled Roslyn parsing finds 94 methods and zero syntax errors. Runtime checks remain pending; this is not accepted implementation.

After integration, Luna-high reviewed the actual remaining/alias/stale checker sections and found no new blocker or assertion weakening. Missing prepared-ready/incomplete controls must retain failing OPENs. The business patch routes only queries to the second real car; reservation content/import helpers retain the original job car. Full K is running, so no source edits or new acceptance are credited.

## Full diagnostic K — complete run with nine unresolved failures

`diagnostic-k-20261105-031448086` exited 1 at 2026-11-05T03:50:25.5841836Z: **5,572 assertions, 5,563 PASS / 9 FAIL**, no runner exception. All 2,183 source hashes matched. The constructor suite now reaches and passes all bounded cases, including actual omitted-alias fallback, row reversal, repeated references, holds, parent overlays, ordered raw quantity deltas and source/reference/index preservation. Duplicate offers/positions, prepared-ready blocks and chosen malformed/no-heal vectors pass. The guarded clock/input/proof/freshness and frozen valuation phases complete.

Unresolved failures:

- Two explicit Proposed physical-output comparisons fail their combined independent comparison; exact fields are not yet known.
- Two business preservation checks fail (hash-matched Total and decoded 4 ULP); value comparisons otherwise reach their intended branches. Diagnostic buckets are required before a production change.
- Two unprepared-block checks incorrectly expected a row error; the approved contract and producer correctly use TotalPostpass/-2.
- No one-row prepared-incomplete block exists in the probed authored fixture. This remains failing OPEN until a real moved-required-part fixture independently proves readiness-enabled rejection and readiness-disabled success.
- The 5 ULP business case correctly fails in both frozen and typed results, but its helper incorrectly hardcodes expected legacy success. The 4/5 ULP control must supply its independent expected Boolean.
- The final full-checkpoint OPEN deliberately fails.

K medians (descriptive Editor samples): Total 52.2278 ms, Fee 30.5645 ms, Physical 14.3165 ms, Combined 101.1456 ms; sale validation 247.6149 ms, Move Total 24.7532 ms, unassisted probe 412.0105 ms. Allocation remains NA-counter-calibration-failed. The separate identical clean H2/I3 comparison is retained as the primary before/after measurement.

After terminal/hash verification, root applied Luna-high-reviewed physical and business diagnostic buckets, diagnostic-only physical selector, and actual moved-part/block readiness controls. It also corrected the 5 ULP expected-result argument using the existing frozen 4/5 ULP control. These checker changes await compilation/runtime verification. They do not weaken the existing comparisons, activate callers or close the checkpoint.

## Targeted diagnostic L — physical mismatch isolated

`diagnostic-l-20261105-035200501` exited 1 at 2026-11-05T03:53:07.5357327Z: 31 assertions, 27 PASS / 4 FAIL. Two failures reproduce Proposed physical component snapshots; two are deliberate subset/incomplete gates. All 2,183 hashes matched. Current snapshots pass. Proposed build basics, raw fuel/fluids and the full independent CarInspection mapping pass. Every reported component difference is solely `CartApplyPartSnapshot.StorageId` (39 bound components); identity emissions/values and other raw PartSnapshot fields pass.

The expected Proposed component records currently come through legacy Preview's JSON clone/Ensure boundary. Investigate actual source/candidate/legacy null-versus-empty StorageId values before changing the producer or expected-value mapping. The no-heal contract forbids silently normalizing or skipping that field. An independent frozen raw Apply on a literal fixture may be the appropriate full-record authority; numerical legacy inspection remains a separate oracle. No production correction is inferred yet. Targeted M business diagnostics are next on unchanged frozen sources.

## Targeted diagnostic M — real derived-cache write isolated

`diagnostic-m-20261105-035414249` exited 1 at 2026-11-05T04:00:44.0415389Z: **271 assertions, 267 PASS / 4 FAIL**; no runner exception; all 2,183 source hashes matched. The 5 ULP expected-result correction now passes. Two failures are the explicit subset/incomplete gates. Both functional failures have precisely one false bucket: source reference graph stability. Profile/catalogue values, market/catalogue indexes, rows, typed request/context, result ownership and defensive arrays are all true; canonical source text has no difference. Added references are TireCondition[] x1 for hash-matched Total and x2 for decoded 4 ULP.

Source inspection locates `[NonSerialized] ComponentCondition.tireView`, lazily assigned by the legacy `tires` property when the canonical four TireConditions have array runtime type EngineElement[]. Validation reaches that getter. This is an actual derived-cache source write and must not be hidden by excluding nonserialized fields from ownership checks. A query-only validation-routing amendment is under review; public condition/part validation and frozen oracle bodies should remain unchanged. The full reached closure also includes dealer-part and vehicle-listing validation, so coverage must include those cold tire views rather than fix only the two owned-car fixtures. No production edit is authorized by these diagnostics alone.

Independent review recommends sourcing full Proposed raw part records from frozen raw C1 Apply on a literal clone, retaining the old JSON preview only as a separate numerical/serialization control. Two additional checker artifacts preserve full-field equality and fill a confirmed dictionary-key/value traversal hole in the source graph collector; both remain under review before integration.


## Installed component preview diagnosis

N compiled only and exited 1. The integrated checker helpers had been placed after the Editor guard. They were moved into the Editor partial class. Both Editor and player syntax checks pass.

N2 ran 48 assertions with 38 passes and 10 failures. All 2,183 source hashes matched after the run. The proposed preview for a real NewSet install was missing its virtual component. The candidate had 38 components and frozen raw C1 had 39. The existing external-ID read deliberately excludes newly created parts. BuildFacts now distinguishes a private virtual identity from an existing ID and reads the virtual component from the existing working set without marking source parts for editing.

N3 ran 48 assertions with 39 passes and 9 failures. All 2,183 source hashes matched. The installed component is present and the virtual identity assertion passes. The remaining physical comparison failures arose from the added legacy JSON full-record control. In addition to StorageId, the old JSON preview converts null member definition IDs to empty strings. The checker records this representation difference separately. Exact raw C1 component equality, legacy numerical and build parity, slot order, and the explicit virtual identity remain required. N4 verifies the revised checker.

The reviewed scope for routing cold tire validation is committed as 746e42a. It covers owned parts, dealer stock, engine offers, vehicle listings, first-starter disclosure and loose tire valuation. The query-only routing has scoped Luna-high code approval.

N4 exited 1 on its two deliberate incomplete-suite gates. All 42 functional assertions passed, including full raw records for both original Proposed requests and the real installed NewSet with a virtual component identity. All 2,183 frozen source hashes matched after execution. This is focused preview verification. The full four-purpose suite and prior regressions remain open.

## Targeted diagnostic M2

`diagnostic-m2-20261105-124502083` exited 1 at 2026-11-05T12:53:20.1790155Z with **290 functional passes and two deliberate incomplete-suite failures**. All 2,183 frozen source hashes matched after execution. The hash-matched and decoded 4 ULP business quotes passed exact result and source-graph checks, including the tire cache references that changed in M. The validation-proof checks also passed. The dedicated cold owned, dealer, engine-offer and starter-listing fixtures are a separate run.

Descriptive Editor medians were 46.0970 ms for Total, 50.0894 ms for Fee, 14.6995 ms for Physical, 104.0681 ms for Combined, 253.1411 ms for sale validation, 40.7330 ms for Move and 402.1357 ms for the unassisted probe. The allocation counter did not calibrate. These samples do not establish device or frame performance.

## Cold tire and historical preview checks

`diagnostic-tire1-20261110-145009842` compiled and exited 1 with 29 passes and ten failures, including two deliberate incomplete-suite gates. Both starter listing controls passed. The raw fixture buy installed a new set with no members before the old transaction normalization would run. Both quote paths stopped at the exact same four-member validation error and never reached the intended loose-sale, dealer or engine-offer conditions. The fixture now removes an actual fitted set into storage and checks the disposable baseline with legacy ownership validation before quoting.

`diagnostic-tire2-20261110-150132701` compiled and stopped at the phase selector because the new historical phase was absent from the selector allowlist. The following run used the corrected selector.

`diagnostic-tire3-20261110-150228481` completed with **219 functional passes and two deliberate incomplete-suite failures**. All 2,183 frozen source hashes matched. The candidate reproduced all 29 historical preview vectors in their original fixture progression. It preserved source values, references, catalogue and market indexes, request state and Unity RNG. The selected runs observed zero runtime JSON calls or gameplay ID creation. The cold and warm owned/dealer tire controls passed exact quote checks, the malformed engine offer failed at its own component guard, and the two starter disclosure outcomes matched the independent legacy controls. The targeted run is separate from the full four-purpose suite.

## Fitted-state guard and source audit

`diagnostic-fitted1-20261110-151001920` exited 1 at 2026-11-10T15:32:56.2287824Z on two deliberate incomplete-suite gates, with **1,092 functional passes** and all 2,183 frozen source hashes unchanged. The four-purpose vectors and all 29 historical scenarios passed again. The unprepared block errors match at TotalPostpass, and removing an actual required fitted part produces the expected readiness failure when block validation is enabled. A detached engine and a chassis emptied through actual part removals preserve concrete Current and Proposed results, including an explicit empty component sequence. Authored petrol and diesel cars reach all 14 concrete member types, including the tire's consumed-life failure override. Malformed members, absent and partial piston arrays, absent tires, a dangling fitted binding, and missing or invalid wet-clutch fluid fail before inspection can fill missing values. No source repairs or partial physical outputs were observed.

The independent Roslyn graph bound 422 Unity source files and 307 references against the frozen fitted run. Its 16,119 conservative edges include an authored-JSON load behind the simulation's non-fitted-catalogue fallback. The typed resolver sets `hasInstalledParts` and supplies a non-null component list, even for an empty chassis. The integrated query also checks these facts before entering `PrepareCar`. No other JSON edge was found in that conservative graph. The graph retains interface, delegate and framework dispatch records for review, so this result is scoped source evidence rather than a whole-program guarantee.

## Mode isolation and block-read order

`diagnostic-isolation1-20261110-153318073` exited 1 at 2026-11-10T15:36:20.1179432Z with 180 passes, one functional fixture failure and two deliberate incomplete-suite failures. All 2,183 hashes matched. The artificial cash-limit case changed its test price before independent catalogue pairing, which the fixture contract correctly rejected. The other cases passed, including two actual block targets in both row orders.

`diagnostic-isolation2-20261110-153705896` exited 1 at 2026-11-10T15:38:58.7949142Z with **114 functional passes and one deliberate subset failure**. All 2,183 hashes matched. The cash-limit fixture now changes prices only inside the paired private catalogues and reaches the expected Physical row rejection while Total and Fee succeed. Total sale and Fee selected-row failures have separate errors and suppress their partial data. The two actual block targets are resolved once each in row order. The test traces show Fee and Physical following Total, no unrelated calculation for empty or sale-only Physical, zero block work when validation is disabled, and actual simulation advancement on a requested probe.

The full matrix checks for open fixture prerequisites instead of an unconditional failure marker. The complete matrix, prerequisite regressions, Windows player build and final independent review have separate evidence below.

## Final four-purpose matrix

`diagnostic-full-final-20261110-153939930` exited 0 at 2026-11-10T16:23:05.9376113Z with **6,032 passes, zero failures, no open fixture prerequisites and no runner exception**. All 2,183 frozen source hashes matched. The reviewed source digests and closure boundaries are in the [implementation review](../../docs/save-refactor/S06D2B1L1D_IMPLEMENTATION_REVIEW.md). The prerequisite regressions and Windows build followed on the same frozen source.

The final Editor medians were 53.6251 ms Total, 27.8817 ms Fee, 15.4701 ms Physical and 102.5436 ms Combined. Sale validation took 262.5266 ms, Move 22.1742 ms and the unassisted probe 407.7952 ms. Each series used seven timed samples after one warmup. The allocation counter again did not calibrate. These are same-thread descriptive measurements on a disposable fixture. The earlier H2/I3 comparison retains the controlled stock-ledger speedup baseline. Native frame time, device performance and caller activation require later evidence.

## Prerequisites and build

All seven Unity runs exited 0 using the same 2,183-path source manifest, SHA-256 `9102261885EE80DACF3B3A78E91B83F39BB00BC7DC8D64C7A52A9ED7B473EDCE`. Each run reported zero source changes.

| Final run | Evidence |
| --- | --- |
| Full typed query | 6,032 checks passed. Trace SHA-256 `528544BA5DD61A0079C7F439D96156392F5750A7948D274094EEB70DA77115E7`. |
| C1 raw Apply | 1,175 checks passed with zero open prerequisites. |
| C1 malformed tires | 27 checks passed with zero open prerequisites. |
| Earlier shared mechanics and parts browser | 219,335 checks passed. The earlier 219,338 run had the same 688 named assertions. Its extra three checks came from additional browser-pending polling iterations. |
| Frozen legacy query reference | 785 checks passed. The old source-purity divergences are retained as legacy evidence. The typed historical replay separately passed all 29 cases. |
| R1 reserved-build values | 7,730 checks passed with an empty runner-error file. |
| Windows player | The development build reported success. `DragLab.exe` SHA-256 `437691663C5FB21231524F4886E60A10B1841F13E42FBBC93EE39FBD827930CD`. The fresh 4,157,952-byte `Assembly-CSharp.dll` SHA-256 is `B72F67F4616D4C6FC72DF36B5885BD649DBEACCC105499A362CBC3A4CC9C4F02`. |

The Windows build used the player-only build entry point. The accepted scope is the dormant query and its shared validation seams. Live caller conversion and native or Android performance remain separate gates.
