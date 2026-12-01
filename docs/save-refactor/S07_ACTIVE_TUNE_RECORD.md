# S07 active tune record

Schema 4 stores each car's and engine's active `Tune` in `owner_active_tunes`. The typed codec owns one tune payload at a time. It uses the existing BLOB framing and binds to the executable DDL fixture. Callers capture from stable owner-thread state and restore a fresh `Tune` and optional `AwdSpec`. Owner discovery, draft publication, preset history, the saved profile and simulation rules belong to their existing owners. [Schema and hydration contract](S07_SCHEMA4_AUTHORITY.md).

## Row and wire format

The row key is the exact nonempty owner ID. The fields in order are `owner_id` (TEXT, equal to the key), `value_version` (INTEGER, 1) and `value_blob` (BLOB). The row version controls payload decoding. The reader checks the table, field shape, owner key and version before accepting the payload. The mixed SQLite reader can use the 319-byte upper bound directly.

Float values use their exact IEEE-754 32-bit representation in little-endian order. Signed integers and current enum backing integers use little-endian 32-bit values. Boolean and presence tags occupy one byte and accept only 0 or 1. The codec preserves raw numeric state and enum backing values. Gameplay validation and constraints remain the responsibility of the existing load and preparation paths.

The 74 scalar `Tune` fields occupy the first 260 bytes in the order below. Byte 260, using zero-based offsets, identifies whether an `AwdSpec` follows. The total payload is 261 bytes with a null spec and 319 bytes with a present spec. The scalar `awdConfigured` flag and optional object presence are independent.

| Scalar ordinals | Fields in wire order |
| --- | --- |
| 1–9 | `camTimingDegrees`, `driverMassKg`, `payloadMassKg`, `payloadPositionM`, `payloadHeightM`, `launchRpm`, `finalDrive`, `tirePressurePsi`, `shiftRpm` |
| 10–16 | `engineLevel`, `tireLevel`, `weightLevel`, `gearboxLevel`, `exhaustLevel`, `inductionUpgrade`, `blowOffValve` |
| 17–27 | `turboSize`, `boostSetting`, `superchargerPulley`, `controlLevel`, `twoStep`, `launchPreload`, `antiLag`, `limiter`, `twoStepStyle`, `limiterCut`, `twoStepCut` |
| 28–41 | `revLimitRpm`, `wheelDiameter`, `wheelWidth`, `wheelMass`, `frontWheelDiameter`, `rearWheelDiameter`, `frontWheelWidth`, `rearWheelWidth`, `frontTirePressurePsi`, `rearTirePressurePsi`, `coldStart`, `transmissionUpgrade`, `flywheelMass`, `awdConfigured` |
| 42–55 | `frontLeftGrip`, `frontRightGrip`, `rearLeftGrip`, `rearRightGrip`, `partsResolved`, `partLimiterAdjustable`, `partTwoStepAdjustable`, `partShiftLight`, `partShiftLightAdjustable`, `partTuningConfigured`, `partBoostAdjustable`, `partPulleyAdjustable`, `partValveAdjustable`, `partFinalDriveAdjustable` |
| 56–66 | `partTurboSize`, `partFixedBoost`, `partBoostMin`, `partBoostMax`, `partFixedPulley`, `partPulleyMin`, `partPulleyMax`, `partFixedFinalDrive`, `partFinalDriveMin`, `partFinalDriveMax`, `partFixedValve` |
| 67–74 | `shiftLightRpm`, `partGearCapacity`, `partPower`, `partGrip`, `partMass`, `partShift`, `partCapacity`, `partBoost` |

The optional `AwdSpec` stores `mode`, `centerSpeedRatio`, `torqueBiasRatio`, `centerPreloadNm`, `frontBias`, `minimumFront`, `maximumFront`, `primaryFront`, `isolateFailedAxle`, `maximumSecondary`, `responseSeconds`, `slipThreshold`, `preload`, `freeShaftInertiaKgM2`, `freeShaftDragNm` and `freeShaftViscousDrag`, in that order.

## Independent vectors

The fixture uses one-based ordinals, with a separate sequence for the AWD fields. Floats take bits `0x3f000000 + ordinal`, with overrides for float slots at ordinals 1, 2 and 3 of `0x80000000`, `0x00000001` and `0x7fc12345`. Integers take `-1000 - ordinal`, enums take `0x1100 + ordinal` and odd ordinals produce true flags. Python struct and hashlib independently generated these results.

| AWD presence | Bytes | Payload SHA-256 | Canonical row SHA-256 |
| --- | --- | --- | --- |
| Null | 261 | `b2aba68d360ff25299b52b56291a157abc0d77dc841bec2d9e6f1e7ca48c0ada` | `fc28ffb88e46644d3b3b21e040a901de5ac52b1fd04eb7c23bd37643c086e054` |
| Present | 319 | `1c966c82830defe96d686b4a65b475fe31b6031c076b01f7a6eab75cfc0bd2da` | `f8da5d8324e781df37a7c3879c28fe639f6370660afe13aec205ff1995a119ed` |

The canonical row IDs are `car:tune\0\u00e9` and `engine:tune\0\u00e9`, where the escapes denote the embedded NUL and Unicode code point.

## Implementation evidence

The Unity 6000.6.4f1 run `reports/save-refactor/S07TUNE/diagnostic-active-tune-20261201-142351625` passed 148 active tune assertions and all 27 preceding BLOB assertions. It checked both pinned payloads and row hashes, independently changed each of the 90 scalar and AWD fields, exercised all four AWD presence and configuration combinations, and verified ownership and malformed row handling. The bundled SQLite 3.54.0 test applied the real SQL 001–003 files and the exact isolated 004 fixture in memory. It verified exact typed reads for a car and engine, the maximum body size, and the owner delete cascade. The independent Python and bundled native DDL probes also passed.

The Windows development build succeeded on the same 2,257-file source manifest. Before and after manifests both have SHA-256 `82A3B036E8478BEEA4C2F0C8EDC82CCD007A767F8DAC4114B4DF18308D50A296`. The executable SHA-256 is `437691663C5FB21231524F4886E60A10B1841F13E42FBBC93EE39FBD827930CD` and the built managed assembly SHA-256 is `F1D583890D75133A77D01371AB0CAC085702071B04963B3CAB8B6742DDAF27EF`.

Independent high review verified field order and raw bits, malformed cases, native round trips, the final source manifests and the Windows artifacts. It approved this codec for the local checkpoint. Production hydration, migration activation, complete-cart checkout and device validation are later checkpoints.
