# Paired Faun Policy replays for #4815

Two draft PRs each change one `PolicyContract` Faun check: [exec-fee upper bound #4920](https://github.com/neo-project/neo/pull/4920) and [block-account vote clearing #4921](https://github.com/neo-project/neo/pull/4921). The unchanged baseline is `master-n3` commit `34507ea107683b20a9aa98463f346582f6102890`. One baseline database per network is shared by the two isolated comparisons.

| Network | Baseline | Fee-bound variant | Vote-clearing variant | Exact inclusive stop |
| --- | --- | --- | --- | ---: |
| Mainnet | `mainnet-baseline` | `mainnet-fee` | `mainnet-vote` | 8,800,000 (HF_Faun) |
| Testnet | `testnet-baseline` | `testnet-fee` | `testnet-vote` | 12,960,000 (HF_Faun) |

All six nodes started from separate empty LevelDB databases. Within each network they use hardlinks to the same existing chain ZIP, the same exact-stop CLI runner and LevelDB plugin, and the same protocol configuration. Only `Neo.dll` differs for each isolated variant. **Block verification is enabled.** The CLI runner is [published here](https://github.com/neo-project/neo-node/tree/65af785) and was rebuilt against the baseline Neo project. It records `import-progress.csv`, writes `import-stopped.txt` only at the configured persisted height, closes the node, and exits before P2P starts. The six manifests record SHA-256 hashes of the assemblies, plugin, and configuration, plus the chain archive source and size.

For each network and variant, wait for both processes to exit with exact-stop markers at the same height. Then compare every persisted key/value pair, count differences and hash the ordered entries. If a pair differs or a variant stops early, investigate the earliest block and attributable transaction before concluding whether that gate can be removed.

## Mainnet results

All three Mainnet nodes stopped exactly at block **8,800,000**, exited normally and had no stderr errors. The full-store comparison counted **26,263,276** entries in each database.

| Isolated change | Differing entries | Baseline SHA-256 | Variant SHA-256 |
| --- | ---: | --- | --- |
| Always use the post-Faun exec-fee upper bound (#4920) | **0** | `7F12A93B97C0BBC839C03A31E06FB9577BBDF7AB22419D04D82E34C8F5256815` | same |
| Always call `NEO.VoteInternal` when blocking an account (#4921) | **10** | `7F12A93B97C0BBC839C03A31E06FB9577BBDF7AB22419D04D82E34C8F5256815` | `BE4DE2334AB18C61F6EE82501682B865D978E19AA7CE175A68F86B3AE0509F83` |

See `compare-mainnet-fee-8800000.json`, `compare-mainnet-vote-8800000.json`, and the three Mainnet exact-stop markers. The vote variant changes NEO/GAS native storage entries. This Mainnet mismatch rules out unconditional vote clearing for historical Mainnet state.

A read-only sequential scan of the existing `chain.0.acc.zip` found **17** transaction scripts containing the direct `blockAccount` method name before Faun. Six of these calls target five account keys that differ in the final store comparison; see `block-account-mainnet-direct-calls.csv`. The earliest matching direct call is at block **2,940,927**, transaction `0xa248c77b059f3014cec53ea2ceacc3ac50d9ac1fd553d816f0412ed006830094`, targeting account-key bytes `74E7E5B12801F207FF0459D7301371EF6E67ABF6`. This is a strong candidate for the first conflict, but the archive scan does not contain per-transaction VM results or prove the first divergent persisted height. The full-store mismatch at 8,800,000 is the conclusive reason to retain the gate.

## Testnet results

All three Testnet nodes stopped exactly at block **12,960,000**, exited normally and had no stderr errors. Both isolated comparisons covered **31,693,410** persisted entries per database and found **zero differences**. All three stores have SHA-256 `2D1983F5D8B715006CC32C5BBBD361127B5A68D0ABB957100F0420CC63495426`. See `compare-testnet-fee-12960000.json`, `compare-testnet-vote-12960000.json`, and the three Testnet exact-stop markers.

The fee-bound change therefore preserved persisted state on both replayed networks; PR #4920 can remove its Faun gate. The vote-clearing change preserved Testnet state but altered Mainnet state; PR #4921 must retain its Faun gate. The running vote variant was the isolated unconditional-call build even though the PR source was later changed back to retain the gate.
