# S07 SQLite BLOB primitive contract

Baseline `b961fdf`. This checkpoint prepares the exact mixed-row storage primitive for active tunes and checkout intents/results. Schema activation, graph codecs and the payable writer continue in their reviewed checkpoints. [Exact table contract](S07_SCHEMA4_AUTHORITY.md#executable-ddl-checkpoint).

## Managed framing and ownership

Extend `TypedStateValueKind` with `Blob = 3`. Retain the `draglab-record/v1` framing, with existing field kinds 0, 1 and 2 byte-for-byte identical. A BLOB field contains the existing name prefix, kind byte 3, a little-endian unsigned 32-bit length and exact unescaped bytes. Its declared length is independent of NUL. Preserve distinctions among SQL NULL, empty text and an empty BLOB. `CompositeKey` rejects the new BLOB kind and retains its existing behavior for all scalar kinds. The S07 primary keys remain text/integers.

- `TypedStateField.Blob(string name, byte[] value)` owns its input and rejects null through the ordinary type-specific validation. Use the existing `Null` factory for SQL NULL. The field copy and record may share an immutable internal array. `TypedStateRecord.ReadBlob(string name)` and the BLOB returned by `SqlValues()` provide caller-owned bytes. Wrong kind and missing field follow the existing strict typed readers.
- For framing use a read-only span (or an owned copy) and preserve field order; never pass the private array to an arbitrary `Stream` implementation. The SHA covers every BLOB byte. Retain the cached hash, and avoid also retaining the canonical bytestream for BLOB rows. Recreate canonical bytes on explicit request. The scalar-only code path keeps its current caching and hashes.
- Independently generated `probe/key` records contain a single field named `payload`. SHA-256 is `9aaf32173013fe6314797ae49f3c9f9e80323c6d072c9c7b67f37bb3b361b976` for `00 80 ff 00`, `2ea8f7a577b66bd265805c6b7dbb07f3e1509d329e6f8afb5d127076b202d926` for empty BLOB, `e9baf53fdf0c9de4c2e843fecb53438d8f647eb668a2494fe4b56e287b31891b` for SQL NULL and `39a5c6e95f6fbf6ee9b811d4b7d753e5d290c1703aa27d7cf40ffa340cf93bda` for empty text.

## Native storage boundary

- Preserve the existing `SqliteNative.Query` and `Statement.Rows` text interfaces and scalar binding behavior. Teach `Statement.Bind` to bind `byte[]` explicitly via `sqlite3_bind_blob` with a transient SQLite copy. Use `sqlite3_bind_zeroblob(...,0)` for the empty array to force the BLOB storage class.
- Add the separate `SqliteNative.QueryValues(string sql, int maximumBlobBytes, params object[] parameters)` and `Statement.ReadValues(int maximumBlobBytes)` APIs. These return positional `object[]` rows of only `null`, `long`, `string` or `byte[]`. Read the SQLite storage class before calling coercing accessors. Use native int64, strict UTF-8 explicit-length text and byte-exact BLOB accessors. Reject REAL or unsupported storage classes. For actual BLOB storage, read the size and enforce the bound before obtaining the BLOB pointer or allocating a managed buffer. Return an empty array for size zero. Reject a null pointer for nonempty BLOBs and any TEXT, including empty TEXT. Derive the caller-supplied bound from its actual row codec contract. This mechanism adds no cart size restriction.
- Treat native pointers as borrowed until the next SQLite action. Copy data before stepping. Verify negative bounds, exact zero limit behavior and oversize rejection. The integrity/materializer layer will enforce expected per-column storage classes and nullability from its table registry. This checkpoint has no production callers of the mixed reader and leaves version-3 store/migration code untouched.

## Design gate and implementation scope

Approve the exact API and byte framing first. Then keep the managed implementation in `Infrastructure/TypedStateRecord.cs` and `Infrastructure/SqliteNative.cs`, with an Editor-only verifier and metadata. Use the existing scalar golden tests and bundled Windows SQLite. Add literal BLOB/NULL/text vectors, input and output aliasing checks, embedded-NUL and high-bit bytes, signed int64 boundaries, malformed UTF-8 and REAL rejection, native mixed rows, binding reset and maximum-length checks. Exercise the actual Unity Editor and Windows development build on frozen sources before considering the primitive accepted. Android device validation stays in the ordered platform work.

The fixture SQL line endings are pinned in `.gitattributes` so a Windows checkout reproduces the recorded S07 DDL digest.

An independent Python framing probe reproduced all four canonical digests. The bundled Windows SQLite 3.54.0 native probe bound and read a prepared mixed row. It verified a transient copy of the BLOB input, distinct zero-length BLOB and SQL NULL, REAL classification, leading-NUL UTF-8 and signed int64 minimum. Git confirms LF in the fixture index and working copy and the recorded DDL hash. The native probe exercises the library boundary. The new C# implementation needs a separate verified Editor run and Windows build.

Independent high review approved the exact contract and line-ending pin. The reviewed Windows native scalar probe retained ten exact signed 64-bit vectors. The Android arm64 library exports the required symbols. Runtime device verification is still pending.

## Managed implementation evidence

The final isolated run is `reports/save-refactor/S07BLOB/diagnostic-blob-final-20261201-141319775`. Unity Editor 6000.6.4f1 and bundled SQLite 3.54.0 passed 27 BLOB checks. These include the independent canonical vectors, mutable-array ownership, strict native types, zero and exact bounds, and clearing omitted parameters on a reused statement. The existing scalar suite passed 89 checks, including its native SQLite and fluid round trips. Its historical verification file retained the same bytes.

The Windows development build succeeded. The final before and after manifests cover 2,253 paths and match with SHA-256 `70D5AB6AEB9F5A44217B78801C330C3E6852D0FAD3A01F36BBCBCD5026D65F97`. The executable SHA-256 is `437691663C5FB21231524F4886E60A10B1841F13E42FBBC93EE39FBD827930CD` and its managed assembly SHA-256 is `CB55D5E35C11E011E7E5E16EB370A8B1550566FA5E73D5DBB82279EE6EE34843`.

Independent high review verified the final source, terminal test and build results, manifests and artifact hashes and approved this checkpoint. Production checkout and runtime device verification remain separate checkpoints.
