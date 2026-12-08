# Hardfork coverage progress for #4815

Updated 2026-12-08 23:43 Europe/Madrid. Both verified offline package imports are complete. The nodes remain running and coverage CSVs may still gain observations from later blocks.

## Import progress

**Last updated: 2026-12-08 23:43 (Europe/Madrid)**

| Network | Imported height | Package target | Complete | Import status | Activation crossed | Still ahead | Raw CSV rows |
| --- | ---: | ---: | ---: | ---: | --- | --- | ---: |
| Mainnet | 15,543,420 | 15,543,420 | 100.00% | Completed 18:22 | `Aspidochelone` (block 1,730,000), `Basilisk` (block 4,120,000), `Cockatrice` (block 5,450,000), `Domovoi` (block 5,570,000), `Echidna` (block 7,300,000), `Faun` (block 8,800,000), `Gorgon` (block 12,020,000) | `Huyao` (block 15,990,000, beyond package) | 130 |
| Testnet | 21,567,714 | 21,567,714 | 100.00% | Completed 19:50 | `Aspidochelone` (block 210,000), `Basilisk` (block 2,680,000), `Cockatrice` (block 3,967,000), `Domovoi` (block 4,144,000), `Echidna` (block 5,870,000), `Faun` (block 12,960,000), `Gorgon` (block 17,960,000), `Huyao` (block 21,560,000) |  | 143 |

"Activation crossed" means the imported height reached the configured activation height; it does not mean every conditional for that fork was executed. Huyao and later forks remain excluded from cleanup. Iara is policy-managed and has no activation height in these configuration files.

## Coverage summary

Of 35 concrete pre-Huyao checks, 28 returned false on Mainnet and 27 on Testnet. 2 have not been observed on either network, 1 only on Testnet, and 3 have returned only true on both networks.

Source comments in this PR annotate concrete hardfork call sites, including Huyao and Iara for visibility. MainNet/TestNet F and T give the first observed block height; pending means that result has not been observed in that network. Huyao and later forks remain excluded from removal decisions.

A false result shows that the legacy path was exercised, but does not by itself prove a state conflict. Exact transaction attribution and HALT/FAULT results remain pending. A block can contain several transactions, and block-level checks may have no responsible transaction. No code removal is proposed solely from these branch observations.

This table excludes Huyao and later forks, checks with an empty caller file, and generic delegate dispatch. The raw partial CSV snapshots are in this directory. The opt-in instrumentation and report generator are in the [coverage branch](https://github.com/neo-project/neo/tree/experiment/hardfork-coverage-4815).

## Per-site observations

| Check | Hardfork | Mainnet | Testnet | Preliminary classification |
| --- | --- | --- | --- | --- |
| [src/Neo/Extensions/NeoSystemExtensions.cs:48](https://github.com/neo-project/neo/blob/experiment/hardfork-coverage-4815/src/Neo/Extensions/NeoSystemExtensions.cs#L48) | HF_Echidna | F:0, T:7300000 | F:0, T:5870000 | Legacy branch observed; retain pending equivalence proof |
| [src/Neo/Extensions/NeoSystemExtensions.cs:89](https://github.com/neo-project/neo/blob/experiment/hardfork-coverage-4815/src/Neo/Extensions/NeoSystemExtensions.cs#L89) | HF_Echidna | T:15553803 | T:21698756 | Candidate; verify state equivalence |
| [src/Neo/Extensions/NeoSystemExtensions.cs:128](https://github.com/neo-project/neo/blob/experiment/hardfork-coverage-4815/src/Neo/Extensions/NeoSystemExtensions.cs#L128) | HF_Echidna | T:15553803 | T:21698756 | Candidate; verify state equivalence |
| [src/Neo/Network/P2P/Payloads/Transaction.cs:351](https://github.com/neo-project/neo/blob/experiment/hardfork-coverage-4815/src/Neo/Network/P2P/Payloads/Transaction.cs#L351) | HF_Echidna | — | — | Not exercised on either network |
| [src/Neo/SmartContract/ApplicationEngine.Contract.cs:164](https://github.com/neo-project/neo/blob/experiment/hardfork-coverage-4815/src/Neo/SmartContract/ApplicationEngine.Contract.cs#L164) | HF_Aspidochelone | F:1277980, T:2837271 | T:294482 | Legacy branch observed; retain pending equivalence proof |
| [src/Neo/SmartContract/ApplicationEngine.Contract.cs:188](https://github.com/neo-project/neo/blob/experiment/hardfork-coverage-4815/src/Neo/SmartContract/ApplicationEngine.Contract.cs#L188) | HF_Aspidochelone | F:1394579, T:7638760 | F:36170, T:363628 | Legacy branch observed; retain pending equivalence proof |
| [src/Neo/SmartContract/ApplicationEngine.Crypto.cs:54](https://github.com/neo-project/neo/blob/experiment/hardfork-coverage-4815/src/Neo/SmartContract/ApplicationEngine.Crypto.cs#L54) | HF_Gorgon | T:15543950 | F:5548755, T:21567815 | Could remove only if Testnet history is sacrificed |
| [src/Neo/SmartContract/ApplicationEngine.Crypto.cs:77](https://github.com/neo-project/neo/blob/experiment/hardfork-coverage-4815/src/Neo/SmartContract/ApplicationEngine.Crypto.cs#L77) | HF_Gorgon | F:1, T:12020000 | F:1, T:17960000 | Legacy branch observed; retain pending equivalence proof |
| [src/Neo/SmartContract/ApplicationEngine.cs:278](https://github.com/neo-project/neo/blob/experiment/hardfork-coverage-4815/src/Neo/SmartContract/ApplicationEngine.cs#L278) | HF_Faun | F:1, T:8800000 | F:1, T:12960000 | Legacy branch observed; retain pending equivalence proof |
| [src/Neo/SmartContract/ApplicationEngine.cs:287](https://github.com/neo-project/neo/blob/experiment/hardfork-coverage-4815/src/Neo/SmartContract/ApplicationEngine.cs#L287) | HF_Faun | F:8799999, T:8800000 | F:12959999, T:12960000 | Legacy branch observed; retain pending equivalence proof |
| [src/Neo/SmartContract/ApplicationEngine.cs:773](https://github.com/neo-project/neo/blob/experiment/hardfork-coverage-4815/src/Neo/SmartContract/ApplicationEngine.cs#L773) | HF_Domovoi | F:105, T:5570015 | F:2486, T:4144205 | Legacy branch observed; retain pending equivalence proof |
| [src/Neo/SmartContract/ApplicationEngine.cs:798](https://github.com/neo-project/neo/blob/experiment/hardfork-coverage-4815/src/Neo/SmartContract/ApplicationEngine.cs#L798) | HF_Faun | F:105, T:8800009 | F:2486, T:12960000 | Legacy branch observed; retain pending equivalence proof |
| [src/Neo/SmartContract/ApplicationEngine.cs:902](https://github.com/neo-project/neo/blob/experiment/hardfork-coverage-4815/src/Neo/SmartContract/ApplicationEngine.cs#L902) | HF_Gorgon | F:0, T:12020000 | F:0, T:17960000 | Legacy branch observed; retain pending equivalence proof |
| [src/Neo/SmartContract/ApplicationEngine.cs:908](https://github.com/neo-project/neo/blob/experiment/hardfork-coverage-4815/src/Neo/SmartContract/ApplicationEngine.cs#L908) | HF_Echidna | F:0, T:7300000 | F:0, T:5870000 | Legacy branch observed; retain pending equivalence proof |
| [src/Neo/SmartContract/ApplicationEngine.Runtime.cs:407](https://github.com/neo-project/neo/blob/experiment/hardfork-coverage-4815/src/Neo/SmartContract/ApplicationEngine.Runtime.cs#L407) | HF_Aspidochelone | F:287877, T:1730029 | T:584878 | Legacy branch observed; retain pending equivalence proof |
| [src/Neo/SmartContract/ApplicationEngine.Runtime.cs:452](https://github.com/neo-project/neo/blob/experiment/hardfork-coverage-4815/src/Neo/SmartContract/ApplicationEngine.Runtime.cs#L452) | HF_Basilisk | F:10550, T:4120004 | F:36336, T:2680075 | Legacy branch observed; retain pending equivalence proof |
| [src/Neo/SmartContract/ApplicationEngine.Runtime.cs:519](https://github.com/neo-project/neo/blob/experiment/hardfork-coverage-4815/src/Neo/SmartContract/ApplicationEngine.Runtime.cs#L519) | HF_Echidna | F:0, T:7300000 | F:0, T:5870000 | Legacy branch observed; retain pending equivalence proof |
| [src/Neo/SmartContract/JsonSerializer.cs:208](https://github.com/neo-project/neo/blob/experiment/hardfork-coverage-4815/src/Neo/SmartContract/JsonSerializer.cs#L208) | HF_Basilisk | F:749902, T:4123519 | F:575632, T:2706549 | Legacy branch observed; retain pending equivalence proof |
| [src/Neo/SmartContract/Native/ContractManagement.cs:285](https://github.com/neo-project/neo/blob/experiment/hardfork-coverage-4815/src/Neo/SmartContract/Native/ContractManagement.cs#L285) | HF_Aspidochelone | F:210, T:1734216 | F:35991, T:246673 | Legacy branch observed; retain pending equivalence proof |
| [src/Neo/SmartContract/Native/ContractManagement.cs:305](https://github.com/neo-project/neo/blob/experiment/hardfork-coverage-4815/src/Neo/SmartContract/Native/ContractManagement.cs#L305) | HF_Basilisk | F:210, T:4125644 | F:35991, T:2680087 | Legacy branch observed; retain pending equivalence proof |
| [src/Neo/SmartContract/Native/ContractManagement.cs:360](https://github.com/neo-project/neo/blob/experiment/hardfork-coverage-4815/src/Neo/SmartContract/Native/ContractManagement.cs#L360) | HF_Aspidochelone | F:316855, T:1736518 | T:257623 | Legacy branch observed; retain pending equivalence proof |
| [src/Neo/SmartContract/Native/ContractManagement.cs:403](https://github.com/neo-project/neo/blob/experiment/hardfork-coverage-4815/src/Neo/SmartContract/Native/ContractManagement.cs#L403) | HF_Basilisk | F:316855, T:4127341 | F:257623, T:2680085 | Legacy branch observed; retain pending equivalence proof |
| [src/Neo/SmartContract/Native/LedgerContract.cs:111](https://github.com/neo-project/neo/blob/experiment/hardfork-coverage-4815/src/Neo/SmartContract/Native/LedgerContract.cs#L111) | HF_Echidna | F:238711, T:8872664 | F:1827656, T:6093831 | Legacy branch observed; retain pending equivalence proof |
| [src/Neo/SmartContract/Native/NativeContract.cs:462](https://github.com/neo-project/neo/blob/experiment/hardfork-coverage-4815/src/Neo/SmartContract/Native/NativeContract.cs#L462) | HF_Faun | F:105, T:8800009 | F:2486, T:12960000 | Legacy branch observed; retain pending equivalence proof |
| [src/Neo/SmartContract/Native/NeoToken.cs:245](https://github.com/neo-project/neo/blob/experiment/hardfork-coverage-4815/src/Neo/SmartContract/Native/NeoToken.cs#L245) | HF_Cockatrice | F:0, T:5450004 | F:0, T:3967005 | Legacy branch observed; retain pending equivalence proof |
| [src/Neo/SmartContract/Native/NeoToken.cs:282](https://github.com/neo-project/neo/blob/experiment/hardfork-coverage-4815/src/Neo/SmartContract/Native/NeoToken.cs#L282) | HF_Gorgon | F:0, T:12020001 | F:0, T:17960019 | Legacy branch observed; retain pending equivalence proof |
| [src/Neo/SmartContract/Native/NeoToken.cs:415](https://github.com/neo-project/neo/blob/experiment/hardfork-coverage-4815/src/Neo/SmartContract/Native/NeoToken.cs#L415) | HF_Echidna | F:4377, T:8385605 | F:2872, T:11319516 | Legacy branch observed; retain pending equivalence proof |
| [src/Neo/SmartContract/Native/PolicyContract.cs:230](https://github.com/neo-project/neo/blob/experiment/hardfork-coverage-4815/src/Neo/SmartContract/Native/PolicyContract.cs#L230) | HF_Faun | F:1 | F:1 | Legacy branch observed; retain pending equivalence proof |
| [src/Neo/SmartContract/Native/PolicyContract.cs:238](https://github.com/neo-project/neo/blob/experiment/hardfork-coverage-4815/src/Neo/SmartContract/Native/PolicyContract.cs#L238) | HF_Faun | — | — | Not exercised on either network |
| [src/Neo/SmartContract/Native/PolicyContract.cs:264](https://github.com/neo-project/neo/blob/experiment/hardfork-coverage-4815/src/Neo/SmartContract/Native/PolicyContract.cs#L264) | HF_Faun | T:8800000 | T:12960000 | Candidate; verify state equivalence |
| [src/Neo/SmartContract/Native/PolicyContract.cs:573](https://github.com/neo-project/neo/blob/experiment/hardfork-coverage-4815/src/Neo/SmartContract/Native/PolicyContract.cs#L573) | HF_Faun | F:25525 | F:3547 | Legacy branch observed; retain pending equivalence proof |
| [src/Neo/SmartContract/Native/PolicyContract.cs:653](https://github.com/neo-project/neo/blob/experiment/hardfork-coverage-4815/src/Neo/SmartContract/Native/PolicyContract.cs#L653) | HF_Faun | F:563593, T:12830042 | F:714667, T:13084368 | Legacy branch observed; retain pending equivalence proof |
| [src/Neo/SmartContract/Native/PolicyContract.cs:659](https://github.com/neo-project/neo/blob/experiment/hardfork-coverage-4815/src/Neo/SmartContract/Native/PolicyContract.cs#L659) | HF_Faun | F:563593, T:12830042 | F:714667, T:13084368 | Legacy branch observed; retain pending equivalence proof |
| [src/Neo/SmartContract/Native/RoleManagement.cs:88](https://github.com/neo-project/neo/blob/experiment/hardfork-coverage-4815/src/Neo/SmartContract/Native/RoleManagement.cs#L88) | HF_Echidna | F:1288, T:7438313 | F:3599 | Legacy branch observed; retain pending equivalence proof |
| [src/Neo/SmartContract/NotifyEventArgs.cs:78](https://github.com/neo-project/neo/blob/experiment/hardfork-coverage-4815/src/Neo/SmartContract/NotifyEventArgs.cs#L78) | HF_Domovoi | — | F:4103975 | No Mainnet observation |
