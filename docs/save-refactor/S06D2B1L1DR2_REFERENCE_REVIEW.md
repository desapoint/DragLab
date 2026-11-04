# S06D2B1L1DR2 frozen business reference review

Status: **final R2 reference review: GO for the frozen reference-preparation checkpoint to be locally committed; HOLD for production and full L1D acceptance.** This review covers only the Editor-only frozen business reference and its liveness evidence. It authorizes no Domain/query production edit, caller conversion, or full-profile save clone.

## Reviewed files and pins

| File | SHA-256 |
|---|---|
| `Runtime/LegacyCartQueryBusinessReference.cs` | `EF02978D14D7BDEEDC923BE10F570383708C5EDF84F8128CA3D576C8E34180AC` |
| `Runtime/LegacyCartQueryBusinessReference.cs.meta` | `13FC2F35932D26B7EE981AEDFF69BDB67AF08C2763B5F1121B3FED472C82AFA3` |
| `Runtime/LegacyCartQueryValuationReference.cs` | `C6E3503A7478865AA73A1320F9A17D2D706C65BB2CFBB93C8F227C7085C79E48` |
| `Runtime/CartQueryReferenceChecks.cs` (final checker) | `70BFDC5ABC3F0929FA1808534314581A567EE77519ADF433B41C0C523C1BC5DE` |
| `Runtime/CartQueryReferenceChecks.cs.meta` | `5D78DBE67F1B7298D73907C0DE513126AF6D877336FF2793EC505B380AB48E0A` |
| `Domain/GarageBusiness.cs` (unchanged source) | `DD95ED2C2C957B1E0D40C2491079908E9DC3DD0F595B1969EDA4B8FAC1C7F732` |
| `Domain/SnapshotEquality.cs` (unchanged source) | `A7DBAF5C217A62D950D37646B933F1B23DBCCE6CFABAE20D3A23DD8820FDBA80` |

The helper is enclosed by `#if UNITY_EDITOR` and uses a unique metadata GUID. Its old `SnapshotEquality.Serialized` dependency remains the unchanged, pinned implementation. The helper retains the pre-edit JSON/hash behavior for the frozen oracle; those calls do not authorize JSON in the typed query.

## Copy and route checks

I compared the copied method contents to the unchanged `GarageBusiness.cs` source:

- `Snapshot` (source 82–87, reference 19–24) matches exactly.
- `Contents` (source 88, reference 25) matches exactly.
- `Matches` (source 89, reference 26) matches exactly after the intended visibility change from private to internal.
- `Validate` (source 104–109, reference 27–32) matches exactly after the intended visibility change from public to internal.

The metadata loop, error strings, `Snapshot → exact JSON/decoded fallback` order, job-to-car/engine/parts checks, receipt check, and missing-job reservation check are copied. No assignment, finish, snapshot upgrade, public business method, or equality implementation was changed.

The valuation reference route has one semantic change from the preserved pre-format reference artifact: at line 136, `GarageBusiness.Validate(profile)` now calls `LegacyCartQueryBusinessReference.Validate(profile)`. Comparing the pre-format artifact with the current file after ignoring whitespace showed exactly that one changed line. The source record also retains the earlier whitespace-only normalization history; the current call route is explicit and does not reach the live production business validator.

I recomputed the captured source manifests: all 266 Domain paths and all 28 pre-existing reference paths exist and match their captured hashes (zero missing, zero mismatches). The only prior query-reference route change is the authorized valuation call above; the new business helper and its `.meta` are the intended additions. This confirms that C0/C1/R1 Domain and prior frozen-reference sources remain unchanged.

## Checker expectedness review

The checker preserves the existing `RunCartQueryReferenceLiveness` entry point and its prior Total, reservation, Fee, Apply/Preview, and valuation groups, then calls `CartQueryReferenceBusiness`. The zero-OPEN assertion remains at the end. The only compiler correction after the E506B checker draft was adding `using System.Reflection` for its private-method reflection wrapper; the current 70BFDC hash includes that import. The earlier compile attempts failed in this checker wrapper only; they did not enter runtime liveness or change production sources.

The business fixture uses an actual `GarageBusiness.Assign` job and checks the real car/engine/part bindings. The decoded-fallback fixture copies the authored inactive `spec.awd` value into a disposable starter tune before assignment, runs the global profile validator, and checks an independent newline-prefixed JSON fallback against the resulting contents before the ULP cases. `C0BuildFixture` then verifies copied graph values and alias topology. Each tolerance case forces the hash route to miss, proves exact serialized-text comparison also misses, computes the independent `SnapshotEquality.Serialized` outcome on both live and frozen fixture graphs before calling either matcher, and changes only `oilTemperatureC` by the requested bit-step count. Thus the four-ULP true and five-ULP false results are not inferred from agreement between two matchers.

The receipt controls pin ordering around the same branch: with a valid hash and malformed fallback text, matching remains true and the later duplicate receipt returns the business validation error; with a forced hash miss, malformed fallback decoding errors before the duplicate-receipt check. Invalid business metadata similarly precedes a malformed fallback. The match/validation helpers snapshot profile values, catalog/index/market state, relevant references and identity observations around each call, so their own fixture mutations are not mistaken for source-side effects.

## Static decision and remaining gate

**GO for this static reference-preparation design.** The copied helper and valuation routing are independent of candidate validation and preserve the old JSON-based behavior needed by the oracle.

Final reference-preparation acceptance still requires the root-owned complete liveness rerun: all prior 730 cases plus the business vectors for valid/invalid metadata, hash-match short-circuit with latent malformed fallback, exact-text success after hash miss, decoded fallback/tolerance, mismatch and malformed-payload error, receipt ordering, and metadata-error precedence. The current checker is frozen for that run. Report actual process exit, assertion/OPEN counts, source manifests and Editor/player absence. Until that evidence is independently reviewed and the preparation checkpoint is committed, keep the full L1D production gate closed.

## R2 C runtime result and next bounded diagnostic

R2 C completed with actual process exit 1: **762 PASS, 4 FAIL, 2 OPEN, 0 runner exceptions**. The prior Total, Fee, Apply/Preview and valuation groups passed, as did the new business-match/metadata/receipt/error-order vectors. The three direct failures are the authored decoded-fallback clean-baseline assertion and the dependent four/five ULP coverage; the fourth failure is the required zero-OPEN gate. The two OPEN records explain that no decoded-tolerance fixture was established. This is a fixture prerequisite failure, not evidence that the frozen helper disagrees with the legacy implementation. The post-run source proof found the 2,179-path manifest unchanged, with all 266 Domain and 28 pre-existing reference paths matching; the project Editor/player was absent. The 29 old-preview purity diagnostics remain legacy-only failures as previously recorded.

The bounded diagnostic has now proved the concrete cause: 140 serialized-shape differences, consisting of 39 installed-part `storageId` null-to-empty differences, 100 inherited member `definitionId` null-to-empty differences, and one runtime-array difference at `$.parts[6].condition.elements` (`TireCondition[]` versus `EngineElement[]`). No other field differences were reported. Clutch null and the independently copied AWD fixture matched. This is fixture construction/Unity serialization shape, not a disagreement in the frozen `Matches` helper.

**Limited GO:** make a checker-only, pre-`GarageBusiness.Assign` correction in the disposable positive decoded-fallback fixture. Explicitly author empty strings for only the optional installed-part `storageId` and inherited member `definitionId` values that Unity serializes as empty, and package the same tire-element object references in the serialized `EngineElement[]` runtime shape. Do not read or copy values from the decoded payload. Preserve member/object references, order, IDs, definitions, condition, wear, calibration, resources and all other values. Do not call `Ensure`, heal, replace physical members, or edit production/reference files. Keep an untouched null/default fixture as a negative control demonstrating its observed clean-baseline failure.

The correction must prove by an explicit before/after fixture diff that only those listed optional-string values and the tire array container/runtime type changed. Then run global profile validation and re-establish the independent `SnapshotEquality.Serialized` clean baseline before applying the 4/5 ULP mutations. If the clean baseline still fails, leave decoded tolerance OPEN; do not broaden the fixture edits. After the focused fixture check passes, rerun the complete liveness matrix with the prior Total/Fee/Apply/Preview/valuation groups and all business vectors. Partial or diagnostic-only execution cannot accept R2. Full L1D production remains on hold until the corrected reference-preparation checkpoint is committed and independently accepted.

## Revised fixture implementation review

The released checker `Runtime/CartQueryReferenceChecks.cs` SHA-256 `D3DC6C1AF11CB4D37011D43C3B41FE42A51DB94945FBDD69A867B06ECC3533C8` implements that bounded setup. Its ordinary assigned fixture remains a separate negative control and independently asserts that the decoded fallback is false. The positive fixture starts from a normalized authored starter, copies the authored inactive AWD calibration, and changes only the diagnosed null optional strings and `TireCondition[]` container shape before `GarageBusiness.Assign`; the container copy retains the actual member references and sequence. An identity observation verifies that preparation emits no IDs.

The checker captures a pre-edit typed snapshot, enumerates the exact permitted difference paths, and asserts the observed path set and count match. It separately checks part/member object references, ordering, IDs, condition references, non-null string values, authored AWD copy values, and absence of generated identities. Global `MechanicsOwnership.Validate` runs before assignment. After assignment, the decoded payload must independently match the real contents via `SnapshotEquality.Serialized` before it can feed the 4/5 ULP vectors. Those vectors force a hash miss, prove exact JSON text misses, compute the expected serialized-comparison result independently on both live and frozen graphs, and then verify both old matchers against that expected result. The clone builder also verifies complete typed values and alias topology for its paired graphs. I found no fixture broadening, value borrowed from decoded JSON, production edit, `Ensure`, healing, or expectedness weakening.

**GO for the focused decoded-fixture/liveness execution** with the released checker and matrix (`D3DC6C1AF11CB4D37011D43C3B41FE42A51DB94945FBDD69A867B06ECC3533C8`; matrix SHA-256 `638C45A4183B248A250B1D08D4A7C06E0DDAA97CA05A9F7B52C2016E000AB9A0`). This is an execution authorization only. A clean focused result is required before the complete liveness matrix; neither run alone approves L1D production work.

The focused execution completed with actual process exit 0: **54 PASS, 0 FAIL, 0 OPEN, 0 runner exceptions**. Its 35,533-byte diagnostic report SHA-256 is `D727E911D06D67E38949DB01419C3912612896A63845A480CC0744D037FE0608`. The trace reports 158 permitted fixture paths and 158 actual paths, zero identity emissions, the ordinary raw/default negative control passing, a clean independent decoded baseline, 4 ULP accepted and 5 ULP rejected; the business error-order vectors also passed. After the run, root verified the 2,179-path source manifest, 266 Domain files, 28 prior references and 2,175 non-authorized source paths unchanged, with no project Editor/player present. The reviewed checker remains unchanged. **Focused fixture gate accepted; full R2 liveness is now the required next gate and remains pending.**
## Final R2 evidence review — 2026-11-04

**Decision: GO for local commit of the R2 reference-preparation checkpoint. HOLD for L1D production/caller work and every S06/S07 completion claim.** The GO is limited to the frozen Editor-only reference and its diagnostic; it does not establish candidate query parity, runtime JSON purity, or production readiness.

### Reviewed source and contract

I independently inspected the released helper, the unchanged `GarageBusiness` and `SnapshotEquality` implementations, the valuation route, the checker and the current R2 matrix. The helper is entirely behind `#if UNITY_EDITOR`; its `Snapshot`, `Contents`, `Matches`, and `Validate` bodies preserve the source behavior. The sole valuation-reference routing change reaches the copied `LegacyCartQueryBusinessReference.Validate`. `SnapshotEquality.Serialized` remains the original fallback. I found no production/domain implementation, caller switch, or runtime JSON change in this reference boundary.

The positive decoded-fallback fixture has an explicit permitted-path diff and identity/reference assertions. It starts from authored records, adjusts only the specified optional strings, tire-array container shape, and inactive authored AWD value before assigning the job. It does not source expected values from decoded JSON or change member identities/order/condition. The actual independent serialized baseline is established before the four/five ULP mutations. The ordinary null/default assignment stays an independent negative control. Hash-first short-circuit, exact-text fallback, decoded fallback, exact expected error ordering, malformed decode, metadata precedence and receipt ordering have their own assertions. Source preservation and zero identity emission are checked around the calls.

The current matrix SHA-256 is `693B3400A4F351EBD5EB8758DBB2E673B752337EE79E926453EC29D46C919443`; its final zero-OPEN gate is placed after the appended business vectors. Current source hashes match the supplied freeze: checker `D3DC6C1AF11CB4D37011D43C3B41FE42A51DB94945FBDD69A867B06ECC3533C8`, frozen helper `EF02978D14D7BDEEDC923BE10F570383708C5EDF84F8128CA3D576C8E34180AC`, and valuation reference `C6E3503A7478865AA73A1320F9A17D2D706C65BB2CFBB93C8F227C7085C79E48`. The root's full-source comparison reports all 2,179 frozen F source paths verified against manifest `FA4E619F9695FEA2C8FBEB571C1DADDAFFAA76E669C7C430DE932EA1D5E801D6`; all 266 Domain paths and 28 prior-reference paths match, with only the two authorized prior-reference files changed and the other 2,175 paths unchanged.

### F liveness evidence

The retained F evidence is `reports/save-refactor/S06D2B1/cart-query-reference-20261104-021649176/checks.txt` (135,002 bytes, SHA-256 `549C44379FD2355C27641CC1B11A6A7639B7F273AD8C5D5F735A83152F1B5024`) and its trace/progress record (2,877,547 bytes, SHA-256 `76FCD26B9893912994E3A6DA85FFCAEA458CC724C9A1D19091BF0BD9ABE7ABDF`). The checks end at **785 PASS, 0 FAIL**; the trace has **0 OPEN and 0 runner exceptions**. It includes the prior query-reference groups as well as the business vectors, including the independently accepted 4-ULP case, rejected 5-ULP case, malformed-fallback exception identity, metadata/error precedence and receipt controls. The checker source is the pinned release above.

The **29 separate retained legacy-purity findings** remain material and are not reclassified as passing. They concern old-preview source purity and are outside this frozen-reference liveness gate; they keep any broad no-JSON/purity or full L1D completion claim closed.

### Process and scope limits

`reports/save-refactor/S06D2B1L1DR2/business-reference-f-unity.log` records successful batch shutdown and `Application will exit with return code 0`. This is direct Unity log evidence of its reported exit, **not** a subsequently observed launcher/parent OS exit code: the tool-server reset later lost session `76578`. The root's final status records no Editor or DragLab process, and the F terminal artifacts report completion. Do not describe the launcher exit code as observed. No rerun is required solely to reacquire that lost handle.

This review establishes only technical readiness of the R2 reference-preparation artifact for local commit. It does not accept the user's review of the UI or gameplay, convert the reference into production code, approve runtime JSON manipulation, approve full-profile save clones, complete S06, or authorize advancement into S07. Keep source frozen until the coordinator records the R2 commit.
