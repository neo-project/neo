# Gorgon gate replays for #4815

These are paired replays for the draft jump-table PR #4913 and voter-reward PR #4914. The unchanged baseline is `master-n3` commit `0aeeb1d3daa0ced10546f6955d8a985b1aca9795`; each variant changes exactly one Gorgon gate. One baseline database per network is shared by the two comparisons.

| Network | Baseline | Isolated jump-table variant | Isolated voter-reward variant | Inclusive stop |
| --- | --- | --- | --- | ---: |
| Mainnet | `mainnet-baseline` | `mainnet-jumptable` | `mainnet-votes` | 12,020,000 |
| Testnet | `testnet-baseline` | `testnet-jumptable` | `testnet-votes` | 17,960,000 |

All six nodes started from separate empty LevelDB databases. Within a network, they use hardlinks to the same `chain.0.acc.zip`, the same CLI and LevelDB plugin, and the same protocol configuration. Only `Neo.dll` changes for the isolated variants. Block verification is enabled; `--noverify` is absent. Each node uses [the exact-stop CLI runner](https://github.com/neo-project/neo-node/tree/65af785), built against the baseline Neo project. It records `import-progress.csv`, writes `import-stopped.txt` only at the configured persisted height, closes the node and exits before P2P starts. The six manifests here record SHA-256 hashes of the Neo assembly, CLI, plugin, and configuration, plus the chain archive source and size.

Initial launch lacked the native `libleveldb.dll` in the working directories and exited before importing any block. The six LevelDB directories were confirmed empty before the library was added and the successful processes started. No imported database was reset.

Coverage in #4815 observed both F and T for both checks on Mainnet and Testnet. No state-equivalence result is available yet. Once the nodes write exact stop markers, compare baseline to each isolated variant at the same network height across all persisted keys and values. The jump-table change may also affect verification, so verification stays enabled. The voter-reward change runs in native `PostPersist`; any difference may first appear at a block rather than an application transaction.
