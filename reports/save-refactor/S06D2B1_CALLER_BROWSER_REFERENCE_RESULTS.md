# Parts-browser secondary preview reference

Baseline `b5dddf0`. This checkpoint freezes the existing browser comparison as an Editor-only reference and records what happens when an explicit multi-position preview follows a prepared cart. The existing game still uses its live browser implementation. [Browser contract](../../docs/save-refactor/S06D2B1_CALLER_BROWSER_CONTRACT.md).

| Check | Result |
| --- | --- |
| `RunBrowserSecondaryReference` | Unity 6000.6.4f1, exit 0, 30 assertions, zero failures or open cases. |
| `BuildPlayerOnly` | Windows development player built, Unity exit 0. The player assembly contains `NativePartBrowser` and `PartCart`. The frozen browser and its checker entry point are absent. |
| Frozen source | Both runs checked 2,209 paths with zero changes. Manifest SHA-256 `DBB196DFD7B73BB2DA9DF616CD16190C6763CE0B7D0276AAEF11985851729A1E`. |

The fixture uses a real authored starter car and tire product, four fitted positions and zero actual cash. It compares the frozen browser's proposed inspection with independent raw replay and checks the selected position, role, cost, and effective stock and holds.

| Reservation after first preview | Secondary behavior observed |
| --- | --- |
| Exact matching base hold clears | Base replay consumes one of two local units. The two-position preview uses one local and one express unit, with a $5 fee and $95 total. |
| Nonmatching active hold survives | The held unit is unavailable to the secondary row. Replay consumes one local unit, uses express for one and leaves the hold in place. |
| Exact secondary hold survives | Secondary replay uses both held units at zero express surcharge and clears the hold. |
| Prior-generation hold carries stock | Exact base replay consumes its carried unit without decrementing current shelves. Secondary replay consumes both current units. |

Both raw replays reset private preview cash before applying costs. Planned uses the post-cart inspection as its effective reference. Current uses the actual car. The legacy JSON serializer materializes an unused unit object on a dealer part row when it receives the disposable fixture. A positive check records that side effect. The baseline owner remains isolated with exact typed values and reference topology. The typed candidate must preserve the actual owner without serializing or cloning it.

This checkpoint covers the reference and fixtures. Typed browser implementation, native and F8 activation, Android, and responsiveness gates remain pending.
