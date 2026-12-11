# Mainnet Oracle replay evidence for #4901

All thirteen clean Mainnet replays used the same hardlinked offline chain package, block verification, separate initially empty LevelDB databases, and an inclusive stop at block 9,050,510. The five additional runs were interrupted by a planned Windows Update restart at about 50% and resumed from their persisted heights. Every run wrote an exact `import-stopped.txt` marker at 9,050,510 and exited without stderr errors.

Each `compare-*-9050510.json` file other than `compare-original-vs-clean-9050510.json` scans every LevelDB key and value in two stopped databases at the same height. All eight pairs have zero differing entries, 26,868,616 entries per database, and SHA-256 `60695D7EF85B46BB9986DF18D5FAB5D31D2DF5D7ED1B773A157BFCB6EABA95FC`. The pairs cover these thirteen revisions/runs (the trace database is reused as one reference):

| Pair | Purpose |
| --- | --- |
| trace vs. 9f7a | Instrumented and uninstrumented `9f7af0403` |
| trace vs. original-bin | Instrumented clean run vs. fresh replay with the exact original #4897 binary |
| trace vs. fb892 | First later logic change (`fb892d6fd`, #4896) |
| trace vs. 521585 | Current `master-n3` (`521585d49`, #4898) |
| d8b7 vs. a3cd | Before and after production PR #4863 |
| f63b vs. 158f | Early passing revision vs. later intermediate revision |
| 92b2 vs. df17 | PR #4862 revision vs. later coverage revision |
| 2c62 vs. 4e5c | PR #4870 revision vs. later coverage revision |

The exact original #4897 baseline `Neo.dll` (SHA-256 `B2774B69B2E013E3E54F8EF4D2947E40D3D85162C8DF69FFE7C1943571EE2070`) was rerun from an empty database with verification and also stopped exactly at 9,050,510. Its 26,868,616 persisted entries match the common hash with zero differences. This makes the old failed database a run-specific divergence, not a reproducible source or binary regression through that height. Two further clean replays at `fb892d6fd` and `521585d49` also reached that exact height with verification and produced the identical full-store digest.

`oracle-replay.jsonl` is from the opt-in trace on the clean `9f7af0403` run. In block 9,050,509, request transaction `0xfcb17bebabf06dfae71376c434381ebb15886a428b2783c58256a5ebcdbafeec` HALTed, created request ID 26358, and left 20,000,000 GAS in Oracle storage after PostPersist. Before block 9,050,510 that request and balance were still present. Response transaction `0xab9900d589af4b64f20d468204333f407d7a2cc6a198a7283ceb577e4bb5f8d6` HALTed; PostPersist released the request.

`compare-original-vs-clean-9050510.json` is **not a same-height comparison**: the original #4897 baseline was stopped at 9,050,509, while the clean run reached 9,050,510. Its 78 differing entries cannot establish the first divergent transaction or prove consensus equivalence. The original database has no pending request 26358 or Oracle GAS balance at 9,050,509. The first divergence and the reason for the original replay failure remain unknown.

The original six #4897 databases and the clean trace reference remain preserved. After committing their comparison evidence, the ten earlier completed non-reference LevelDB directories were deleted to recover disk space; their ZIP hardlinks, logs and stop markers remain. The Testnet CheckSig state difference remains unresolved; #4897 must remain draft.

