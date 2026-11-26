# Native SmartAccount module admission and code identity

## Purpose and status

This page describes what the native SmartAccount core checks before it binds
a module contract to an account, what it records about that contract, and how
it keeps that record honest afterwards. It follows the source as implemented:
`SmartAccountModulePolicy.cs` holds the admission rules, `InstallModuleCoreAsync`
in `SmartAccount.Modules.cs` runs them in order, and `ModuleInstance` in
`SmartAccountRecords.cs` is the stored result. Admission checks the declared
format only. Spending limits, recovery delay, threshold weights and hook
order are policies of the installed modules, not of the core.

The entries that install, reconfigure and remove an instance are governance
landings: who may call them is tabled on the
[account-state page](smartaccount-account-state.md).

## Module types and caps

| Code | Name | Meaning for the core | Cap per account |
| --- | --- | --- | --- |
| 1 | `validator` | may validate operations; may declare `governance`, `hookPlanner`, `compositeLayer` | 32 (`MaxValidatorModuleInstances`) |
| 4 | `hook` | runs `preCheck` and `postCheck` around the target call | 8 (`MaxHookModuleInstances`) |
| 5 | `recovery` | the recovery seat: never routed, alone allowed to reset | 1 (`MaxRecoveryModuleInstances`) |

- The codes are `ModuleTypeCodeValidator`, `ModuleTypeCodeHook` and
  `ModuleTypeCodeRecovery`; any other code is
  `SA_MODULE_TYPE_UNSUPPORTED` (`IsModuleTypeCode`,
  `RequireModuleTypeCode`).
- The read entries take the name (`"validator"`, `"hook"`, `"recovery"`)
  through `ModuleTypeCodeFromName`; events report it through
  `ModuleTypeName`.
- A cap reached refuses with `SA_MODULE_LIMIT_VALIDATOR`,
  `SA_MODULE_LIMIT_HOOK` or `SA_MODULE_LIMIT_RECOVERY`
  (`MaxModuleInstancesOfType`, `ModuleLimitErrorOfType`).
- At most one validator may declare `hookPlanner`; a second is
  `SA_MODULE_LIMIT_PLANNER`.

## Install: the checks in order

`installModule(accountId, moduleType, moduleContractHash, initData)` and an
install action both end in `InstallModuleCoreAsync`. Nothing is written until
step 12.

1. `initData` has at most `ArgsCountMax` (64) entries, else
   `SA_OPERATION_MALFORMED`.
2. The per-type cap above.
3. `RequireDeployed`: a zero address, the core itself, any native contract or
   a policy-blocked contract is `SA_OPERATION_MALFORMED`; an undeployed address
   is `SA_MODULE_NOT_INSTALLED`.
4. The NEF script is not empty and the manifest name is not empty, else
   `SA_MODULE_CODE_BINDING_MISMATCH`.
5. `CaptureCodeBinding` records the contract hash, the deployment id and the
   update counter, and `NefSha256` from `CodeHash`.
6. `BindProfileAsync` reads the module's profile (next section). It also
   fills the six capability flags and `ProfileSha256`.
7. An install action names a 32-byte `profileDigest`; it must equal
   `ProfileSha256`, else `SA_MODULE_CODE_BINDING_MISMATCH`. `installModule`
   names none.
8. `ModuleRevision` and `CredentialGeneration` both start at 1.
9. Unless the profile declares `instanceIsolation`, the account must not
   already hold an instance of the same type with the same contract, else
   `SA_MODULE_INSTANCE_ISOLATION_REQUIRED` (`FindModuleIdByContract`).
10. A new planner requires that the account has none (`FindHookPlanner`).
11. `AllocateModuleId` takes the next id; the account can never run out
    silently.
12. The instance is saved under `0x52` with its `0x53` index row
    (`SaveModuleInstance`), `onInstall(accountId, moduleId, moduleType,
    initData)` runs, then `ModuleInstanceInstalled` and `ModuleInstalled` are
    sent.

A fault of `onInstall` fails the whole transaction, so the instance, the id
and the nonce advance of the entry are all rolled back.

## Code identity: SHA-256 of the NEF alone

`CodeHash(contract)` is the SHA-256 of the serialized NEF
(`contract.Nef.ToArray().Sha256()`): header, script, tokens and checksum. The
manifest is not an input. The manifest side of the identity is carried by
`ProfileSha256` (the digest of the profile text the code returned) and by the
deployment id and update counter. Nothing derived from a source file name or
from the deployment transaction is recorded.

## Profile binding

`BindProfileAsync` calls `getModuleProfile()` on the module once, with
`CallFlags.ReadStates` and no arguments. The method must be declared safe and
return `String` (`RequireMethod`). The steps:

1. The reply is a `ByteString` of 1 to `ModuleProfileBytesMax` (2048) bytes,
   else `SA_MODULE_CODE_BINDING_MISMATCH`. Those exact bytes are hashed.
2. The bytes decode as strict UTF-8 and parse as one JSON object, else
   `FormatException` carrying `SA_MODULE_CODE_BINDING_MISMATCH`.
3. `profileVersion` is a JSON number equal to `ModuleProfileVersion` (1).
4. `moduleType` is the name of the type the install names, else
   `SA_MODULE_TYPE_UNSUPPORTED`.
5. `contractName` equals the manifest name, else
   `SA_MODULE_CODE_BINDING_MISMATCH`.
6. `capabilities` is an object:
   - `instanceIsolation`, `thresholdMemberEligible` and `messageCapability`
     are required and must be JSON booleans (`RequireCapability`);
   - `governance` and `hookPlanner` are optional and true-only: absent means
     `false`, a present `false` or non-boolean is
     `SA_MODULE_CODE_BINDING_MISMATCH` (`OptionalCapability`);
   - `compositeLayer` is a JSON number, 0 or 1.
7. A hook or a recovery seat may declare none of `messageCapability`,
   `thresholdMemberEligible`, `governance` and `hookPlanner`, and its layer is
   0; otherwise `SA_MODULE_TYPE_UNSUPPORTED`.
8. The whole text must equal, character for character, the canonical string
   built from these values and the manifest name (`string.Equals(...,
   StringComparison.Ordinal)`), else `SA_MODULE_CODE_BINDING_MISMATCH`. So key
   order, spacing, duplicate keys and alternative spellings are all refused.
9. When the manifest declares `configure` with 4 parameters, its ABI is
   checked (table below) and the canonical `lifecycle` must list it.

The canonical string is:

```text
{"callbacks":[CALLBACKS],"capabilities":{"compositeLayer":LAYER[,"governance":true][,"hookPlanner":true],"instanceIsolation":BOOL,"messageCapability":BOOL,"thresholdMemberEligible":BOOL},"contractName":"NAME","lifecycle":["onInstall","onUninstall"[,"configure"]],"moduleType":"TYPE","profileVersion":1}
```

- `CALLBACKS` is `"preCheck","postCheck"` for a hook, empty for a recovery
  seat, and for a validator `"validateUserOp","onUserOpComplete"`, then
  `,"isValidSignature"` when `messageCapability` is true, then `,"planHooks"`
  when `hookPlanner` is true.
- `LAYER` is `0` or `1`; `BOOL` is `true` or `false`.
- `NAME` is the manifest name with the mandatory JSON escapes only
  (`EscapeProfileName`); `TYPE` is `validator`, `hook` or `recovery`.

The recovery seat shipped with the protocol declares (`RecoveryModule` in
`contracts/modules/RecoveryModule/`):

```text
{"callbacks":[],"capabilities":{"compositeLayer":0,"instanceIsolation":false,"messageCapability":false,"thresholdMemberEligible":false},"contractName":"RecoveryModule","lifecycle":["onInstall","onUninstall","configure"],"moduleType":"recovery","profileVersion":1}
```

## Callback ABI

`AssertCallbackAbi` runs at the end of profile binding. `RequireMethod` looks
the method up by name and parameter count and requires the return type, the
exact parameter types in order, and, where the table says so, the safe bit;
the offset must lie inside the script. A missing or deviating method is
`SA_MODULE_CODE_BINDING_MISMATCH`.

| Instance | Callback | Signature | Safe bit |
| --- | --- | --- | --- |
| all | `getModuleProfile` | `() -> String` | must be safe |
| all | `onInstall` | `(Hash160, Integer, Integer, Array) -> Void` | either |
| all | `onUninstall` | `(Hash160, Integer, Integer, Array) -> Void` | either |
| hook | `preCheck` | `(Hash160, Array) -> ByteArray` | either |
| hook | `postCheck` | `(Hash160, Array, Any, ByteArray) -> Void` | either |
| validator | `validateUserOp` | `(Hash160, ByteArray, Array) -> Boolean` | must be safe |
| validator | `onUserOpComplete` | `(Hash160, Array, Any) -> Void` | either |
| validator with `messageCapability` | `isValidSignature` | `(Hash160, Hash160, Integer, Integer, ByteArray, Array) -> Boolean` | must be safe |
| validator with `hookPlanner` | `planHooks` | `(Hash160, ByteArray, Array) -> Array` | must be safe |
| any, when declared | `configure` | `(Hash160, Integer, Integer, Array) -> Void` | either |

The three lifecycle callbacks and `configure` receive
`(accountId, moduleId, moduleType, data)` (`CallModuleLifecycleAsync`). The
core itself never calls `isValidSignature`: the native message entry is
retired and that callback is the public entry of the signing module (IDL
`retiredNativeSurface`, `lifecycle.callbacks`). A recovery seat is not routed:
the core calls only its lifecycle callbacks.

Replies are typed:

- `validateUserOp` must answer a VM `Boolean`, else `SA_CALLBACK_RETURN_TYPE`.
- `planHooks` must answer an `Array` that is a permutation of the installed
  hook ids, else `SA_PROOF_INVALID` (`RequireHookPlan`).
- `preCheck` answers `Null` (no data) or a `ByteString`; another type is
  `SA_CALLBACK_RETURN_TYPE`, and more than `HookDataBytesMax` (512) bytes is
  `SA_HOOK_DATA_TOO_LARGE`.

The callback flags, the engine bridge and the re-entrancy rules are on the
[callbacks page](smartaccount-native-callbacks.md).

## The instance record

One row per instance under prefix `0x52` plus `accountId` plus the 8-byte
big-endian `moduleId`, and one index byte under `0x53` plus `accountId` plus
the 1-byte type plus the `moduleId` (`SaveModuleInstance`). The value is a
positional `Array` of 16 items, `["SA:MI", 1, ...14 fields]`
(`ModuleInstance`):

| # | Field | Decode rule |
| --- | --- | --- |
| 0 | `ModuleType` | 1, 4 or 5 |
| 1 | `ContractHash` | 20 bytes, non-zero |
| 2 | `ContractId` | unsigned 64-bit |
| 3 | `UpdateCounter` | unsigned 64-bit |
| 4 | `NefSha256` | exactly 32 bytes |
| 5 | `ProfileSha256` | exactly 32 bytes |
| 6 | `ModuleRevision` | unsigned 64-bit, at least 1 |
| 7 | `CredentialGeneration` | unsigned 64-bit, at least 1 |
| 8 to 13 | `InstanceIsolation`, `MessageCapability`, `ThresholdMemberEligible`, `CompositeLayer`, `Governance`, `HookPlanner` | VM `Boolean` each |

Decoding applies the same canonical-codec rules as the account record
(`SmartAccountRecordCodec.Decode`). `getModule(accountId, moduleId)` returns
the 14 fields behind an 8-byte big-endian `moduleId`, 15 items in total, or an
empty `Array` when no instance has that id.

## Code identity while installed

`AssertCodeBinding(contract, module)` passes only when the contract exists and
its deployment id and update counter equal those of the record, else
`SA_MODULE_CODE_BINDING_MISMATCH`. A destroy-and-redeploy at the same address
gets a new deployment id, and every update bumps the counter, so both name
exactly the revision that was installed.

The core asserts it:

- before and after every callback (`CallModuleAsync`);
- before it accepts a contract as the governance caller
  (`TryRequireGovernanceCaller`) or the recovery seat (`RequireRecoverySeat`);
- at the end of an operation for every instance that approved or ran it
  (`AssertCodeBindingsAtCommit` through `AssertInstalledModuleBinding`), which
  also compares the hash, the two digests and the credential generation with
  the snapshot taken during validation.

An instance whose contract was updated therefore loses every authorization
the moment the core next looks at it; the row stays until it is removed.

## Reconfigure and remove

- `configureModule(accountId, moduleId, data)`: `data` at most 64 entries; the
  instance must exist; `ModuleRevision` must not be `ulong.MaxValue`; the
  contract must pass `RequireDeployed` and still declare `configure` with 4
  parameters. `ModuleRevision` is incremented and saved before the callback,
  then `configure(accountId, moduleId, moduleType, data)` runs and
  `ModuleInstanceConfigured` is sent.
- `removeModule(accountId, moduleId, deInitData)`: `deInitData` at most 64
  entries; `onUninstall` runs first, while the instance is still installed,
  then the `0x52` and `0x53` rows are deleted and `ModuleInstanceRemoved` and
  `ModuleRemoved` are sent.
- `revokeModuleCredentials(accountId, moduleId)` does not touch the code
  binding: it adds 1 to `CredentialGeneration`, which makes operations signed
  for the previous generation `SA_CREDENTIAL_STALE`.
- `resetAccount` deletes every instance without calling any module.

## Composite validation

A validator with `compositeLayer` 1 approves members through
`validateMember(accountId, memberId, operationDigest, operation)`. The core
checks, in order:

1. The account is `Active`, and the caller is the routed composite validator
   inside its own `validateUserOp` callback
   (`IsModuleAuthorized`, `CallbackModuleId`, `CallbackContract`).
2. `operationDigest` is 32 bytes equal to the digest of the operation of
   record, and `operation` encodes to the same signed bytes.
3. The parent instance is a validator with `CompositeLayer` whose credential
   generation equals the one captured with the operation.
4. The member is an installed validator with another contract hash, and
   declares `thresholdMemberEligible` and not `compositeLayer`: no nested
   composition.
5. Fewer than `MaxCompositeMemberValidators` (10) members were validated so far,
   approved or refused, and this member is new (`ValidatedMembers`).
6. `validateUserOp` is called on the member with the signed bytes and the
   digest, never the tree the parent forwards. An approval is recorded for
   the completion callbacks (`ApprovedIds`).

The approvals live in engine-local state for the one operation
(`OperationValidation`); the core stores no roster, weight or quorum.

## Read queries

| Method | Result |
| --- | --- |
| `getModules(accountId, moduleType, cursor, limit)` | `[ids, nextCursor, configurationNonce]`; ids ascend by module id; `limit` is 1 to 32 (`MinEnumerationLimit`, `MaxEnumerationLimit`), `cursor` is an unsigned 64-bit integer; `nextCursor` is the last id of a full page, else 0 |
| `getModule(accountId, moduleId)` | 15 items, or an empty `Array` |
| `isModuleInstalled(accountId, moduleType, moduleHash, additionalContext)` | `Boolean`; a zero hash is `false`; `additionalContext` is accepted and ignored |
| `getAuthorizedModuleId(accountId, phase)` | the module id of the callback in progress for that phase, else `-1` |

## Errors

| Code | Condition |
| --- | --- |
| `SA_MODULE_TYPE_UNSUPPORTED` | unknown type code, a profile of another type, a capability the type may not declare, revoking a non-validator |
| `SA_MODULE_LIMIT_VALIDATOR`, `SA_MODULE_LIMIT_HOOK`, `SA_MODULE_LIMIT_RECOVERY` | per-type cap reached; the validator code also bounds composite members |
| `SA_MODULE_LIMIT_PLANNER` | a second hook planner |
| `SA_MODULE_NOT_INSTALLED` | address not deployed; no instance with the id |
| `SA_MODULE_CODE_BINDING_MISMATCH` | empty NEF or manifest name; profile mismatch of any kind; callback ABI; declared digest; code identity drift |
| `SA_MODULE_INSTANCE_ISOLATION_REQUIRED` | second instance of the same contract without `instanceIsolation` |
| `SA_MODULE_NOT_ROUTABLE` | the instance is not a validator where one is required |
| `SA_MODULE_ID_INVALID` | enumeration cursor outside the unsigned 64-bit domain |
| `SA_OPERATION_MALFORMED` | zero, core, native or blocked address; too many data entries |
| `SA_CALLBACK_RETURN_TYPE` | a callback answered outside its type domain |
| `SA_HOOK_DATA_TOO_LARGE` | `preCheck` data above 512 bytes |
| `SA_PROOF_INVALID` | `planHooks` reply is not a permutation of the hook ids |

## Tests

The editable copies are under `tests/SmartAccount.Native.Tests/` in the
neo-os-aa checkout; the copies under
`tests/Neo.UnitTests/SmartContract/Native/` here are generated from them.

```sh
dotnet test tests/Neo.UnitTests/Neo.UnitTests.csproj --filter 'FullyQualifiedName~UT_SmartAccount'
```

- `UT_SmartAccountProtocol.ModuleCodeIdentityIsSha256OfTheNefAlone`.
- `UT_SmartAccountRecords`: `ModuleInstanceRoundTripsThroughTheCanonicalCodec`,
  `ModuleInstanceRejectsUnknownTypesAndOutOfDomainFields`.
- `UT_SmartAccountAuthorization`:
  `InstallRefusesNonconformingHookWithoutConsumingAnInstance`,
  `InstallMatchesConfigurationDeclarationToDispatchArity`,
  `InstallIsGovernanceGatedAndHandsValidationToTheInstance`,
  `RegistrationInstallsModulesAtomicallyAgainstTheDeclaredDigest`,
  `AnUpdatedGovernanceContractLosesItsModuleAdministrationWitness`,
  `AValidatorReplyOutsideTheBooleanDomainFaultsWithItsOwnSymbol`.
- `UT_SmartAccountKernel`: `ValidateMemberRejectsCallersOutsideTheRoutedComposite`,
  `ALegalTenMemberCompositePreviewsAndExecutes`.
- `UT_SmartAccountHookBracket`: `HookDataIsBoundedByTheProfileLimit`.

## Referenced source symbols

Native contract (`contracts/native/SmartAccount/`, neo-os-aa checkout):

- `SmartAccountModulePolicy.cs`: `RequireDeployed`, `CodeHash`, `FindMethod`,
  `HasMethod`, `RequireMethod`, `AssertCallbackAbi`, `BindProfileAsync`,
  `EscapeProfileName`, `RequireCapability`, `OptionalCapability`,
  `AssertCodeBinding`, `CaptureCodeBinding`.
- `SmartAccount.Modules.cs`: `TryModuleInstance`, `RequireModuleInstance`,
  `SaveModuleInstance`, `DeleteModuleInstance`, `FindModuleIdByContract`,
  `EnumerateModuleIds`, `EnumerateModulePage`, `MaxModuleInstancesOfType`,
  `ModuleLimitErrorOfType`, `RequireModuleTypeCode`, `InstallModuleCoreAsync`,
  `RemoveModuleCoreAsync`, `InstallModule`, `RemoveModule`, `ConfigureModule`,
  `ConfigureModuleCoreAsync`, `TryRequireGovernanceCaller`,
  `RevokeModuleCredentials`, `ResetAccount`, `RequireRecoverySeat`,
  `AssertCodeBindingsAtCommit`, `AssertInstalledModuleBinding`,
  `AssertModuleCodeBinding`, `CallModuleAsync`, `CallModuleLifecycleAsync`,
  `GetModules`, `GetModule`, `IsModuleInstalled`, `GetAuthorizedModuleId`,
  `ModuleTypeCodeFromName`.
- `SmartAccount.Execution.cs`: `FindHookPlanner`, `RequireHookPlan`,
  `CallValidatorValidateUserOpAsync`, `CallHookPlannerAsync`,
  `CallHookPreCheckAsync`, `ValidateMember`, `ResolveRouting`.
- `SmartAccountRecords.cs`: `SmartAccountRecordCodec.Decode`,
  `SmartAccountRecordSchema` (`ModuleInstanceFields`,
  `ModuleInstanceTaggedFields`), `ModuleInstance` (`IsValidator`, `IsHook`,
  `IsRecovery`, `ToStackItem`, `Decode`, `Read`).
- `SmartAccountModuleProtocol.cs`: `ModuleTypeCodeValidator`,
  `ModuleTypeCodeHook`, `ModuleTypeCodeRecovery`, `IsModuleTypeCode`,
  `ModuleTypeName`, `MaxValidatorModuleInstances`,
  `MaxHookModuleInstances`, `MaxRecoveryModuleInstances`,
  `MinEnumerationLimit`, `MaxEnumerationLimit`, `ModuleProfileVersion`,
  `ModuleProfileBytesMax`, `MaxCompositeMemberValidators`, `ArgsCountMax`,
  `HookDataBytesMax`, `PrefixModuleInstance`, `PrefixModuleIndex`, the
  `Error*` codes of the error table.
- `SmartAccountInvocationContext.cs`: `SmartAccountInvocationContext`
  (`OperationValidation`, `IsModuleAuthorized`, `CallbackModuleId`,
  `CallbackContract`).

Module: `contracts/modules/RecoveryModule/RecoveryModule.cs`
(`ModuleProfileJson`).

IDL (neo-os-aa checkout): `docs/proposals/smartaccount-v4.1.idl.json`
(`lifecycle.callbacks`, `lifecycle.codeBinding`, `storage.moduleInstance`,
`retiredNativeSurface.methods`).

Tests: `tests/SmartAccount.Native.Tests/` (neo-os-aa) and
`tests/Neo.UnitTests/SmartContract/Native/` (here): `UT_SmartAccountProtocol.cs`,
`UT_SmartAccountRecords.cs`, `UT_SmartAccountAuthorization.cs`,
`UT_SmartAccountKernel.cs`, `UT_SmartAccountHookBracket.cs`.
