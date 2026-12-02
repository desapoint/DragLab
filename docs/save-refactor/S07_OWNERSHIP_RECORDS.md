# S07 part and engine ownership records

These five schema 4 rows connect the existing typed part and member records to inventory, the used dealership and installed owners. The [reviewed DDL](../../tools/fixtures/save-refactor-s07/004-checkout-authority.sql) fixes their keys, column order and types.

| Record | Capture and restore contract |
| --- | --- |
| `loose_part_units` | The wrapper points to one parentless member with the same identity. It keeps its definition, raw storage, price, tire flag and nullable signed 64-bit owned order. A concrete tire must agree with the wrapper flag. The member definition remains independently nullable or empty. A nonempty member definition must agree with the wrapper definition. |
| `parts_dealer_listings` | The selected part or unit has the same nonblank identity as the listing and has a null owned order. A part stays at inventory location while offered for sale. The listing retains the paid price and its own signed 64-bit order. Restoration transfers the supplied detached asset by reference into one dealer wrapper and rejects conflicting or already-owned assets. |
| `owner_slot_bindings` | The canonical key frames the exact owner ID and slot as two ordered TEXT fields. The row retains the exact part ID and binding order. An attached engine's slot can belong to the car's binding list while the physical part is owned by the engine. |
| `car_engine_links` | The car key matches the target car exactly. Applying the row changes only its raw engine assembly link. |
| `engine_placements` | The engine key matches the target engine exactly. Applying the row changes only the raw parent car and storage IDs after both values have been validated. |

An explicit row set represents one asset in one place. The record codecs preserve the exact values and check local consistency. The storage graph will enforce dealer coverage and order uniqueness across assets, reciprocal car and engine links, and agreement with slot and fluid owners at the hydration and checkout boundaries.

## Implementation evidence

The Unity 6000.6.4f1 run `reports/save-refactor/S07OWNERSHIP/diagnostic-ownership-20261201-190130902` passed 59 ownership checks and 59 physical-part regressions using Windows SQLite 3.54.0. It reproduced all five independent canonical row vectors, exercised malformed rows and local ownership checks, and round-tripped every row kind with the real 001–003 SQL and exact isolated 004 DDL. It verified both used listing types, a same-ID unit sale and purchase with rollback, valid foreign keys, and a car binding whose part is physically owned by the attached engine. The Python and bundled native DDL probes also passed.

The first Windows build attempt hit an access violation during Unity's Project Auditor initialization before the build method. The retained `windows-build-retry.log` records the successful retry. The before, pre-retry and after manifests contain the same 2,271 paths and match at SHA-256 `9A73760E2E6AE4A107E65CAD98500FA5CE82BA63A7293E0347C315E006AB3B2F`. The resulting executable SHA-256 is `437691663C5FB21231524F4886E60A10B1841F13E42FBBC93EE39FBD827930CD`. The managed assembly SHA-256 is `E83D2AC0B2C0572AE8020AE2A27D47B8C55C232C25FD9F0A5AB546BB565D8EB9`.

Independent high review verified the exact code, DDL, canonical vectors, terminal results, matching manifests and artifact checksums and approved this codec checkpoint.
