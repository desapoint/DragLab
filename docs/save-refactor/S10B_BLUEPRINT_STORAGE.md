# S10b saved blueprint storage proposal

Baseline `eb2a76a`. The completed setup comparison copies the selected build and chosen inventory. The load command still needs a durable proof of the exact blueprint that the player reviewed. Each blueprint has its own identity and survives sale or replacement of the car used to create it.

## Current source and authority decision

Read-only inspection of the schema-6 save in `reports/player-fixtures/s10a-live-setup-20261212-175340-203` confirmed that `state_records` has a root `savedSetups` pointer, a header keyed by setup identity and a pointer to an empty parts collection for the one Tune-only blueprint in this fixture. The header contains the name, vehicle definition, scope and complete inline tune with 75 JSON fields. `StateRows` defines the populated parts collection as ordered child rows and retains wheel and tire corner arrays inside each part payload. A worker proof based on that layout would need to translate all relevant cold payload values, including these arrays and optional AWD values, and compare the same effective representation used by the owner thread. A receipt that identifies only the save revision would leave gaps when a same-revision blueprint value changes.

The cold-row approach would require encoding the blueprint during command preparation or retaining a parallel proof through load, ordinary writes, setup edits and reset. Use a typed saved blueprint family in a selected schema-7 migration. The setup-load command can compare the authenticated rows and their canonical hashes by setup ID. The existing typed tune byte format carries the full tune and optional AWD state. Extract its value encoding for reuse while keeping the active-tune table, row identity, byte format and existing hashes intact.

## Proposed rows

| Table | Identity and values |
| --- | --- |
| `saved_setup_blueprints` | Setup ID, unique list ordinal, name, vehicle definition ID, scope, tune value version and tune bytes. The setup identity does not depend on a car or engine owner. |
| `saved_setup_parts` | Setup ID and part ordinal, exact slot token and definition ID, and two independently nullable counts for the wheel and tire collections. A null count represents a null collection, zero represents an empty collection and four mandates the four child rows. Keep the exact order of parts in each setup. |
| `saved_setup_fitments` | Setup ID, part ordinal, fitment kind, and corner index from 0 through 3. Each row contains the exact corner definition ID. |

Use `STRICT, WITHOUT ROWID` and parent foreign keys with cascading deletion. Read a blueprint in its exact stored order and reject missing or duplicate rows, ordinal gaps, orphaned children and a corner shape inconsistent with the parent. Preserve each effective null, empty or four-corner collection according to the authenticated schema-6 decoder and current `SavedSetups.Validate` contract. Record corners front-left, front-right, rear-left, rear-right. Store scopes as `Engine = 0`, `WholeCar = 1`, `TuneOnly = 2`. Use a unique setup ID and ordinal and keep equal names independent. Use the existing C# domain name validation so Unicode length and whitespace rules stay consistent. Save and Rename retain their current input normalization. Migration keeps the effective persisted title and exact accepted slot spelling, including numeric enum tokens.

Persist the complete tune, including legacy ranks, helper flags and zero sentinels. Preserve both absent and present-but-unconfigured AWD. Version 1 accepts the existing 261-byte and 319-byte payload shapes. Bound reads to those sizes in both normal and scoped SQL before materializing tune blobs. Retain raw enum and float values supported by the existing blueprint validator. Hardware resolution and clamps remain part of preview and load. Engine loads use only `AssemblyOperations.EngineAdjustments`; Whole car and Tune only use `Tune.ApplyAdjustments` against the current car.

Register the new families with typed capture, hashes, validation and integrity calculation. Make them the sole current-format source for saved blueprints. Remove the `savedSetups` root and cold descendants from schema 7 and reject any competing copy on read. Materialize the typed rows before validating profile ownership. Use the legacy selected writer only as a bridge for Save, Rename and Delete until their commands are converted. Migration preserves blueprint identities and positions. Delete removes the blueprint and its children and compacts the remaining ordinals in their relative order while leaving car and inventory records intact.

## Selected-format handoff

Migrate the exact authenticated schema-6 predecessor on the current selected save path. Follow the existing archive, authenticated candidate, durable authority and interrupted-handoff rules. Migrate from the effective schema-6 values without normalizing, clamping or rebuilding the blueprint. Strip only its cold record family and reauthenticate the candidate. Keep commit, ledger revision, reset generation, settings, receipts, market state, resources and all other ownership values exact. Later normal writes and resets create schema 7. Refuse an older candidate or backup once the newer authority is established, and refuse future schema before mutation.

Review every common selected-format dispatch in capture, creation, backup, recovery, reset, checkout, Tune Apply and rebuild. Include version classification, the selected save-family suffix list, typed table registration, integrity and cold projection rules, archive and candidate recovery, backup scheduling and the version fences on all active scoped writes. Admit the new version only where the writer has a valid selected-format proof. Keep older-format data readers required for the migration chain and existing development fixtures behind their existing entry points.

## Dependencies for the later load command

The blueprint rows are read dependencies. Use the ordered scoped part transition for removals and set and unit fits. `CheckoutOwnerDeltas` projects the exact `owner_slot_bindings.binding_order` and the corresponding `installed_slots` projection. The checkout physical delta machinery projects `components`, `part_hardware`, `part_conditions`, `part_members` and `loose_part_units`. Preserve the selected car’s mounted engine identity. Engine-slot parts name that actual assembly as their physical owner, and installed bindings follow the selected car’s flattened view.

| Dependency | Scoped command use |
| --- | --- |
| Selected marker, car and engine identities, mount, garage assignment and paint | Authenticate the owner and admission gates. Keep existing selection, placement, assignment and paint. |
| Current tune, fitted and reusable hardware and units | Verify exact cuts of the accepted state and recompute owned selection. Apply only the final tune and physical row deltas. |
| Car fuel, typed fluids, rebuild state and unsettled runs | Verify the actual resources and command fences without changing them. |
| Cash, reputation, market epoch and product aliases, stocked and express allocations, affected durable holds | Recompute the accepted prices and availability using the shared supply primitives. Charge once, update the affected `new_part_stock` rows and retain active reservations. |

The selected marker, residual car identity, garage assignment and fuel still have cold sources. Reuse Tune Apply’s authenticated bounded read-only dependency proof for selection and garage assignment. At the load-command contract review, prove the exact fuel before-image with a bounded authenticated read of its current cold representation or add the typed fuel prerequisite. Confirm the live fuel values at admission and publication. Keep these reads separate from blueprint authority, and avoid introducing JSON serialization, cold writes or a full profile decode for the load. The remaining cold read dependencies stay on the ordered typed-state cleanup.

Only write a part, member, placement or stock row if it changed. The final bounded tune writes the selected car’s `owner_active_tunes` row, including the rank projection. Preserve the mounted assembly’s stored tune, car paint, fuel, fluids and unrelated ownership. `profile_economy` carries the balance and revision movement. Each successful load records one authenticated operation receipt alongside the exact row deltas. The complete placement and allocation parity still needs isolated domain evidence before the writer is wired to the confirmation.

## Gates before activating the writer

- Build and check the isolated typed value codec and table schema first. Confirm the existing active tune encoding keeps identical bytes, and compare authenticated schema-6 decoded values with the new typed round trip. Keep selected schema-6 authority until the reviewed schema-7 handoff and writer bridge can both ship.
- Prove typed read/write parity for scopes, ordered and empty parts, mixed wheel and tire corners, duplicate names, Unicode and escaped names, and the full tune codec with absent and configured AWD. Prove stable digest and unchanged gameplay data across exact schema-6 migration and reopen.
- Reject duplicate, orphaned, misordered or conflicting cold and typed rows. Test unsupported tune versions, malformed blobs and wrong fitment shapes. Verify canonical row hashes, integrity and foreign keys on primary and backup.
- Repeat the existing handoff interruption boundaries, newer authoritative backup, stale predecessor, incompatible and future database, and reset-generation fences. Verify successful creation, Save, Rename, Delete and reopen on the new authority.
- Revalidate current scoped writers against the selected version before initiating the setup-load operation. The later load command must authenticate the reviewed blueprint and recompute the accepted ordered owned and stocked or express selection under the selected-owner lease. It writes no blueprint rows as part of loading a setup.
