# S07 market stock and cart hold records

The [reviewed schema 4 DDL](../../tools/fixtures/save-refactor-s07/004-checkout-authority.sql) defines three market tables and four cart hold tables. These records keep the facts needed to distinguish current units, older reservations and express purchases. Stored quantities, seeds, authored product aliases and selected positions stay exact.

## Seeded market and stock

- `parts_commerce_epoch` preserves the signed seed, current generation, guarantee at refresh and completed runs. Applying the record verifies the seed and generation against the retained vehicle-market state before publication. The four parts-market scalars and the vehicle completed-run counter are the only fields applied by this codec.
- `new_part_stock` preserves current and initial stock, the express delivery percentage and discovery history. The stable key is the generation and stock order. Scoped reads retain signed 64-bit order values. Full shelf reconstruction requires the dense source order of the managed stock list.
- `new_part_aliases` preserves each authored definition ID and its position in its stock group. Full shelf reconstruction requires dense positions and one or more aliases per group, with each exact definition ID occurring once per generation. Authored product equivalence stays with the existing market validation.

Engine offers, lookup index ownership, market generation, and buying and selling rules stay with the existing market state and checkout owners.

## Cart holds

The optional header preserves owner, creation race, expiry race and the hold's generation. An absent header with zero child rows represents the absence of a hold. A present hold has at least one line and an expiry exactly nine completions after creation. Restoration preserves the hold's recorded state after expiry. The existing activity rule includes the ninth completion.

The three child tables preserve all six line actions and their raw fields, each position token in order, and each supply reservation in order. Nullable draft text and position tokens preserve SQL NULL, empty strings and embedded NUL. The hold car ID and shelf and supply definition IDs must be nonempty. The destination is a raw signed 32-bit value. Checkout validates whether the destination is usable. Supply preserves duplicate definition rows, older generations and zero quantities. Reconstruction rejects orphaned rows, gaps, duplicates of stored order keys, future generations and a creation race later than the current completed-run count.

INTEGER singleton keys use invariant decimal spelling. Composite INTEGER keys use the ordered, named typed field framing shared with other integrity records. Structural reconstruction is separate from catalogue validation or publication to a live player. No scope requires a profile clone or runtime JSON.

## Implementation evidence

The final Unity 6000.6.4f1 run `reports/save-refactor/S07MARKETHOLD/diagnostic-market-hold-20261202-000433516` passed 49 focused checks and 59 ownership regressions. The focused cases verify all seven independent canonical digests, signed seeds and ordinals, each cart action, reversed row inputs, local corruption checks, and the real ninth-race activity rule. They preserve expired rows, historical and zero-unit supply, and raw draft positions and destinations. Bundled SQLite 3.54.0 round-tripped all seven row kinds using the real 001–003 SQL and the exact isolated 004 fixture. Both standalone DDL probes also passed.

The first focused run exposed a duplicate alias ordinal in the SQL test data. A corrected run passed 48 focused checks, 59 ownership regressions and the Windows build. The final run additionally tests duplicate definition IDs and ordinal collisions in independent fixtures. Before and after manifests for the final tests and Windows build cover the same 2,277 paths with SHA-256 `CF650C0C374D09BF17CFAA8240684464F2034E67344E757CAED7062FCD14D578`. The Windows executable SHA-256 is `437691663C5FB21231524F4886E60A10B1841F13E42FBBC93EE39FBD827930CD`. The managed assembly SHA-256 is `1F5DF14FCA29FA7EA7980008D63B4CEEF83390706A02A76EF788B2A6BA515752`.

Independent high review verified the exact field layouts, fixture digest, canonical rows, source manifest, terminal checks and build. Review approved the codec checkpoint.
