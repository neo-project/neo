# Faun execution fee factor replay for #4815 / #4937

## Code and import

| Run | Neo runtime | Archive tip | Exact stop (UTC) |
| --- | --- | ---: | --- |
| Mainnet baseline | `149b0a842da4431811d1a5565fbf40cfc8f3c985` | 15,543,420 | 2026-12-16 15:29:45 |
| Mainnet simplified | `989039546` | 15,543,420 | 2026-12-17 00:44:16 |
| Testnet baseline | `149b0a842da4431811d1a5565fbf40cfc8f3c985` | 21,567,714 | 2026-12-16 16:49:04 |
| Testnet simplified | `989039546` | 21,567,714 | 2026-12-17 02:07:51 |

The PR's subsequent commit `8c45cce13` changes only a unit test. The baseline and simplified Neo assemblies had SHA-256 hashes `042A10C3EE3EB4BB281241756D3973FA4222D672D93A1EE38D3634D36AE92C4E` and `8564D9F0819A931040A1E75963CF4FC990FAC0E2B9EBF1CE2C74C2E6F041891F`, respectively.

Each node imported the same network-specific `chain.0.acc.zip` from its own empty LevelDB database. The ZIP was hardlinked into each run directory to avoid duplicating the archive. The CLI was built from neo-node exact-stop branch commit `dcdb9b02501c64d6f659df058adb459c88caa2db` with an unrelated local build compatibility edit removing the obsolete `Utility.LogLevel` assignment. It was invoked with `--background --config config.json --db-path Data` and `NEO_IMPORT_STOP_HEIGHT` set to the archive tip. **No `--noverify` option was used**; the CLI's default `verifyImport` was true. The CLI stopped before starting P2P after checking the persisted height and wrote the [stop markers](stops/). The [progress logs](progress/) record persisted heights at 10,000-block intervals.

## State comparison

After all four node processes exited, the [comparison program](compare/Program.cs) opened each completed LevelDB database and enumerated the ordered raw key/value pairs. It compared each key and value byte for byte and computed SHA-256 over 4-byte little-endian key length, key, 4-byte little-endian value length, value for each entry. The program and its build file are included to document the exact comparison. The build file's plugin reference points to the local replay layout.

| Network | Entries | Different entries | Baseline and simplified SHA-256 |
| --- | ---: | ---: | --- |
| Mainnet | 40,563,384 | 0 | `8704D3D818FCE710E1CB823268AF5D560D466C9A9C80D056C358EC7D97CAB974` |
| Testnet | 50,627,857 | 0 | `141B8C330B488EFF07617298B8BD5DDB09BEB530A49A6E896E4A73481A5A9D48` |

See the full [Mainnet comparison](compare-mainnet.txt) and [Testnet comparison](compare-testnet.txt). The comparison finished on 2026-12-17 at 02:14 UTC.

The database comparison establishes identical final persisted key/value state at these archive tips. It does not record per-transaction VM outcomes or gas costs. PR #4937 also has a focused unit test asserting `ExecFeePicoFactor` and actual `FeeConsumed` around Faun's activation, because the first draft commit had an `OnPersist` fee-factor mismatch that did not change persisted state.
