# Neo.Cryptography.PostQuantum

This .NET 10 library generates key pairs, signs messages and verifies detached signatures. All three algorithms run in managed code without platform-specific packages. Neo exposes only verification through CryptoLib at HF_Iara, which caps the message at 4,096 bytes. Callers supply the message without any further framing.

| CryptoLib method | Public key (bytes) | Signature (bytes) | Encoding |
| --- | ---: | ---: | --- |
| verifyWithUovIsPkc | 66,576 | 96 | OV(16,160,64), compressed public map |
| verifyWithSQIsignI | 83 | 200 | p324_3, direct basis hints only |
| verifyWithFalconPadded1024 | 1,793 | 1,280 | Falcon-1024 with canonical zero padding |

Each method takes `(message, pubkey, signature)` and returns a Boolean. For example, `UovIsPkc.Verify(message, publicKey, signature)` returns true for the corresponding triple in [the test vectors](../../tests/Neo.UnitTests/SmartContract/Native/TestFile/post-quantum.json). Invalid key and signature lengths, invalid encodings and signature mismatches return false. CryptoLib additionally returns false for a message longer than 4,096 bytes.

SQIsign-I is restricted to direct basis hints: hints 0 and 1, which the official specification resolves through a fallback, are rejected. This is a Neo consensus rule, so every Neo client has to reject them alike. The check is `publicKey[82] < 2 || signature[198] < 2 || signature[199] < 2`, evaluated before any arithmetic.

SQIsign-I signature bytes are not a unique encoding. Bit 196 of matrix entry 0 and bit 197 of entries 1 to 3 do not change the verified commitment, so a valid signature has 16 encodings that all verify. The reference implementation accepts the same variants, so this is not a Neo mismatch. Contracts must not use raw SQIsign signature bytes as replay protection or deduplication keys; use the signed message or the transaction hash instead.

## Off-chain signing

`FalconPadded1024`, `UovIsPkc` and `SqiSignI` expose the same four static methods. The caller supplies the exact bytes to sign, such as the 36 bytes returned by `GetSignData(network)` or a digest specified by the calling protocol. The 4,096-byte limit applies only to CryptoLib.

```csharp
var (publicKey, privateKey) = UovIsPkc.GenerateKeyPair();
try
{
    byte[] signature = UovIsPkc.Sign(privateKey, message);
    return UovIsPkc.Verify(message, publicKey, signature);
}
finally
{
    CryptographicOperations.ZeroMemory(privateKey);
}
```

`GetPublicKey(privateKey)` recovers the public key. `Verify(message, publicKey, signature)` checks a detached signature against the same bytes supplied to `Sign`. Use only private keys returned by the corresponding `GenerateKeyPair()` method. These bytes are unencrypted and must stay off chain.

| Algorithm | Private key representation |
| --- | --- |
| Falcon-padded-1024 | Bouncy Castle Falcon-1024 PKCS#8 including the public key |
| UOV-Is-pkc | 348,704-byte expanded OV(16,160,64)-pkc secret key. `Sign` reuses the expanded key. `GetPublicKey` recomputes the public key from the embedded seed. |
| SQIsign-I | 270-byte p324_3 secret key including the public key |

### SQIsign-I signing

`SqiSignI` implements SQIsign Level I (`p324_3`) in C# on little-endian platforms. Key generation and signing use the same NuGet package as verification. Each public call to `GenerateKeyPair` or `Sign` draws 48 fresh bytes from .NET's `RandomNumberGenerator`. `Sign` checks the result against Neo's direct-hint rules before returning it. The signer offers no guarantee of side-channel resistance.

`UT_PostQuantumSigning` checks the public key, private key hash and detached signature for the first and last of the 100 official `p324_3` known-answer vectors.

### Signing a Neo transaction

The `Neo` package provides `Neo.SmartContract.PostQuantumContract`. Use a snapshot with HF_Iara active. For a transaction with one signer, set the other unsigned fields before estimating the network fee.

```csharp
var account = PostQuantumContract.CreateFalconPadded1024(publicKey);
tx.Signers = [new Signer { Account = account.ScriptHash, Scopes = WitnessScope.CalledByEntry }];
tx.Witnesses = [account.CreateFeeWitness()];
tx.NetworkFee = tx.CalculateNetworkFee(snapshot, settings);

var context = new ContractParametersContext(snapshot, tx, settings.Network);
if (!account.Sign(context, settings, privateKey))
    throw new InvalidOperationException("The transaction witness was rejected.");
tx.Witnesses = context.GetWitnesses();
```

Use `CreateSqiSignI(publicKey)` for SQIsign-I or `CreateUovIsPkc(contractHash)` for a deployed contract that already holds the UOV public key. Its `verify` method must accept one signature and check the same 36 bytes returned by `tx.GetSignData(settings.Network)`. If its execution cost depends on the signature, check the fee again with the final witnesses. Changing the fee invalidates all signatures.

For multiple signers, supply fee witnesses in signer order. Each account can sign in any order using the same context. `Sign` checks that account's witness against the snapshot before adding the signature. Call `GetWitnesses()` once `context.Completed` is true.

## Integration limits

A Falcon-1024 signature is 1,280 bytes and a UOV-Is-pkc public key is 66,576 bytes. From HF_Iara every witness, transaction, block header and extensible payload alike, may carry an invocation script and a verification script of up to `Witness.MaxInvocationScript` and `Witness.MaxVerificationScript` (2,048 bytes each). A Falcon-padded-1024 account can embed its public key directly in the verification script: the push of the key plus the logic to build the signed message and call `CryptoLib.verifyWithFalconPadded1024` takes about 1,879 bytes. A key too large for the verification script, such as the UOV-Is-pkc one, is registered on-chain instead and the account is a deployed contract used as the signer. With an empty `VerificationScript` Neo calls the contract's `verify` method, which reads the key from storage and calls CryptoLib. `System.Storage.Put` accepts a value of up to `ApplicationEngine.MaxStorageValueSizeFromIara` (98,304 bytes, 96 KiB), so a UOV-Is-pkc public key together with metadata fits into a single storage entry, and `Transaction.Script` may be as large as `Transaction.MaxTransactionSize` (102,400 bytes), so one transaction can push the 66,581-byte public key to register it. Before HF_Iara the legacy 1,024-byte witness limits (`Witness.MaxLegacyInvocationScript` and `Witness.MaxLegacyVerificationScript`), the 65,535-byte storage value limit and the 65,535-byte transaction script limit apply unchanged to every witness.

UOV regenerates the seeded coefficients for each verification. It processes eight AES blocks in parallel on x86 with AES-NI and AVX2 and on little-endian ARM64 with AES and NEON. Other configurations use `System.Security.Cryptography.Aes`. This includes x64 processes running under Windows ARM64 emulation, where the interleaved x86 AES rounds failed the verification vectors despite advertised AES and AVX2 support.

With GFNI, the x86 path scales each coefficient directly. Without GFNI it XORs the 10,800 generated and 2,080 stored coefficients by GF(16) weight, then uses AVX2 to scale the 15 nonzero groups. ARM64 and managed AES use the same grouping. The managed path shares a 337.5 KiB table of public AES counters initialized on first use. Each verification uses its own encryptor and an 8 KiB pooled buffer. Tests compare the results with a software reference evaluator.

SQIsign checks the curve and public basis order before reconstructing the commitment. It represents field elements modulo `p = 3 * 2^324 - 1` with six 55-bit limbs in Montgomery form. Inversion, square testing and square root extraction share a fixed addition chain for `x^((p-3)/4)`. The verifier converts curve coefficients to their canonical values before comparing them. The UOV and SQIsign verifiers operate only on public data. Falcon uses the same managed Bouncy Castle package as Neo.

## Fees

| CryptoLib method | CPU fee | Relative to ECDSA |
| --- | ---: | ---: |
| verifyWithECDsa (baseline) | 32,768 | 1× |
| verifyWithFalconPadded1024 | 32,768 | 1× |
| verifyWithUovIsPkc | 32,768 | 1× |
| verifyWithSQIsignI | 2,097,152 | 64× |

The CPU fees are fixed at HF_Iara. At the default execution fee factor, a single SQIsign-I call costs about 0.63 GAS before invocation overhead, so two calls fit in the 1.5 GAS transaction witness verification budget. The fee does not depend on the message length, so the 4,096-byte cap bounds the hashing work of a single call. The cap is a consensus rule, so every Neo client has to reject longer messages alike.

### Measuring verification costs

Run the benchmark in Release mode and retain the runtime, architecture and hardware features printed with the results.

```sh
dotnet test tests/Neo.UnitTests/Neo.UnitTests.csproj -c Release --filter FullyQualifiedName~UT_PostQuantumBenchmark --logger "console;verbosity=detailed"
```

The benchmark calls CryptoLib directly with fixed, valid inputs. The ECDSA baseline uses a 65-byte uncompressed P-256 key and the normal key cache. UOV results distinguish the default implementation from the managed AES fallback and the software reference. The latter two rows call the corresponding evaluators explicitly.

The benchmark rotates the order of the cases, warms up each case for 10 batches and measures 21 more. Batch sizes are shown in the table. Times are the median and 10th–90th percentiles of the batch averages per verification. Allocations are the median managed bytes allocated per verification on the calling thread. VM invocation and key retrieval are excluded. Compare absolute times across machines because each ECDSA ratio uses that machine's own baseline.

On native x64 with AES-NI and AVX2, set `DOTNET_EnableGFNI=0` for a separate test run to exercise the grouped UOV path even on processors with GFNI. Check that the benchmark reports `x86 AES=True`, `AVX2=True` and `GFNI=False`.

## Verification tests

The regular push, pull request and merge queue jobs run every functional post-quantum test, including the exhaustive `PostQuantum` vector sweeps, and exclude only the `PostQuantumBenchmark` category. Dispatch the .NET workflow manually to run the full solution, including the benchmark, on Windows, Linux and macOS. Local test runs have no CI filter.

To run only the post-quantum tests from the repository root, use

```sh
dotnet test tests/Neo.UnitTests/Neo.UnitTests.csproj -c Release --filter TestCategory=PostQuantum
```

All fixtures contain public data only.

| Test area | Checks |
| --- | --- |
| CryptoLib | Exact argument lengths, altered inputs, 1,000 unrelated signatures per algorithm, CPU fees, unchanged pre-fork method offsets, activation at H and VM dispatch at H and H+1, and valid 4,096-byte and 4,097-byte signatures that isolate the message cap |
| SQIsign-I | 100 official p324_3 messages of 33 to 3,300 bytes, verified through CryptoLib, and 65 distinct signed 32-byte messages, including 16 from sqisign-rs 0.7.0. |
| SQIsign arithmetic | Arithmetic modulo `3 * 2^324 - 1` and its quadratic extension against BigInteger, including canonical ordering, three-product multiplication, inversion and the exact choice of square root |
| UOV-Is-pkc | 16 cross-implementation cases plus the CryptoLib vector, each checked with the default, managed and reference evaluators. Changes to each of the 2,080 stored coefficients are checked against the weight of its monomial. The general CI test also verifies a vector built on the official pqov NIST round-3 KAT count 0 key pair (public-key SHA-256 `e0f7c885…85cb`); the available reference signature is over SHA3-256 of the 33-byte KAT message, so the vector keeps that digest as its message and the signature is produced by the pqov-compatible reference signer. |
| Falcon | Independent public vectors and managed signing round trips. Each Falcon coefficient ends with a one bit, so the last byte of compressed data is nonzero. |

The [SQIsign reference file](https://github.com/SQISign/the-sqisign/blob/6d017708db403bf83977fa70770fc4f7f9e9ff21/KAT/PQCsignKAT_270_SQIsign_p324_3.rsp) contains messages of 33 to 3,300 bytes. The tests use the public key, message and first 200 bytes of each signed message. They verify these messages through CryptoLib, whose 4,096-byte cap covers the whole set. The 65 32-byte cases consist of five in the CryptoLib fixture and 60 additional cases. The test project requires neither signing tools nor network access to load the vectors.

The [boundary fixture](../../tests/Neo.UnitTests/SmartContract/Native/TestFile/post-quantum-boundary.json) holds one UOV-Is-pkc and one SQIsign-I key, each with a signature over a 4,096-byte and a signature over a 4,097-byte message, produced by uov-is-pkc 0.1.3 and sqisign-rs 0.7.0. The messages are `message[i] = i`, so only the keys and signatures are stored. Both verifiers accept both lengths, while CryptoLib rejects only the 4,097-byte message, which is what makes the cap observable rather than an artefact of a short-message signature.

## Origins

The UOV implementation follows [uov-is-pkc](https://github.com/r3e-network/uov-is-pkc/tree/3e88bb71457f446fac66a65e1e5c78a89c51b4d0). The SQIsign files adapt key generation, signing, verification and encoding from the [Apache-2.0 SQIsign reference implementation](https://github.com/SQISign/the-sqisign/tree/6d017708db403bf83977fa70770fc4f7f9e9ff21) to C# for the p324_3 parameters. See [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt) for both projects' copyright notices and license terms.
