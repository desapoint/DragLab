# Query validation of cold tire views

Diagnostic M found that two typed sale queries added one or two nonserialized tire-view arrays to source conditions. Saved values, indexes, request and reservation context, and result ownership were stable. The legacy `ComponentCondition.tires` getter caches an array when the canonical four tires are held in an `EngineElement[]`. The query must preserve the original cache reference.

Use a shared internal helper in `OrderedCartQueryProjection.cs`. Classify only arrays of exactly four TireConditions whose runtime type is not TireCondition[]. For these shapes, existing typed PartInstance or ComponentCondition copies can run the original validators on private data. For direct reads, construct a four-reference local view. For all other shapes use the original getter or validator, including malformed shapes that throw before creating a cache. Copies hold at most one reached part and its four members at a time. The query uses typed fields and the existing synchronous ownership boundary.

| File | Allowed edit |
| --- | --- |
| MechanicsOwnership.cs | Add optional part validation and tire reader callbacks to ValidateForQuoteCore and ValidateCoreTyped. Select them only from ValidateForQuoteTyped. Pass the same callbacks through both quote attempts. Use them at the existing owned part validation and individual tire enumeration points and forward them to SharedInventory and PartsMarket. |
| SharedInventory.cs | Thread the optional callbacks through Validate(PlayerProfile, HashSet<string>, bool, ICartCatalogRead) and ValidateCore. Invoke at the existing dealer part validation and tire enumeration points. |
| PartsMarket.cs | Add an optional part validator to Validate(PlayerProfile, ICartCatalogRead), invoked at the existing engine offer part validation point. A malformed engine offer can reach a tire-backed condition here. |
| VehicleListings.cs | Add optional condition and disclosure validators to ValidateCore, selected only from ValidateForQuery. Preserve both disclosure calls on the error path and the original listing and part guard order. |
| VehicleCollection.cs | Add an internal VehicleOffer method that makes a shallow validation view with a caller-owned parts list. |
| VehicleInspection.cs | Add ValidateForQuery. Delegate null offers, null parts lists and nonstarter offers to existing Validate. For starter offers, call existing Validate with an empty private parts window for the header and flag checks. Visit original parts in order through a one-element window, making a private copy only for the reached tire shape. Return the first original validation error. Reuse the window. |
| Valuation.cs | Add an optional part reader to DisplayLooseTotalCore, selected only from the ICartCatalogRead overload of DisplayLooseTotal. Read the private tire part at the existing PartValue call after the definition and price checks. |
| OrderedCartQueryProjection.cs | Add the shared typed tire helper. The BuildFacts correction separately resolves newly installed virtual components through the existing virtual lookup. |

Public entry methods, PartInstance and ComponentCondition leaves, pricing, normalization and frozen oracle files retain their current bodies. Optional callbacks default to the existing paths. The disclosure window preserves the original Any order and stops after the first failing part. Repeated header reads operate on the same values during the synchronous query. No profile, market, or catalogue mirror is retained.

Verify the actual owned tire and sold tire cases with cold and populated views. Exercise dealer validation and retry, normal and malformed engine offers, and real starter and ordinary listings. Verify malformed array and earlier guard errors against independent legacy fixtures. The Editor checker may read the private tireView field without calling its getter. Require exact source values and references, zero runtime JSON and identity work, and separate sale-validation timing.

The four-reference view substitutes only at existing direct tire-read points. Validation still calls the original validator. The Luna-high review approved this bounded routing scope before the production edit.

## Source pins before the tire routing edit

- `MechanicsContracts.cs` `565697FE4DC81390E56AE4A518458C67D48A4D7BAD0724A3658D535FBC2A4934`
- `MechanicsOwnership.cs` `D361C4719DC26F843FAAE785090216EF845A7F20D8016370E8D118FF74EC5001`
- `SharedInventory.cs` `35EE42F754F6556F697C37D2F8426735E06D3826ED4EBC6C2096E50116AF3977`
- `PartsMarket.cs` `F6ADD4547D7AE3AAD09C9E9ED7575A4EF2280409C9DBEC1EEE185461E2036ED1`
- `VehicleCollection.cs` `FB46544D163148798CEC3759782D7219D0D4C64F73F9997D7358811D9D9EA65A`
- `VehicleListings.cs` `F6D3922CC04071B1711AAC3F0EA7E867BC496853496B11783A6E82F425E3EF7A`
- `VehicleInspection.cs` `5D27ABC7ADA04228150F61FFF2A6AE6F7F2DFAD7647BBE0D65279E29E400D700`
- `Valuation.cs` `5F5F300588900F64B507283C7CCFFFDB81F8F62564AD321F213B909E687C1846`
- `OrderedCartQueryProjection.cs` `C8271C5E870BD04C3182DCB666DDB79F6FC459CEC6C16BBEE3B265886C53530F`
