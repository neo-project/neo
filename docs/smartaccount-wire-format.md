# SmartAccount native wire-format boundary

## Purpose and status

The hardfork-gated native service (`HF_SmartAccountV1`) reads one UserOperation
out of every transaction that acts for an account. This page defines the bytes
of that transaction: the application script, how the core recognizes it, the 13
fields of the operation it carries, the bytes a signer signs, and the admission
values (nonce channel, deadline, authority epoch, configuration nonce) bound to
them. It describes native v4.1, protocol version 4, as implemented. Where an
older draft described on another page disagrees, the source wins.

The editable source is `contracts/native/SmartAccount/` in the neo-os-aa
checkout: `SmartAccountProtocol.cs` (identity, entry recognition, operation
validation, digest, nonce channel), `SmartAccountModuleProtocol.cs` (every
constant) and `SmartAccount.Execution.cs` (the entries). The copies under
`src/Neo/SmartContract/Native/` here are generated from them by
`scripts/sync_native_smartaccount.py` in that checkout. The exported methods
are declared in `docs/proposals/smartaccount-v4.1.idl.json` there.

Conventions used below:

- A 20-byte hash inside a script or a serialized item is the raw `UInt160`
  byte order; the `0x` display form is its reverse.
- Every number on the VM stack is a signed NeoVM `Integer`. A field called
  UInt64 below must be an `Integer` in `0..2^64-1`.
- `||` is byte concatenation, `U64BE` is an 8-byte unsigned big-endian value,
  `U32LE` is a 4-byte unsigned little-endian value.

Witness evaluation and the engine-side proxy checks are on
[smartaccount-native-callbacks.md](smartaccount-native-callbacks.md); the
re-entrancy lock and the target frame are on
[smartaccount-invocation-context.md](smartaccount-invocation-context.md).

## 1. Account identity and the proxy script

The native core is the contract hash
`Helper.GetContractHash(UInt160.Zero, 0, "SmartAccount")`
(`SmartAccountProtocol.ServiceHash`), display form
`0x398dc3f0227d7efac5533ed5ce9937390c158084`, raw script bytes
`8480150c393799ced53e53c5fa7e7d22f0c38d39`.

An account id is derived by `SmartAccountProtocol.GetAccountId(custody, salt)`:

```
accountId = reverse( RIPEMD160( SHA256( AA524704 || custody[20] || salt ) ) )
```

- `AA524704` is `AccountIdentityDomain`; `Crypto.Hash160` is the platform
  hash-160 and the byte reversal is the only SmartAccount step.
- The salt is 1 through 128 bytes (`SaltMinBytes`, `SaltMaxBytes`).
- The network magic is not an input.
- A zero result is refused (`RequireIdentity`). `CreateAccountCoreAsync`
  requires `GetAccountId(custody, salt) == accountId` for the id it registers.

Two fixed scripts belong to an account, and both are one dynamic call to the
core that pushes the account as a single `PUSHDATA1` literal:

- the proxy verification script calls `verify(accountId)` with
  `CallFlags.ReadOnly` (`SmartAccountProtocol.CreateVerificationScript`);
- the transaction entry script calls `executeUserOp(accountId, operation)`
  with `CallFlags.All` (section 3).

The proxy script is exactly the account push followed by the proxy call tail
(`AccountPushHeader`, `ProxyTail`), 22 + 38 = 60 bytes:

```
0c14 3001a1ba99c45f178c1d23792f99f8d4fc5d12f2   account push: PUSHDATA1, 20 raw account bytes
11                                             PUSH1        argument count 1
c0                                             PACK
15                                             PUSH5        CallFlags.ReadOnly
0c06 766572696679                               PUSHDATA1 "verify"
0c14 8480150c393799ced53e53c5fa7e7d22f0c38d39   PUSHDATA1 core
41 627d5b52                                     SYSCALL System.Contract.Call
```

The account address is the script hash of that proxy script
(`SmartAccountProtocol.GetAccountAddress`), so the id fixes the address and no
reverse index is needed to recognize it. `SmartAccountProtocol.IsProxyVerificationScript`
accepts a script only when its length is exactly 60, it starts with the account
push header, the account bytes are not zero and the remaining bytes equal
`ProxyTail`. `ApplicationEngine.CheckWitnessInternal` uses it to recognize a
proxy signer (section 9).

## 2. The call tail produced by the platform emitter

Both scripts are created with the platform emitter, and what follows the pushed
arguments is defined once by `SmartAccountProtocol.CreateCallTail(argumentCount, flags, method)`:

```
EmitPush(argumentCount) || PACK || EmitPush(flags) || EmitPush(method)
|| EmitPush(ServiceHashBytes) || EmitSysCall(ApplicationEngine.System_Contract_Call)
```

That is the layout of `ScriptBuilderExtensions.EmitDynamicCall(scriptHash, method, flags, args)`
in `src/Neo/Extensions/VM/ScriptBuilderExtensions.cs`: `CreateArray(args)`,
which pushes the elements and then their count and `PACK`, then the flags, the
method name, the callee and `SYSCALL System.Contract.Call`. Every `EmitPush`
uses the platform's minimal encoding (`ScriptBuilder` of the neo-vm package):
`-1` to `16` as `PUSHM1`..`PUSH16`, other values as the narrowest `PUSHINTn`,
byte strings as the narrowest `PUSHDATAn`. The interop service is
`ApplicationEngine.System_Contract_Call` (`System.Contract.Call`), emitted as
`41` followed by the four bytes `627d5b52`.

| Element | `verify` (proxy tail) | `executeUserOp` (entry tail) |
| --- | --- | --- |
| Argument count | `11` (`PUSH1`) | `12` (`PUSH2`) |
| `PACK` | `c0` | `c0` |
| Call flags | `15` (`PUSH5`, `CallFlags.ReadOnly`) | `1f` (`PUSH15`, `CallFlags.All`) |
| Method | `0c06` + `766572696679` | `0c0d` + `65786563757465557365724f70` |
| Core | `0c14` + 20 raw bytes | `0c14` + 20 raw bytes |
| Syscall | `41627d5b52` | `41627d5b52` |
| Length | 38 bytes (`ProxyTail`) | 45 bytes (`EntryTail`) |

The two cached tails are `SmartAccountProtocol.ProxyTail =
CreateCallTail(1, CallFlags.ReadOnly, "verify")` and
`SmartAccountProtocol.EntryTail = CreateCallTail(2, CallFlags.All, "executeUserOp")`.
`UT_SmartAccountEnvelope.CallTailIsTheSharedSdkDynamicCallTail` pins the entry
tail to the bytes the shared SDK appends.

## 3. Application script shape

A transaction that acts for an account carries, as its `Script` and nothing
else:

```
operationLiteral || accountPush || EntryTail
```

| Part | Bytes | Content |
| --- | --- | --- |
| `operationLiteral` | variable | pushes that build exactly one `Array`, the operation (section 4) |
| `accountPush` | 22 | `0c14` + the 20 raw account bytes (`AccountPushHeader`) |
| `EntryTail` | 45 | the call tail of section 2 |

Nothing precedes the literal and nothing follows the tail. The operation is
carried in the script because the witness design keeps `verify(accountId)`
argument-free: the core reads the operation back from `tx.Script` during the
witness check. `executeUserOp` itself receives the operation as its second
argument.

The exported entry is the two-parameter method declared in the IDL,
`executeUserOp(accountId: Hash160, operation: Array) -> Any` with
`callFlags: All`; in the source it is `SmartAccount.ExecuteUserOp`
(`RequiredCallFlags = CallFlags.All`).

The shared SDK produces this layout with
`buildExecutionScript(accountId, operation, context)` in
`shared/nativeSmartAccount.mjs`, which is
`dynamicCall(core, "executeUserOp", [accountId, operation])`: `encode` pushes
the arguments in reverse order, so the operation literal comes first, then the
account push, then `PUSH2 PACK PUSH15 PUSHDATA1 "executeUserOp" PUSHDATA1 core
SYSCALL`. The native entry tail is defined to be those same bytes.

### Retired shapes

- The batch entry `executeUserOps`, which put several operations behind one
  call, is retired: the IDL lists it under `retiredNativeSurface.methods` with
  `executeUserOp` as its replacement, the core has no such method, and a script
  that calls it does not end with `EntryTail` and is refused.
- The ABI 2 four-argument envelope and its parser are removed together with the
  page that described them; the operation now travels as the single literal of
  section 3, not as an envelope of separately pushed parameters.

## 4. Entry recognition

`SmartAccountProtocol.ValidateEntryScript(accountId, script)` is the only
reader of the transaction script. It is called from `SmartAccount.Verify`
(step 4 of section 9) with the script of the transaction being witnessed.
`executeUserOp` never reads a script; it runs `ValidateOperation` (section 5)
on the operation it is given.

The tail and the account are compared by bytes and never decoded; only the
bytes before the account push are decoded, and only as literal pushes. No byte
of the script is executed, jumped or called.

| # | Rule | Source | Refusal (`FormatException`) |
| --- | --- | --- | --- |
| 1 | `accountId` is non-null and non-zero | `RequireIdentity` | `A zero account or custody identity is not permitted.` |
| 2 | Script length is 1 through `Transaction.MaxTransactionSize` (102400) | `ValidateEntryScript` | `The entry script length is outside the transaction domain.` |
| 3 | The script ends with the 45-byte `EntryTail` | `program.EndsWith(EntryTail)` | `The entry script must end with the single executeUserOp System.Contract.Call of this core.` |
| 4 | The 22 bytes before the tail are `0c14` + the raw `accountId` | `AccountPushHeader`, byte compare | `The entry script must call executeUserOp for this account.` |
| 5 | The literal is at most `2 * OperationEncodedSizeMax` (32768) bytes long | `OperationEncodedSizeMax` | `The operation literal is outside the operation size bound.` |
| 6 | The literal decodes to exactly one `Array` | `DecodeOperationLiteral` | see below |
| 7 | That `Array` is a valid operation | `ValidateOperation` | section 5 |

Rules 3 and 4 refuse every other account, entrypoint, core, flag set and
syscall, a second call, and any trailing byte. Because the comparison is by
bytes, an equivalent but wider spelling (for example `PUSHINT8 0f` for the
flags, or `PUSHDATA2` for the account) is not the tail and is refused.

`DecodeOperationLiteral` first parses the literal in strict mode
(`new Script(literal, true)`), so an operand that runs past the end of the
literal is refused before any value is built (`BadScriptException` becomes
`FormatException`: `The operation literal is not a well formed program.`). It
then walks the instructions with a whitelist:

| Opcode | Effect |
| --- | --- |
| `PUSHNULL`, `PUSHT`, `PUSHF` | `Null`, `True`, `False` |
| `PUSHM1`..`PUSH16` | the small `Integer` of the opcode |
| `PUSHINT8`..`PUSHINT256` | `ReadInteger` |
| `PUSHDATA1`, `PUSHDATA2`, `PUSHDATA4` | `ReadData` |
| `NEWARRAY0` | an empty `Array` |
| `PACK` | `Pack` |
| anything else | `FormatException`: `The entry script carries an instruction outside the operation literal.` |

The last row removes every jump, `CALL`, `SYSCALL`, arithmetic, conversion and
stack manipulation; `NEWSTRUCT0` is absent too, so the decoder can only build
`Array` containers. When the walk ends, exactly one item, an `Array`, must be
on the stack (`The entry script must carry exactly one operation.`), which
refuses a value pushed before the operation or left unpacked.

- `ReadInteger`: the operand is read as a little-endian signed value. A value
  in `-1..16` must not use a `PUSHINT` opcode. Otherwise the opcode width must
  be the smallest of 1, 2, 4, 8, 16, 32 bytes that holds the minimal two's
  complement form of the value, and the operand must be exactly that long.
- `ReadData`: `PUSHDATA1` only up to 255 bytes, `PUSHDATA2` only above 255,
  `PUSHDATA4` only above 65535. The operand is copied, so the operation never
  aliases the script. Its size is bounded by the field validation.
- `Pack`: the stack top must be an `Integer` count with `1 <= count <
  stack.Count`, so a `PACK` never consumes the whole stack and never
  materializes more than the script contains. The `count` values below it
  become the elements of a new `Array`, element 0 being the value directly
  below the count. A zero count is refused: `NEWARRAY0` is the only accepted
  empty container (`PUSH0 PACK` is not). The SDK pushes elements in reverse
  order for this reason.

The same tests cover the decoder and the recognition rules:
`UT_SmartAccountEnvelope` (here in `tests/Neo.UnitTests/SmartContract/Native/`,
editable copy `tests/SmartAccount.Native.Tests/` in neo-os-aa). They pin the
tail and the proxy script, and refuse a substituted account, flags, method,
core or syscall, a different argument count, a prefix or suffix instruction,
two calls, an unused pushed value, a jump, appended calls and pushes, wider
spellings, `PUSH0 PACK`, executable or noncanonical initializers, every
truncation, the historical six-field operation and an oversized operation.

## 5. UserOperation: the 13 fields

The operation is an exact `Array` (a `Struct` is refused) with
`UserOperationFieldCount` = 13 elements. `SmartAccountProtocol.ValidateOperation`
checks them in table order; a wrong type or count is `SA_OPERATION_FIELD_COUNT`
for the count and `SA_OPERATION_MALFORMED` otherwise, each raised as a
`FormatException` whose message is the code.

| # | Constant (`SmartAccountModuleProtocol`) | VM type | Rule | Refused as |
| --- | --- | --- | --- | --- |
| 0 | `OpVersion` | `Integer` | exactly `ModuleProtocolVersion` = 4 | `SA_PROTOCOL_VERSION` |
| 1 | `OpTarget` | `ByteString` | exactly 20 bytes, not all zero (raw `UInt160` of the target contract) | `SA_OPERATION_MALFORMED` |
| 2 | `OpMethod` | `ByteString` | 1 through `MethodBytesMax` (128) bytes, strict UTF-8 (`Utility.StrictUTF8`) | `SA_OPERATION_MALFORMED` |
| 3 | `OpArgs` | `Array` | at most `ArgsCountMax` (64) elements; tree rules below; at most `ArgsSerializedSizeMax` (4096) bytes and `ArgsSerializedItemsMax` (4096) items | `SA_OPERATION_MALFORMED` |
| 4 | `OpNonce` | `Integer` | `0 <= nonce < 2^255` (`MaxNonce`); packed `channel << 64 | sequence` (section 7) | `SA_NONCE_INVALID` |
| 5 | `OpNonceSubkey` | `ByteString` | exactly `NonceSubkeySize` (32) bytes | `SA_OPERATION_MALFORMED` |
| 6 | `OpDeadline` | `Integer` | `0 <= deadline < 2^255`; a millisecond timestamp compared with `Now(engine)` (section 8) | `SA_DEADLINE_EXPIRED` |
| 7 | `OpValidatorId` | `Integer` | UInt64 (`RequireUnsigned64`); 0 is the built-in custody route | `SA_OPERATION_MALFORMED` |
| 8 | `OpCredentialGeneration` | `Integer` | UInt64 and at least 1 (`RequireCredentialGeneration`) | `SA_OPERATION_MALFORMED` |
| 9 | `OpAuthorityEpoch` | `Integer` | UInt64 | `SA_OPERATION_MALFORMED` |
| 10 | `OpConfigurationNonce` | `Integer` | UInt64 | `SA_OPERATION_MALFORMED` |
| 11 | `OpSignature` | `ByteString` | 1 through `SignatureBytesMax` (8192) bytes; replaced by the empty `ByteString` in the digest input | `SA_OPERATION_MALFORMED` |
| 12 | `OpHookProofs` | `Array` | at most `HookProofsEntriesMax` (8) entries, each a 2-element `Array` `[Integer hookId, ByteString proof]`; `hookId` in `1..2^64-1`, strictly ascending; at most `HookProofBytesMax` (4096) proof bytes in total (`ValidateHookProofs`) | `SA_PROOF_INVALID` |

Rules shared by all fields:

- The whole operation is bounded twice, by `RequireOperationEncoding`, which
  runs the platform `BinarySerializer.Serialize`: the signed operation and the
  canonical unsigned operation (field 11 blanked, section 6) must each be at
  most `OperationEncodedSizeMax` (16384) bytes and `OperationEncodedItemsMax`
  (16384) items. 16384 is the sum of the three sub-limits (args 4096 +
  signature 8192 + hook proofs 4096) and acts as a backstop; an operation that
  maxes several of them together is refused by it. The comment of the constant
  says so. `executeUserOp` inherits the bound because it validates every
  operation it receives.
- The argument tree (`ValidateArgument(item, depth)`): leaves are `Null`,
  `Boolean`, `Integer` and `ByteString`; a container must be an `Array` (a
  `Struct` is refused by exact type). The top-level array is depth 0 and an
  `Array` reached at depth `ArgsDepthMax` (8) is refused. `Buffer`, `Map`,
  `Pointer`, `InteropInterface` and any other type are refused.
- A compound value that appears twice in the argument tree, including a cycle,
  is refused: `BinarySerializer.Serialize` tracks compound items by reference
  and throws, which `RequireOperationEncoding` turns into
  `SA_OPERATION_MALFORMED`. Equal but independent arrays are accepted.
- No type coercion happens: a `Boolean` or `ByteString` is never read as an
  `Integer`.
- Field 11 is opaque to the shape check and meaningful only to the route. The
  built-in route (validator id 0) expects the serialized `Array`
  `[4, 0, 1, [[script, signature]]]`, with one canonical P-256 signature script
  and one 64-byte signature over the digest (`VerifyBuiltInOperationSignature`,
  `VerifyCustodySignature`). A validator module reads the bytes itself.
- Field 12 is carried, never interpreted. During authorization the core only
  requires every `hookId` to name an installed hook of the account
  (`ValidateOperationAsync`, otherwise `SA_PROOF_INVALID`).

The decoded operation is returned as a `SmartAccountProtocol.ValidatedOperation`
carrying the operation tree, the authenticated fields (`OperationFields`:
validator id, credential generation, authority epoch, configuration nonce,
nonce), the strictly decoded method name, the signed wire bytes and the
canonical unsigned bytes. One validation yields all of them; no later step
re-validates the same operation.

## 6. Bytes to sign: the digest

```
digest = SHA256( domain[106] || canonicalUnsignedOperation )
```

- `canonicalUnsignedOperation` is `ValidatedOperation.UnsignedBytes`: the
  canonical `BinarySerializer` encoding of the 13 fields with field 11 replaced
  by the empty `ByteString`. `ValidatedOperation.SignedBytes` is the encoding
  with the signature, which the validator callbacks and the hooks receive.
- `domain` is the fixed 106-byte layout written by
  `SmartAccountProtocol.ComputeOperationDigest(network, coreHash, accountId, fields, canonicalUnsigned)`
  (`OperationDigestDomainSize = 106`):

| Offset | Size | Content |
| --- | --- | --- |
| 0 | 29 | UTF-8 `NeoSmartAccount/UserOperation` (`UserOperationDomain`) |
| 29 | 1 | protocol version `Version` = 4 |
| 30 | 4 | network magic, `U32LE` (`ProtocolSettings.Network`) |
| 34 | 20 | native core hash, raw |
| 54 | 20 | `accountId`, raw |
| 74 | 8 | `validatorId`, `U64BE` |
| 82 | 8 | `credentialGeneration`, `U64BE` |
| 90 | 8 | `authorityEpoch`, `U64BE` |
| 98 | 8 | `configurationNonce`, `U64BE` |

SHA-256 runs exactly once over the concatenation (`IncrementalHash`); there is
no varint, no decimal text and no other hashing step. The digest commits to the
network, the core, the account, the target, the method, the arguments, the
nonce (therefore to its channel and sequence), the deadline, the validator
route with its credential generation, both counters and the hook proofs. Only
the signature bytes are excluded.

`ValidatedOperation.ComputeDigest` is the per-operation call. Two read-only
entries return the digest: `getOperationDigest(accountId, operation)`
(`GetOperationDigest`, `ReadStates`, requires the account to exist) answers the
exact bytes a signer must sign, and `validateUserOp(accountId, operation)`
(`ValidateUserOp`) returns `[accepted, digest]`, reporting the digest even when
it answers `false`. The built-in route verifies its signature with `VerifyHash`
over these 32 bytes, with no second SHA-256 (`VerifyCustodySignature`).

## 7. Relation to the nonce channel

Field 4 is a packed nonce, `channel << 64 | sequence`, with a 191-bit channel
(`ChannelMask`) and a 64-bit sequence (`UInt64Mask`); its upper bound is
`MaxNonce` = 2^255. A signer never chooses the channel; it is derived from the
routing fields.

`SmartAccountProtocol.ComputeNonceNamespaceDigest` builds a 97-byte layout
(`NonceNamespaceDomainSize`) and hashes it once:

| Offset | Size | Content |
| --- | --- | --- |
| 0 | 1 | protocol version `Version` = 4 |
| 1 | 20 | native core hash, raw |
| 21 | 20 | `accountId`, raw |
| 41 | 8 | `authorityEpoch`, `U64BE` |
| 49 | 8 | `validatorId`, `U64BE` |
| 57 | 8 | `credentialGeneration`, `U64BE` |
| 65 | 32 | `nonceSubkey` (field 5) |

`DeriveChannel` takes the 24 bytes `digest[8] & 0x7F || digest[9..31]` as the
channel, big-endian, so the top bit is clear.
`SmartAccountProtocol.SequenceFromNonce` is the low 64 bits of field 4.

Each channel has its own sequence, counted from 0:

- The cursor is stored under `PrefixNonceCursor` (0x56) + `accountId` + channel
  (24 bytes big-endian) and holds the next accepted sequence; a missing row is
  0 (`ReadNonceCursor`, `WriteNonceCursor`). The value `2^64`
  (`NonceExhaustionSentinel`) marks an exhausted channel and is never a usable
  sequence.
- The full 32-byte namespace digest is stored under `PrefixNonceNamespace`
  (0x5C) + `accountId` + channel when the channel is first used. A stored row
  that differs from the derived digest is `SA_NONCE_CHANNEL_COLLISION`
  (`AssertOperationNonceNamespace`), so a truncation collision fails closed.
- `ConsumeOperationNonce` runs after authorization in `executeUserOp`: it
  writes the 0x5C row and emits `NonceChannelOpened` on first use, then stores
  `sequence + 1`, or the sentinel and `NonceChannelExhausted` when the channel
  would pass 2^64. There is no wrap-around.

A different nonce subkey, validator, credential generation or authority epoch
yields a different channel and therefore an independent sequence starting at
0. `getNonce(accountId, validatorId, nonceSubkey)` (`GetNonce`) answers
`(channel << 64) | cursor` for the account's current epoch, or the raw sentinel
for an exhausted channel; `getNonceSequence(accountId, channel)`
(`GetNonceSequence`) answers the cursor of an explicit channel, which
`EncodeChannel` accepts only below 2^191.

## 8. Relation to deadline and counters at admission

`SmartAccount.AdmitOperation(engine, accountId, control, operation)` decides
whether an operation is admissible for the account it names. It is the same
check for the witness pass, `validateUserOp` and `executeUserOp`, in this
order:

| # | Rule | Source | Error |
| --- | --- | --- | --- |
| 1 | `Now(engine) <= operation.Deadline` | `AdmitOperation` | `SA_DEADLINE_EXPIRED` |
| 2 | field 9 equals the account's `AuthorityEpoch` | `RequireNonceChannel` | `SA_EPOCH_STALE` |
| 3 | field 10 equals the account's `ConfigurationNonce` | `RequireNonceChannel` | `SA_CONFIGURATION_NONCE_STALE` |
| 4 | the upper bits of field 4 equal the channel derived from the operation's own fields 5, 7, 8 and 9 | `RequireNonceChannel` | `SA_NONCE_INVALID` |
| 5 | the channel cursor is not the sentinel | `AdmitOperation` | `SA_NONCE_EXHAUSTED` |
| 6 | the sequence equals the cursor | `AdmitOperation` | `SA_NONCE_INVALID` |
| 7 | a stored 0x5C row equals the derived namespace digest | `AssertOperationNonceNamespace` | `SA_NONCE_CHANNEL_COLLISION` |

`Now(engine)` is the persisting block's timestamp, or the current header's
timestamp. The result includes the operation digest computed with the current
network magic (`operation.ComputeDigest`).

These errors are `InvalidOperationException` raised through `Require`; the
shape errors of sections 4 and 5 are `FormatException`. Admission reads state
and writes nothing. A freeze, a thaw, a reset or a configuration transition
advances the counters (`AccountControl.Advance`, `AccountControl.AdvanceAuthority`),
so every operation signed for the previous values is refused by rule 2 or 3
before any credential is looked at.

## 9. Relation to the witness

- The account's address is the proxy address of section 1. Its witness is
  `{ invocationScript: empty, verificationScript: proxy script }` (the shared
  SDK's `proxyWitness`), and the proxy is never the fee payer of the
  transaction (`tx.Sender != address`, `RequireProxyWitnessOfTransaction`).
- Under the `Verification` trigger the proxy script calls `verify(accountId)`
  (`SmartAccount.Verify`, `RequiredCallFlags = CallFlags.ReadOnly`). The core
  requires a transaction container, then the caller to be the exact proxy
  script, enters the account, requires it to exist and be `Active`
  (`SA_ACCOUNT_NOT_FOUND`, `SA_ACCOUNT_STATUS`), recognizes the transaction
  script with `ValidateEntryScript` (section 4) and runs `AdmitOperation`
  (section 8). It does not verify a signature, does not call a module, does not
  consume the nonce and writes nothing.
- Authorization happens once, in `executeUserOp` under the `Application`
  trigger: it validates the operation argument, repeats the admission, then
  verifies the credentials (section 10). A transaction whose witness passed is
  therefore not yet an authorized operation.
- Signer scopes and witness rules never make an account proxy a witness. Under
  `HF_SmartAccountV1`, `ApplicationEngine.CheckWitnessInternal` answers `false`
  for the native core hash, routes the proxy of the entered account to
  `IsWitnessAuthorized` (true only for the target frame of its own dispatch,
  with no module callback open), and answers `false` for a signer whose witness
  carries a proxy script (`IsProxyVerificationScript`).
- Under the `Application` trigger, `verify` answers only the account's own
  proxy called directly by that target frame
  (`RequireProxyFrameCalledByTargetDispatch`, `IsTargetAuthorized`).

## 10. Order of `executeUserOp`

`SmartAccount.ExecuteUserOp` (`CallFlags.All`, `CpuFee = BaseCpuFee`) runs one
operation in this order:

| # | Step | Source |
| --- | --- | --- |
| 1 | `Application` trigger, valid account id, enter the account (re-entrancy refused) | `RequireApplication`, `RequireAccountId`, `EnterAccount` |
| 2 | validate the 13-field operation; the account exists and is `Active` | `ValidateOperation`, `RequireControl`, `RequireActive` |
| 3 | admission: deadline, epoch, configuration nonce, channel, cursor, namespace; digest | `AdmitOperation` |
| 4 | authorization, the only place it happens; the routed validator also plans the hooks | `ValidateOperationAsync`, `ValidateAsync` |
| 5 | consume the nonce, whatever the target will answer | `ConsumeOperationNonce` |
| 6 | pre-hooks in snapshot order | `CallHookPreChecksAsync` |
| 7 | target dispatch, with a deep copy of the arguments; the core itself is never a target (`SA_PHASE_VIOLATION`) | `EnterTarget`, `CallFromNativeContractRawAsync` |
| 8 | post-hooks in reverse snapshot order | `CallHookPostChecksAsync` |
| 9 | completion callbacks of the approved composite members, then of the routed validator | `CallValidatorCompletionsAsync` |
| 10 | the code of every module that approved or ran is still the installed one; `UserOpExecuted` | `AssertCodeBindingsAtCommit`, `Notify` |

A target that answers `false` is a normal result and still runs steps 8 to 10.
Any refusal or fault fails the whole transaction, including the nonce
consumption of step 5.

## 11. Canonical example

Inputs (the pinned vector file of the protocol repository,
`tests/SmartAccount.Native.Tests/TestFile/smartaccount-v4-vectors.json`,
generated by an independent Python implementation and checked by
`UT_SmartAccountProtocol` and `UT_SmartAccountEnvelope`):

- network `305419896` (`0x12345678`);
- custody `0x202122232425262728292a2b2c2d2e2f30313233`;
- salt `404142434445464748494a4b4c4d4e4f505152535455565758595a5b5c5d5e5f` (32 bytes);
- the operation `[4, core, "ping", [], 0, 32 zero bytes, 1700000000000, 0, 1, 1, 0, 64 bytes of 0x11, []]`
  (fields 0 to 12 in order; validator id 0 is the built-in route, authority
  epoch 1, configuration nonce 0).

Results:

- account id `0xf2125dfcd4f8992f79231d8c175fc499baa10130`;
- proxy address `0x944588b3e6d2aaf6f313969244f6715b68272598`;
- proxy verification script (60 bytes):
  `0c143001a1ba99c45f178c1d23792f99f8d4fc5d12f211c0150c067665726966790c148480150c393799ced53e53c5fa7e7d22f0c38d3941627d5b52`;
- canonical unsigned operation (93 bytes):
  `400d21010428148480150c393799ced53e53c5fa7e7d22f0c38d39280470696e67400021002820000000000000000000000000000000000000000000000000000000000000000021060068e5cf8b012100210101210101210028004000`;
- digest:
  `ea343cab9b765672846e6023bc911fd7137b0871b473cb895603ac76fd8fbbde`.

The entry script of the signed operation is 214 bytes, built from these three
parts:

```
operationLiteral (147 bytes)
c20c401111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111110111110030068e5cf8b0100000c20000000000000000000000000000000000000000000000000000000000000000010c20c0470696e670c148480150c393799ced53e53c5fa7e7d22f0c38d39141dc0

accountPush (22 bytes)
0c143001a1ba99c45f178c1d23792f99f8d4fc5d12f2

EntryTail (45 bytes)
12c01f0c0d65786563757465557365724f700c148480150c393799ced53e53c5fa7e7d22f0c38d3941627d5b52
```

The literal pushes the 13 fields in reverse order, `NEWARRAY0` for the empty
hook proofs first and the signature last, and ends with `PUSH13 PACK` (`1dc0`).

This is an encoding vector. Its target is the core itself, which `executeUserOp`
refuses (`SA_PHASE_VIOLATION`), its nonce `0` is not a packed nonce of any
channel, and its signature is a placeholder: the operation is recognized and
digested, but never admissible. For this page the vector was rebuilt with the
shared SDK codec (`shared/nativeSmartAccount.mjs`) and with an independent
SHA-256 over the 106-byte and 97-byte layouts; both reproduce the values above.

## 12. Errors raised by the wire-format checks

| Code | Raised by | Condition |
| --- | --- | --- |
| `SA_OPERATION_FIELD_COUNT` | `ValidateOperation` | not an `Array` of 13 elements |
| `SA_PROTOCOL_VERSION` | `ValidateOperation` | field 0 is not 4 |
| `SA_OPERATION_MALFORMED` | `ValidateOperation`, `ValidateEntryScript` helpers | any field rule of section 5; non-zero account id |
| `SA_PROOF_INVALID` | `ValidateHookProofs`, `ValidateOperationAsync` | field 12 shape; a `hookId` that is not an installed hook |
| `SA_NONCE_INVALID` | `ValidateOperation`, `RequireNonceChannel`, `AdmitOperation` | field 4 out of range; wrong channel; wrong sequence |
| `SA_DEADLINE_EXPIRED` | `ValidateOperation`, `AdmitOperation` | field 6 out of range; deadline passed |
| `SA_EPOCH_STALE` | `RequireNonceChannel` | field 9 is not the current authority epoch |
| `SA_CONFIGURATION_NONCE_STALE` | `RequireNonceChannel` | field 10 is not the current configuration nonce |
| `SA_NONCE_EXHAUSTED` | `AdmitOperation` | the channel cursor is the sentinel |
| `SA_NONCE_CHANNEL_COLLISION` | `AssertOperationNonceNamespace`, `EncodeChannel` | stored and derived namespace digests differ; channel out of range |
| `SA_PHASE_VIOLATION` | `ExecuteUserOp`, `EnterTarget` | the target is the core itself |
| `SA_REENTRANCY_FORBIDDEN` | `EnterAccount` | an account is already entered |
| `SA_ACCOUNT_NOT_FOUND`, `SA_ACCOUNT_STATUS` | `RequireControl`, `Verify`, `RequireActive` | unknown account; not `Active` |
| `SA_UNAUTHORIZED` | `RequireProxyWitnessOfTransaction`, `RequireProxyFrameCalledByTargetDispatch`, `RequireApplication` | witness asked by anything but the exact proxy script; proxy is the fee payer; wrong trigger |

## Referenced source symbols

Native contract (`contracts/native/SmartAccount/`, neo-os-aa checkout; generated
copies under `src/Neo/SmartContract/Native/` here):

- `SmartAccountProtocol.cs`: `Version`, `AccountIdentityDomain`,
  `SaltMinBytes`, `SaltMaxBytes`, `ServiceHash`, `AccountPushHeader`,
  `AccountPushLength`, `CreateCallTail`, `ProxyTail`, `EntryTail`,
  `GetAccountId`, `CreateVerificationScript`, `GetAccountAddress`,
  `IsProxyVerificationScript`, `ValidateEntryScript`, `DecodeOperationLiteral`,
  `Pack`, `ReadInteger`, `ReadData`, `UserOperationDomain`,
  `OperationDigestDomainSize`, `ComputeOperationDigest`, `OperationFields`,
  `ValidatedOperation` (`SignedBytes`, `UnsignedBytes`, `NonceSubkey`,
  `Deadline`, `ComputeDigest`), `ValidateOperation`, `RequireOperationEncoding`,
  `ValidateHookProofs`, `ValidateArgument`, `UInt64Mask`, `ChannelMask`,
  `MaxNonce`, `NonceNamespaceDomainSize`, `ComputeNonceNamespaceDigest`,
  `DeriveChannel`, `EncodeChannel`, `SequenceFromNonce`, `RequireNonceValue`,
  `UInt64`, `RequireCredentialGeneration`, `RequireUnsigned64`,
  `RequireIdentity`.
- `SmartAccountModuleProtocol.cs`: `ModuleProtocolVersion`,
  `UserOperationFieldCount`, `OpVersion`..`OpHookProofs`, `NonceSubkeySize`,
  `NonceChannelSize`, `MethodBytesMax`, `ArgsCountMax`, `ArgsDepthMax`,
  `ArgsSerializedSizeMax`, `ArgsSerializedItemsMax`, `SignatureBytesMax`,
  `HookProofsEntriesMax`, `HookProofBytesMax`, `OperationEncodedSizeMax`,
  `OperationEncodedItemsMax`, `PrefixNonceCursor`, `PrefixNonceNamespace`,
  `ErrorProtocolVersion`, `ErrorOperationMalformed`, `ErrorOperationFieldCount`,
  `ErrorProofInvalid`, `ErrorNonceInvalid`, `ErrorNonceExhausted`,
  `ErrorNonceChannelCollision`, `ErrorDeadlineExpired`, `ErrorEpochStale`,
  `ErrorConfigurationNonceStale`, `ErrorAccountNotFound`, `ErrorAccountStatus`,
  `ErrorReentrancyForbidden`, `ErrorPhaseViolation`, `ErrorUnauthorized`.
- `SmartAccount.Execution.cs`: `NonceExhaustionSentinel`, `ReadNonceCursor`,
  `WriteNonceCursor`, `AssertOperationNonceNamespace`, `RequireNonceChannel`,
  `AdmitOperation`, `ConsumeOperationNonce`, `GetNonce`, `GetNonceSequence`,
  `ResolveCredentialGeneration`, `VerifyBuiltInOperationSignature`,
  `VerifyCustodySignature`, `ValidateAsync`, `ValidateOperationAsync`,
  `GetOperationDigest`, `ValidateUserOp`, `ExecuteUserOp`,
  `CallHookPreChecksAsync`, `CallHookPostChecksAsync`,
  `CallValidatorCompletionsAsync`, `Verify`,
  `RequireProxyFrameCalledByTargetDispatch`, `RequireProxyWitnessOfTransaction`.
- `SmartAccount.cs`: `BaseCpuFee`, `Now`, `RequireApplication`,
  `RequireAccountId`, `RequireControl`, `RequireActive`, `Require`,
  `CreateAccountCoreAsync`.
- `SmartAccountRecords.cs`: `AccountControl` (`Create`, `Advance`,
  `AdvanceAuthority`).
- `SmartAccountInvocationContext.cs`: `EnterAccount`, `EnterTarget`,
  `IsTargetAuthorized`, `IsWitnessAuthorized`.

Platform (`src/Neo/` here):

- `Extensions/VM/ScriptBuilderExtensions.cs`: `EmitDynamicCall`, `EmitSysCall`.
- `SmartContract/ApplicationEngine.Contract.cs`:
  `ApplicationEngine.System_Contract_Call`.
- `SmartContract/ApplicationEngine.cs`: `AddNativeCpuFee`;
  `SmartContract/ApplicationEngine.Crypto.cs`: `CheckSigPrice`;
  `SmartContract/ApplicationEngine.Runtime.cs`: `CheckWitnessInternal`.
- `SmartContract/BinarySerializer.cs`: `Serialize`.
- `SmartContract/Contract.cs`: `CreateSignatureRedeemScript`;
  `SmartContract/Helper.cs`: `GetContractHash`, `IsSignatureContract`,
  `ToScriptHash`.
- `Network/P2P/Payloads/Transaction.cs`: `MaxTransactionSize`.

IDL and SDK (neo-os-aa checkout): `docs/proposals/smartaccount-v4.1.idl.json`
(`executeUserOp`, `verify`, `getOperationDigest`, `validateUserOp`, `getNonce`,
`getNonceSequence`, `retiredNativeSurface`), `shared/nativeSmartAccount.mjs`
(`createProtocolCodec`, `buildExecutionScript`, `dynamicCall`, `encode`),
`shared/proxyWitness.mjs` (`proxyWitness`).

Tests: `tests/Neo.UnitTests/SmartContract/Native/UT_SmartAccountEnvelope.cs`
(here; the editable copy in neo-os-aa is
`tests/SmartAccount.Native.Tests/UT_SmartAccountEnvelope.cs`),
`tests/SmartAccount.Native.Tests/UT_SmartAccountProtocol.cs`,
`tests/SmartAccount.Native.Tests/TestFile/smartaccount-v4-vectors.json`
(neo-os-aa checkout).
