# Fee whitelist state replay for #4928

The baseline uses Neo commit `00f5454b32217a28e18a45564e24de8f0751756d`. The no-whitelist variant uses the proposed fee-accounting change. For each network, the two nodes imported the same archived chain into separate empty LevelDB stores with block verification enabled and stopped at the exact inclusive archive tip.

| Network | Stop height | Entries per store | Baseline / variant SHA-256 | Different entries |
| --- | ---: | ---: | --- | ---: |
| Mainnet | 15,543,420 | 40,563,384 | `8704D3D818FCE710E1CB823268AF5D560D466C9A9C80D056C358EC7D97CAB974` | 0 |
| Testnet | 21,567,714 | 50,627,857 | `141B8C330B488EFF07617298B8BD5DDB09BEB530A49A6E896E4A73481A5A9D48` | 0 |

All four processes exited after writing their exact-height stop markers, and all four stderr logs were empty. [Mainnet comparison](mainnet-state-comparison.json) and [Testnet comparison](testnet-state-comparison.json) contain the full comparator results.

[DomovoiStateCompare](https://github.com/neo-project/neo/blob/5484ec1f5ff25c0366d15f0c0ad9cd64d30cb6bf/scripts/DomovoiStateCompare/Program.cs) reads both closed stores in key order, compares each key and value, counts differences, and hashes length-prefixed key/value pairs. The Testnet comparator used one LevelDBStore build to read both stores. The Testnet imports used LevelDBStore DLL hashes `40EE0CD333A8CC0EACD49C939B7AC8F0B47CC723E3403FF19A3DEDD576A1CFDB` (baseline) and `25C1A0FD3CCBBEA0A0DDBE6548EBD379ABA53B5221FFAA94A51AEA6ED1C92C98` (variant).

This establishes identical persisted key/value state at the two archive tips. It does not individually compare historical transaction VM states, faults, or notifications.
