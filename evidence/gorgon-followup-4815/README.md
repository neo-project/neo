# Gorgon gate replays for #4815

These are paired replays for the draft jump-table PR #4913 and voter-reward PR #4914. The unchanged baseline is `master-n3` commit `0aeeb1d3daa0ced10546f6955d8a985b1aca9795`; each variant changes exactly one Gorgon gate. One baseline database per network is shared by the two comparisons.

| Network | Baseline | Isolated jump-table variant | Isolated voter-reward variant | Inclusive stop |
| --- | --- | --- | --- | ---: |
| Mainnet | `mainnet-baseline` | `mainnet-jumptable` | `mainnet-votes` | 12,020,000 |
| Testnet | `testnet-baseline` | `testnet-jumptable` | `testnet-votes` | 17,960,000 |

All six nodes started from separate empty LevelDB databases. Within a network, they use hardlinks to the same `chain.0.acc.zip`, the same CLI and LevelDB plugin, and the same protocol configuration. Only `Neo.dll` changes for the isolated variants. Block verification is enabled; `--noverify` is absent. Each node uses [the exact-stop CLI runner](https://github.com/neo-project/neo-node/tree/65af785), built against the baseline Neo project. It records `import-progress.csv`, writes `import-stopped.txt` only at the configured persisted height, closes the node and exits before P2P starts. The six manifests here record SHA-256 hashes of the Neo assembly, CLI, plugin, and configuration, plus the chain archive source and size.

Initial launch lacked the native `libleveldb.dll` in the working directories and exited before importing any block. The six LevelDB directories were confirmed empty before the library was added and the successful processes started. No imported database was reset.

Coverage in #4815 observed both F and T for both checks on Mainnet and Testnet. The Mainnet jump-table comparison is complete below; Testnet is still importing. The jump-table change may also affect verification, so verification stays enabled. The voter-reward change runs in native `PostPersist`; its Mainnet result is below.

## Mainnet jump-table result (#4913)

The unchanged baseline and the variant that always selects the post-Gorgon, pre-Huyao jump table both stopped exactly at block **12,020,000** with verification enabled. Both processes exited without stderr errors. A full ordered comparison of all **33,115,204** persisted key/value entries found **zero differences**. Both databases have SHA-256 `84933214279320282DB800663004D15AA1392815733F62A9278999EC655C7EF5`. See `compare-mainnet-jumptable-12020000.json` and the two `mainnet-*-import-stopped.txt` markers. This establishes Mainnet persisted-state equivalence for the replayed interval; Testnet remains pending.

## Mainnet voter-reward result (#4914)

The forced-modern Mainnet voter-reward node stopped advancing. A separate verified diagnostic run with logging reproduced the failure: it persisted block **95,562**, then `Neo.Ledger.Blockchain.Persist` reported an **OnPersist fault at block 95,563**. The unchanged Mainnet baseline passed that height. The diagnostic source adds only the [vote discrepancy probe and persist phase in the exception](https://github.com/neo-project/neo/tree/cce99e766); it is not part of the proposed production PR.

The probe recorded its first positive vote discrepancy at block **37,317**, committee index **1**, public key `02486fd15702c4490a26703112a5cc1d0923fd697a33406bd5a1c00e0013b09a70`: cached committee votes **2,000,010**, live candidate votes **2,000,000**. Separate baseline and forced-modern nodes with block verification and unmodified production code then stopped **exactly at 37,317**. Their full-store comparison found **two differing entries**, both under the NEO voter-reward prefix `0x17`, across 75,258 entries per database. Baseline SHA-256: `27CBF1E549EDF205EFF1229E08F5020A3B72D59B8793B1CF8000FAEA04766B8C`; variant: `89D25871443BC00EFF714A44BE5B8302E8AF18D2F792ACFCBF2E2820E05D022B`. See `first-vote-difference.csv`, `compare-mainnet-votes-firstdiff-37317.json`, and the two exact-stop markers.

A second pair stopped exactly at **95,562** and differed in **392** persisted entries (baseline 195,529; variant 195,532), immediately before the reproducible OnPersist failure. See `compare-mainnet-votes-95562.json` and `mainnet-votes-persist-fault.log`. This is a native persist conflict, not an application transaction with a single transaction hash. The existing Mainnet history therefore requires the Gorgon gate; #4914 restores it and adds an audit comment. The Testnet voter-reward variant was stopped at its last logged height of 1,020,000 after Mainnet incompatibility was established, so this run makes **no Testnet state-equivalence claim**. The shared baseline Testnet node continues for #4913.
