# Performance (milestone 2, optimisation)

What was measured, what was changed, and how we know the results did not change. Every number here is **observed** in
this container (4 CPU cores, Linux, .NET SDK 10.0.113, Release build). Nobody can run the games here, so nothing in this
file was checked in a game. Michael's saves were only read: the harness copies them to a temp folder first and writes
only there. The SHA-256 of `data/saves/*` is unchanged (`48b28c5c`, `8a8ad45d`, `0eb0694d`, `87828fcd`).

## How to measure

```
dotnet run -c Release --project tools/DSCollection.Perf                  # timings (all benchmarks)
dotnet run -c Release --project tools/DSCollection.Perf -- --filter write --runs 30 --json out.json
dotnet run -c Release --project tools/DSCollection.Perf -- --dump behaviour.txt   # behaviour record, see below
```

`tools/DSCollection.Perf` is a small harness, without BenchmarkDotNet. Each benchmark makes one first call in the process
(reported as "cold"), then 3 warm-up calls, then 20 measured calls. Each call is timed with a Stopwatch. Allocations are
counted per call in two ways:

- with `GC.GetAllocatedBytesForCurrentThread` (the calling thread only);
- with `GC.GetTotalAllocatedBytes(precise: true)` (the whole process). This column is needed because opening a save now
  decrypts its entries on several threads.

The tool is not in `DSCollection.slnx`, so it does not slow down the normal build. It only references `DSCollection.Core`.

| Benchmark | What it runs |
|---|---|
| `names.load.*` | `new DsrItemNames()` / `new Ds2ItemNames()` / `new Ds3ItemNames()` (Smithbox row-name JSON, Michael's DS2-in-DS3 TSVs) |
| `catalog.load` | `ItemCatalog.Load()` (data/items/master-items.tsv + conversions) |
| `names.lookup.100k` | 100,000 decode/describe/name lookups across the three games |
| `open.*` | `DsrSaveFile.Open` / `Ds2SaveFile.Open` / `Ds3SaveFile.Open`: read the file, BND4, MD5 check and decrypt of every entry |
| `read.slots.*` | every slot of an already opened file through the game's reader (reader and name tables built once) |
| `read.full.*` | `MigrationSaves.Read`: new reader with its own name tables + open + every slot (what the migrator and tests call) |
| `startingclass.*` | `MigrationSaves.StartingClass` of the target slot (opens the save) |
| `plan.*` | `Migrator.Import` + `Migrator.Plan`: MIKEBTC (DSR slot 4) into the Bonfire Collection save, and all 36 importable A->B plans |
| `write.*` | the real writers on copies of the saves, with all their own checks: DS3 slot 1 into DSR, MIKEBTC into DS2, DS3 vanilla and DS3 Bonfire Collection |

## Results

Medians in ms, each the mean of two interleaved passes (before, after, before, after) on the same machine. The container
is noisy: medians move by about 10-30 % between passes. The "before" build is a copy of the repository taken before any
change, with the same harness compiled against it.

| Benchmark | Before median (ms) | After median (ms) | Speed-up | Before alloc/op (thread / process) | After alloc/op (thread / process) |
|---|---:|---:|---:|---|---|
| names.load.dsr | 3.16 | 0.02 | 127x | 480.7 KB / 480.7 KB | 9.0 KB / 9.1 KB |
| names.load.ds2 | 3.11 | 0.01 | 219x | 424.5 KB / 424.6 KB | 8.1 KB / 8.1 KB |
| names.load.ds3 | 5.57 | 0.02 | 226x | 1.24 MB / 1.24 MB | 14.2 KB / 14.3 KB |
| catalog.load | 11.27 | 10.89 | 1.0x | 6.52 MB / 6.52 MB | 6.52 MB / 6.52 MB |
| names.lookup.100k | 4.19 | 4.18 | 1.0x | 3.05 MB / 3.05 MB | 3.05 MB / 3.05 MB |
| open.dsr | 21.82 | 7.04 | 3.1x | 25.29 MB / 25.29 MB | 5.33 MB / 8.28 MB |
| open.ds2 | 35.07 | 12.94 | 2.7x | 42.65 MB / 42.65 MB | 9.38 MB / 16.06 MB |
| open.ds3 | 45.10 | 13.28 | 3.4x | 54.47 MB / 54.47 MB | 11.17 MB / 18.02 MB |
| open.ds3bc | 44.58 | 11.92 | 3.7x | 54.47 MB / 54.47 MB | 11.11 MB / 17.79 MB |
| read.slots.dsr | 0.51 | 0.83 | see note | 42.4 KB / 42.4 KB | 42.4 KB / 42.4 KB |
| read.slots.ds2 | 0.13 | 0.14 | 1.0x | 65.7 KB / 65.7 KB | 65.7 KB / 65.7 KB |
| read.slots.ds3 | 0.72 | 1.27 | see note | 88.1 KB / 88.1 KB | 88.1 KB / 88.2 KB |
| read.slots.ds3bc | 0.59 | 1.12 | see note | 61.6 KB / 61.7 KB | 61.6 KB / 61.7 KB |
| read.full.dsr | 19.31 | 8.69 | 2.2x | 25.87 MB / 25.87 MB | 5.37 MB / 8.39 MB |
| read.full.ds2 | 30.60 | 13.09 | 2.3x | 43.12 MB / 43.12 MB | 9.87 MB / 15.92 MB |
| read.full.ds3 | 37.72 | 12.75 | 3.0x | 55.87 MB / 55.87 MB | 11.71 MB / 18.00 MB |
| read.full.ds3bc | 38.37 | 11.69 | 3.3x | 55.85 MB / 55.85 MB | 11.38 MB / 17.98 MB |
| startingclass.dsr | 17.20 | 5.00 | 3.4x | 25.83 MB / 25.83 MB | 5.47 MB / 8.36 MB |
| startingclass.ds2 | 29.03 | 10.76 | 2.7x | 42.64 MB / 42.64 MB | 9.73 MB / 15.95 MB |
| startingclass.ds3 | 32.95 | 10.75 | 3.1x | 54.46 MB / 54.46 MB | 11.20 MB / 17.81 MB |
| startingclass.ds3bc | 34.88 | 12.31 | 2.8x | 54.46 MB / 54.46 MB | 11.73 MB / 17.76 MB |
| plan.dsr4-to-ds3bc | 0.51 | 0.66 | noise | 159.3 KB / 159.4 KB | 159.3 KB / 159.4 KB |
| plan.all-36 | 13.76 | 14.60 | noise | 2.99 MB / 2.99 MB | 2.99 MB / 2.99 MB |
| write.ds3-1-to-dsr | 89.28 | 24.01 | 3.7x | 139.22 MB / 139.22 MB | 17.60 MB / 23.17 MB |
| write.dsr4-to-ds2 | 130.32 | 62.19 | 2.1x | 133.36 MB / 133.36 MB | 43.92 MB / 55.76 MB |
| write.dsr4-to-ds3 | 108.15 | 48.26 | 2.2x | 133.99 MB / 133.99 MB | 37.46 MB / 49.59 MB |
| write.dsr4-to-ds3bc | 114.07 | 45.90 | 2.5x | 133.91 MB / 133.91 MB | 36.33 MB / 49.42 MB |
| write.default-ctor.dsr4-to-ds3bc | 110.88 | 39.51 | 2.8x | 133.91 MB / 133.91 MB | 36.38 MB / 49.40 MB |

Notes on the table:

- **`read.slots.*` and `plan.*`: no real change.** None of the slot parsing or planning code was changed. In the
  full passes these rows came out 0.1-0.5 ms slower. Four more interleaved A/B runs of `read.slots` (300 calls each) gave:
  - DSR: 0.61-1.08 ms before, 0.60-0.65 ms after;
  - DS2: 0.18-0.29 ms before, 0.18-0.20 ms after;
  - DS3: 0.62-0.97 ms before, 0.63-0.96 ms after;
  - DS3 Bonfire Collection: 0.29-0.77 ms before, 0.57-0.73 ms after.

  So the differences are within the container's noise (observed). One cause I could not rule out is the thread-pool
  workers from the parallel decryption still running for a moment after an open (inferred, not proved). Either way it is
  under a millisecond, against 10-30 ms saved on every open.
- **Cold (first call in a process):**
  - `open.ds3`: 45-53 ms before, 14-17 ms after.
  - `write.dsr4-to-ds3`: 357-377 ms before, 132-214 ms after.
  - `names.load.dsr`: 16-17 ms before, about 21 ms after. The JSON parse is the same; the extra time is the cache's key
    and lock code being compiled on first use (inferred).
- **Process allocations are higher than thread allocations after the change.** The worker threads allocate the decrypted
  entries; the main thread no longer does.

### Whole-program numbers

| What | Before | After |
|---|---|---|
| `dotnet test DSCollection.slnx` (125 tests, Debug), as reported by `dotnet test` | 3 m 21 s (twice) | 1 m 33 s to 1 m 42 s (three runs) |
| `dsc show <save> --json`, wall time per run, median of 7 (Release, DRAKS0005 / DS2SOFS0000 / DS30000 / BonfireCollection) | 301 / 293 / 323 / 327 ms | 302 / 292 / 322 / 297 ms |

**`dsc show` is not faster.** One run of the CLI opens one save and is dominated by .NET start-up and JIT compilation.
A trace of `dsc show DS30000.sl2 --json` (`dotnet-trace`) showed:

- about 65 % of `Main` as unmanaged time (the JIT);
- about 25 % in System.Text.Json building its reflection metadata on the first serialisation.

I tried source-generated JSON metadata. The output was byte-identical, but the wall time did not change (the generated
code still has to be compiled), so I reverted it.

A ReadyToRun publish (`dotnet publish src/dsc -c Release -r linux-x64 -p:PublishReadyToRun=true`, done in a scratch
folder) gave 231-296 ms per run with byte-identical output. That is about 50 ms less than the normal build. It changes how
the launcher is packaged, so it is a recommendation for Michael, **not applied**.

## What was hot (before)

Observed with `dotnet-trace` CPU sampling of the harness:

1. **Decryption through SoulsFormats' `SL2Decryptor.DecryptSL2File`**
   (vendor/SoulsFormatsNEXT/SoulsFormats/Utilities/Cryptography/SL2Decryptor.cs, `CryptoStream` -> `MemoryStream` -> `ToArray`):
   - each entry was copied about four times while the MemoryStream grew;
   - a decryptor was left for the finalizer (`SafeEvpCipherCtxHandle.ReleaseHandle` was 10-37 % of the write traces).

   About 37 MB of the 54 MB allocated per DS3 open came from this.
2. **MD5 of every entry**: about 14 ms for a 9 MB DS3 save. The check is required: the containers' `Problems` report a bad MD5.
3. **The same work done over and over:**
   - `BND4.Read` copies every entry out of the file buffer; it ran twice per DS3 open (plus `BND4Reader`) and up to five
     times per DSR write;
   - every `new XxxSaveReader()` / `new XxxSaveWriter()` re-parsed the row-name JSON. `MigrationSaves.Read` does this on
     every call, and so do the writers' default constructors.
4. **Per-byte loops in the writers' "nothing else changed" proofs:**
   - DSR and DS2 walked the whole file byte by byte and ran a LINQ `Any` for every changed byte (about 390,000 for each re-encrypted
     DSR entry);
   - `Ds3ByteEditor.VerifyOnlyRecordedChanges` called `MapOriginal` (a loop over the insertions) for each of the slot's
     786,448 bytes. It was 15 % of a DS3 write.
5. **`Ds2SaveContainer.Locate`**: two whole-file `IndexOf` scans per entry, 23 entries, done for both the input and the
   output. It was about 25 % of a DS2 write.

## What changed

The shared code now lives in `src/DSCollection.Core/Common/`; all of it is `internal`. No public signature changed, and
`WritePlan.cs` was not touched. Files outside `Common/`, `Games/*` and `Migration/ItemCatalog.cs` were not edited, and
the `dsc` CLI is unchanged.

| File | Change |
|---|---|
| `Common/Sl2Crypto.cs` (new) | One copy of the entry crypto for all three games: MD5 check, one-shot `Aes.DecryptCbc` / `EncryptCbc` (same AES-128-CBC, no padding mode, so the same bytes), and `HashAndDecryptAll`, which hashes and decrypts the entries in parallel. The results come back in file order, and a failing entry's own exception is rethrown unwrapped, so callers report exactly what their sequential loops did. It replaces the three hand-written encrypt routines (`DsrSaveContainer.Encrypt`, `Ds2SaveContainer.Encrypt`, `Ds3SaveFile.EncryptEntry`; their own argument checks are kept) and the three MD5 comparisons. |
| `Common/Bnd4Entries.cs` (new) | The BND4 entries without copying them. `BND4.Read` = `BND4.ReadHeader` + `GetBytes(DataOffset, CompressedSize)` per entry (vendor `BND4.cs`, `BinderFileHeader.ReadFileData`). `BND4Reader` runs the same `ReadHeader`, so for uncompressed in-range entries the bytes are exactly `raw[DataOffset..+CompressedSize]` and are handed out as slices. If any entry is compressed or out of range, it falls back to `BND4.Read` itself (same results, same exceptions). Used by all three `Parse` methods, `Ds2SaveContainer.Locate` and `DsrSaveContainer.Parse`. |
| `Common/ByteDiff.cs` (new) | Vectorised "count the differing bytes outside these ranges" and "next differing byte" helpers (`CommonPrefixLength`). They give exactly the counts and first offsets of the loops they replace. |
| `Common/Sl2Io.cs` (new) | The shared read-only, share-friendly file read (five copies before) and the BND4 magic check (three copies). |
| `Common/RowNameCache.cs` (new) | Process-wide cache of the name tables. The key is the folder, the file paths, and each file's size and modification time, so a changed file is still reloaded. The tables are loaded once and never written after loading. |
| `Common/RepoPaths.cs` (new) | One `FindUp` (walk up from the app and current folders), with the file/folder rule each of the five former copies used. |
| `Games/{Dsr,Ds2,Ds3}/*SaveFile.cs` | `Parse` uses `Bnd4Entries` + `HashAndDecryptAll`; the problem messages and their order are unchanged. |
| `Games/Dsr/DsrSaveCrypto.cs`, `DsrSaveContainer.cs`, `Games/Ds2/Ds2SaveContainer.cs` | Crypto through `Sl2Crypto`. `Locate` runs its per-entry scans in parallel and reports them in order (same problems). The unused `Ds2SaveContainer.HashOk` was removed. |
| `Games/{Dsr,Ds2,Ds3}/*ItemNames.cs` | Tables come from `RowNameCache`; the load code and its first-wins merge order are unchanged. |
| `Games/Dsr/DsrSaveWriter.cs` | The outside-the-entries diff uses `ByteDiff.CountOutside`. `Verify` reuses the input it already parsed, instead of decrypting the same bytes again; every edit goes to a clone, so that object is never changed. It parses the output from the bytes it just re-read, instead of reading the file from disk a second time. |
| `Games/Ds2/Ds2SaveWriter.cs` | `ByteDiff` in `RegionsOk` and in the raw-file diff; the original loop is kept for the impossible unequal-length case. The re-read of the input (to check it did not change on disk) and of the output are kept on purpose. |
| `Games/Ds3/Ds3ByteEditor.cs` | `VerifyOnlyRecordedChanges` compares runs of constant shift with span compares and fills the coverage map per range. Its result (first differing byte, the counts) is the same as the per-byte walk; the reasoning is in the code comment. `MapOriginal` is unchanged and still used by the writer. |
| `Games/Ds3/Ds3SaveWriter.cs` | `Verify` reads the input bytes through an internal span view (`Ds3SaveFile.RawSpan`) instead of a 9 MB copy. |
| `Migration/ItemCatalog.cs`, `Games/Ds3/Ds3SaveReader.cs` | `FindUp` delegates to `RepoPaths`. |

Considered and **not done**:

- **Decrypting only the entries that are needed.** Every container reports a bad MD5 or length prefix for every entry in
  `Problems`. The readers copy `Problems` into every character's warnings, and the writers refuse on them. `dsc show`,
  the readers and the writers' verification also touch every entry. Only `StartingClass` would gain. Making `Problems`
  lazy would change when those checks run, so I left it.
- **Dropping the writers' deliberate re-reads and re-checks** (the DS2 input-unchanged check, every re-read of the output,
  the full output parse). They are the safety proofs the milestone rules ask for, so they stay.
- **`FrozenDictionary` for the name tables.** I measured it: lookups were about 13 % faster, but building it made the first
  load in a process (the case for `dsc show`) about 13 ms slower. Plain dictionaries are used.
- **Source-generated JSON for `dsc show --json`.** It gave no measurable gain, as described above.
- **ArrayPool buffers for the 4-9 MB file reads.** The traces show the file read and first touch of fresh memory as the
  largest remaining cost of an open. Pooled buffers would need clear ownership rules for arrays that the save objects keep,
  so this is left as a possible next step.

## Proof that the results did not change

Every check below is **observed**. "Before" is the untouched copy of the repository, built and run the same way.

1. **`dsc show` output is byte-identical**, compared with `cmp`:
   - JSON and text, for all four saves, in both Debug and Release;
   - `--json --slot N` for N = 0-6, and `--json --game dsr|ds2|ds3` (wrong-key cases included), on all four saves,
     including the exit codes.

   The report has no timing fields.
2. **Tests: `dotnet test DSCollection.slnx` gives 125 passed, 0 failed, 0 skipped.** `dotnet build` gives 0 errors, and
   the only warnings are the vendored SoulsFormats' own.
3. **Every migration in docs/milestone2-results.md produces byte-identical output.**
   - The writers keep each entry's original IV, so the outputs are deterministic and no decrypted-entry comparison was
     needed.
   - All 117 `.sl2` files the end-to-end tests write under `scratch/migrations` have the same SHA-256 before and after:
     - 36 A->B and 36 back files;
     - 42 chain files (A->B->C->A);
     - 3 progress files.
   - `results.json` is byte-identical.
   - Re-running the old build's tests gave the same 117 hashes again.
   - No `.rejected` file was left.
4. **A behaviour dump was compared byte for byte: 2,511 lines, identical** (`--dump`, `tools/DSCollection.Perf/Equivalence.cs`).
   - Inputs are each save as it is plus five damaged copies of it:
     - one ciphertext byte flipped;
     - one MD5 byte flipped;
     - the file cut in half;
     - an entry header pointing past the end of the file (this takes the `BND4.Read` fallback and DSR's fixed-geometry
       path);
     - an entry flagged compressed (the fallback again).

     Each save is also opened with the other two games' openers (wrong key).
   - For each input it records:
     - the container `Problems`, or the exception type and message;
     - the SHA-256 of every decrypted entry (this shows the one-shot AES gives the same plaintext as the CryptoStream);
     - the DS3 entry locations;
     - every slot as the reader returns it (JSON), or the reader's exception.
   - For every migration it also records:
     - the plan;
     - the full `WriteResult` (Ok, ChangedEntries, every Check, Problem and Warning text);
     - the output's SHA-256;
     - the back plan and the back write.
   - The same plans were also written into the damaged targets, so the writers' refusal messages are compared too.
5. **Michael's saves are untouched:** the SHA-256 of `data/saves/*` and of the copies in `scratch/migrations/inputs` is
   the same as before.

Not proved, **inferred**: behaviour on inputs unlike any tested above. The reasoning for those cases is in the code
comments of `Bnd4Entries`, `Sl2Crypto.HashAndDecryptAll`, `ByteDiff` and `Ds3ByteEditor.CompareRun`. Nothing here changes
what the games see: the written bytes are the same bytes as before, so the "needs in-game check" list in
docs/milestone2-results.md is unchanged.
