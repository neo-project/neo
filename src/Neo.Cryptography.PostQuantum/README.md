# Neo.Cryptography.PostQuantum

This .NET 10 library verifies detached signatures over exactly 32 bytes. It has no chain state, signing keys, native build steps or platform-specific packages. Neo exposes these operations through CryptoLib at HF_Iara. Callers supply the digest without any further framing.

| CryptoLib method | Public key (bytes) | Signature (bytes) | Encoding |
| --- | ---: | ---: | --- |
| verifyWithUovIsPkc | 66,576 | 96 | OV(16,160,64), compressed public map |
| verifyWithSQIsignI | 83 | 200 | p324_3, direct basis hints only |
| verifyWithFalconPadded1024 | 1,793 | 1,280 | Falcon-1024 with canonical zero padding |

Each method takes `(digest, pubkey, signature)` and returns a Boolean. For example, `UovIsPkc.Verify(digest, publicKey, signature)` returns true for the corresponding triple in [the test vectors](../../tests/Neo.UnitTests/SmartContract/Native/TestFile/post-quantum.json). Invalid lengths, invalid encodings and signature mismatches return false.

SQIsign-I is restricted to direct basis hints: hints 0 and 1, which the official specification resolves through a fallback, are rejected. This is a Neo consensus rule, so every Neo client has to reject them alike. The check is `publicKey[82] < 2 || signature[198] < 2 || signature[199] < 2`, evaluated before any arithmetic.

UOV regenerates the seeded coefficients for each verification. The x86 path batches the AES blocks and scales the field elements with AVX2. On little-endian ARM64 with AES and NEON, the verifier processes eight AES blocks in parallel and groups coefficients by their GF(16) weights before scaling. Other configurations use `System.Security.Cryptography.Aes`. Tests cross-check the default and managed paths against a software reference evaluator.

SQIsign checks the curve and public basis order before reconstructing the commitment. It represents elements modulo 3 * 2^324 - 1 with six 55-bit limbs during the isogeny chains. The arithmetic tests compare this representation against BigInteger. Both algorithms operate only on public data. Falcon uses the same managed Bouncy Castle package as Neo.

## Fees

| CryptoLib method | CPU fee | Relative to ECDSA |
| --- | ---: | ---: |
| verifyWithECDsa (baseline) | 32,768 | 1× |
| verifyWithFalconPadded1024 | 65,536 | 2× |
| verifyWithUovIsPkc | 524,288 | 16× |
| verifyWithSQIsignI | 4,194,304 | 128× |

Fees are powers of two above the verification time relative to `verifyWithECDsa`, measured with three warm-up runs and the median of eleven measured batches of five. `UT_PostQuantumBenchmark` prints the ratios; on x64 the managed AES UOV path is about 8×, SQIsign-I about 88× and Falcon about 1×, so each fee leaves margin for the slowest supported architecture. The software reference evaluator measures about 34× and never runs in production. SQIsign-I at 128× costs about 1.26 GAS, within the 1.5 GAS transaction witness budget. Fees are fixed at HF_Iara, so any later change is a hardfork.

## Verification tests

The regular push, pull request and merge queue jobs run the general post-quantum checks (`UT_PostQuantumGeneral`, `UT_LatticeSignatures` and the SQIsign field arithmetic) so the verifiers stay covered, and exclude the exhaustive `PostQuantum` vector sweeps. Dispatch the .NET workflow manually to run the full solution, including the sweeps, on Windows, Linux and macOS. Local test runs have no CI filter.

To run only the post-quantum tests from the repository root, use

```sh
dotnet test tests/Neo.UnitTests/Neo.UnitTests.csproj -c Release --filter TestCategory=PostQuantum
```

All fixtures contain public data only.

| Test area | Checks |
| --- | --- |
| CryptoLib | Exact argument lengths, altered inputs, 1,000 unrelated signatures per algorithm, CPU fees, unchanged pre-fork method offsets, activation at H and VM dispatch at H and H+1 |
| SQIsign-I | 100 official p324_3 messages and 65 distinct signed digests, including 16 from sqisign-rs 0.7.0. The public API rejects every variable-length reference message. |
| SQIsign arithmetic | Arithmetic modulo 3 * 2^324 - 1 and its quadratic extension against BigInteger, including the three-product formula for extension multiplication |
| UOV-Is-pkc | 16 cross-implementation cases plus the CryptoLib vector, each checked with the default, managed and reference evaluators. Changes to each of the 2,080 stored coefficients are checked against the weight of its monomial. The general CI test also verifies a vector built on the official pqov NIST round-3 KAT count 0 key pair (public-key SHA-256 `e0f7c885…85cb`); because CryptoLib accepts only a 32-byte digest, the signed message is SHA3-256 of the 33-byte KAT message and the signature is produced by the pqov-compatible reference signer. |
| Falcon | Independent public vectors and managed signing round trips. Each Falcon coefficient ends with a one bit, so the last byte of compressed data is nonzero. |

The [SQIsign reference file](https://github.com/SQISign/the-sqisign/blob/6d017708db403bf83977fa70770fc4f7f9e9ff21/KAT/PQCsignKAT_270_SQIsign_p324_3.rsp) contains messages of 33 to 3,300 bytes. The tests use the public key, message and first 200 bytes of each signed message. They call the internal verifier for these messages and exercise the 32-byte restriction separately through CryptoLib. The 65 digest cases consist of five in the CryptoLib fixture and 60 additional cases. The test project requires neither signing tools nor network access to load the vectors.

## Origins

The UOV public map follows [uov-is-pkc](https://github.com/r3e-network/uov-is-pkc/tree/3e88bb71457f446fac66a65e1e5c78a89c51b4d0). The SQIsign files adapt the verification formulas and encoding from [the SQIsign reference implementation](https://github.com/SQISign/the-sqisign/tree/6d017708db403bf83977fa70770fc4f7f9e9ff21) to C# for the p324_3 parameters. See [NOTICE](NOTICE) and [the Apache license](LICENSE-APACHE).
