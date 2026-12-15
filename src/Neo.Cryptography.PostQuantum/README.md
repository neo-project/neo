# Neo.Cryptography.PostQuantum

This .NET 10 library verifies detached signatures over exactly 32 bytes. It has no chain state, signing keys, native build steps or platform-specific packages. Neo exposes these operations through CryptoLib at HF_Iara. Callers supply the digest without any further framing.

| CryptoLib method | Public key (bytes) | Signature (bytes) | Encoding |
| --- | ---: | ---: | --- |
| verifyWithUovIsPkc | 66,576 | 96 | OV(16,160,64), compressed public map |
| verifyWithSQIsignI | 83 | 200 | p324_3, direct basis hints only |
| verifyWithMLDsa65 | 1,952 | 3,309 | ML-DSA-65 with empty context |
| verifyWithFalconPadded1024 | 1,793 | 1,280 | Falcon-1024 with canonical zero padding |

Each method takes `(digest, pubkey, signature)` and returns a Boolean. For example, `UovIsPkc.Verify(digest, publicKey, signature)` returns true for the corresponding triple in [the test vectors](../../tests/Neo.UnitTests/SmartContract/Native/TestFile/post-quantum.json). Invalid lengths, invalid encodings and signature mismatches return false.

UOV regenerates the seeded coefficients for each verification. The x86 and portable paths operate on the same packed field elements. SQIsign checks the curve and public basis order before reconstructing the commitment. It represents elements modulo 3 * 2^324 - 1 with six 55-bit limbs during the isogeny chains. The arithmetic tests compare this representation against BigInteger. Both algorithms operate only on public data. ML-DSA and Falcon use the same managed Bouncy Castle package as Neo.

Run `dotnet test tests/Neo.UnitTests -c Release --filter FullyQualifiedName~UT_CryptoLib_PostQuantum` from the repository root to exercise the verifiers and the native contract before, at and after activation.

## Origins

The UOV public map follows [uov-is-pkc](https://github.com/r3e-network/uov-is-pkc/tree/3e88bb71457f446fac66a65e1e5c78a89c51b4d0). The SQIsign files adapt the verification formulas and encoding from [the SQIsign reference implementation](https://github.com/SQISign/the-sqisign/tree/6d017708db403bf83977fa70770fc4f7f9e9ff21) to C# for the p324_3 parameters. See [NOTICE](NOTICE) and [the Apache license](LICENSE-APACHE).
