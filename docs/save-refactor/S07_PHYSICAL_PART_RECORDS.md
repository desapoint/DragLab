# S07 physical part records

The schema 4 `part_hardware`, `part_conditions` and `part_members` rows preserve the physical part graph used by checkout. One part keeps the same ID when it moves between an installed slot, inventory and a used-dealer listing. A member has its own persistent ID and a concrete type. The exact column order and SQL types are defined by the [reviewed DDL fixture](../../tools/fixtures/save-refactor-s07/004-checkout-authority.sql).

## Capture and restore

- `TypedPartRecord.CaptureHardware` captures one part's identity, physical location, nullable owned-list order and raw storage, owner and slot values. A dealer root has no owned-list order and stays in inventory location. A fitted part carries its real owner and slot.
- `CaptureCondition` captures aggregate wear, failure, service, thermal and history values. A presence bit preserves an absent member array versus an existing empty array. The optional clutch values appear or are absent as a group. A present clutch with default values still has a distinct representation.
- `CaptureMembers` captures the current member sequence. `TypedPartMemberRecord` also supports an individual loose member with null part ID and order. The explicit 14-type registry is the one defined by the DDL. Fault compatibility uses the existing `EngineElements.FaultAllowed` rule for that concrete type. The member preserves its own definition ID, which may be null.
- `Restore` reconstructs a part and its condition from their keyed rows and fills the member array by dense stored order. It requires one identity per member and matching parent IDs. It produces detached domain objects. The hardware order is returned separately for insertion into the owning collection.

`FLOAT` state is stored as sign-extended signed 32-bit IEEE bits in INTEGER, and `DOUBLE` state as signed 64-bit IEEE bits in INTEGER. Exact bit conversion preserves signed zero and the last bits of individual histories. Text fields preserve SQL NULL, empty strings, and UTF-8 with embedded NUL when the source permits those values.

Tires keep individual fields for failure, cause, temperature, slip energy, distance, contact work, consumed life and running time in their member rows. The part condition retains its own stored values independently. Reading a physical part performs structural checks on the row shapes, paired fields, keys, types and bounds. Authored fitment, membership requirements for a specific hardware part, ownership relationships and whole-profile validation are enforced when these records are integrated.

The codec accepts validated objects on the owner thread and produces immutable `TypedStateRecord` inputs. It performs no component allocation through gameplay factories, value normalization or identity regeneration. Capture and restore depend on the supplied rows and never require a profile, catalog or dealer scan. Dealer and loose-unit wrappers, owner binding and placement rows, transactional hydration and checkout are separate checkpoints.

## Implementation evidence

The Unity 6000.6.4f1 run `reports/save-refactor/S07PHYSICAL/diagnostic-physical-part-20261201-185122727` passed 59 physical part assertions and the 148 active-tune regression assertions. The focused suite checked all 14 explicit type tags, concrete fault compatibility, raw floating-point bits, nullable fields, immutable capture, malformed row and identity guards, and ordered reconstruction. It reproduced independent canonical hashes for hardware, condition and loose tires. The bundled SQLite 3.54.0 test applied the real 001–003 SQL and the exact isolated 004 DDL in memory. A four-tire pack round-tripped with byte-exact row hashes, embedded NUL keys, reversed row retrieval and parent delete cascades. The isolated Python and Windows-native DDL probes also passed.

The Windows development build succeeded. Its before and after source manifests cover the same 2,265 paths and both have SHA-256 `8EA1CF15D3832398BD7147903E8511C8BF03997B2AA43924859A6CDC6371ABD7`. The executable SHA-256 is `437691663C5FB21231524F4886E60A10B1841F13E42FBBC93EE39FBD827930CD`. Its managed assembly SHA-256 is `78F367CF98A6141652939DAB17F405925A8A72AF8729068F53B66BD4EB01F5A1`.

Independent high review verified the final source, canonical digests, SQL fixture, Editor receipts, manifest and Windows artifact checksums. Review approved the physical part codecs for the local checkpoint.
