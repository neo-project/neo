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

See `compare-mainnet-fee-8800000.json`, `compare-mainnet-vote-8800000.json`, and the three Mainnet exact-stop markers. The vote variant changes NEO/GAS native storage entries; the first differing block and any attributable transaction still require investigation. This Mainnet mismatch already rules out unconditional vote clearing for historical Mainnet state. Testnet is still importing, so no Testnet result is claimed yet.
