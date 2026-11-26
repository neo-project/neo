# Native SmartAccount service

## Purpose and status

The native SmartAccount service is a hardfork-gated native contract
(`SmartAccount : NativeContract`, activation `Hardfork.HF_SmartAccountV1`). It
is the account kernel of SA module protocol v4 as shipped by native v4.1:
account identity, the control record, module registration and code binding,
the single operation entry with its nonce channels, credential revocation,
freeze and the reset landing. This page is the overview: what the service
exports, where it stores state and who may call what. The byte-level rules
are on the pages listed at the end. It describes the source as implemented;
where an older draft disagrees, the source wins.

The editable source is `contracts/native/SmartAccount/` in the neo-os-aa
checkout. The copies under `src/Neo/SmartContract/Native/` here are generated
from them by `scripts/sync_native_smartaccount.py`. The exported surface is
declared in `docs/proposals/smartaccount-v4.1.idl.json` there: 26 methods and
15 live events.

- Protocol version: `SmartAccountProtocol.Version` =
  `SmartAccountModuleProtocol.ModuleProtocolVersion` = 4. `getProtocolInfo()`
  returns `[4]`; `getAccountImplementationId()` returns `NativeSmartAccount`
  (`AccountImplementationId`).
- Manifest extra, written by `OnManifestCompose` once the hardfork is active:
  `smartAccount.abiVersion` = 4 and `smartAccount.profileParameterDigest` =
  `ParameterDigest`
  (`f9692d8cf7d74333b37142525de479f5742b1442aaf8baff64d883c4d16002f1`).
- An inactive service exposes no method and no event; the activation wiring
  is on [smartaccount-native-callbacks.md](smartaccount-native-callbacks.md).
- The core hash is `SmartAccountProtocol.ServiceHash`, the script hash of
  `Helper.GetContractHash(UInt160.Zero, 0, "SmartAccount")`.

## What the core owns

The native class owns storage, entry authorization and callback sequencing:

- account identity, the proxy address and the proxy index;
- the account control record (`AccountControl`): custody, status, authority
  epoch, configuration nonce, the module id allocator, the two built-in route
  switches, the required validator and the control revision;
- module registration, enumeration and code binding metadata
  (`ModuleInstance`);
- the encoding, digest, admission, authorization, hooks, target dispatch and
  completion of one operation.

It stores no policy of its own. Threshold, message, recovery and hook-order
policy belong to installed modules (class comments of `SmartAccount.Modules.cs`
and of `AccountControl` in `SmartAccountRecords.cs`).

## Exported methods

Every method charges the same flat CPU fee, `BaseCpuFee` (32768), before the
execution fee factor. Each write entry requires the `Application` trigger
(`RequireApplication`) and holds the account for the whole call
(`SmartAccountInvocationContext.EnterAccount`).

Read entries:

| Method | Source | Flags | Result |
| --- | --- | --- | --- |
| `getProtocolInfo()` | `GetProtocolInfo` | `None` | `[4]` |
| `getAccountImplementationId()` | `GetAccountImplementationId` | `None` | `NativeSmartAccount` |
| `getAccount(accountId)` | `GetAccount` | `ReadStates` | 9 items, or the unknown-account tuple |
| `getAccountAddress(accountId)` | `GetAccountAddress` | `ReadStates` | the proxy address of the account |
| `getModules(accountId, moduleType, cursor, limit)` | `GetModules` | `ReadStates` | `[ids, nextCursor, configurationNonce]` |
| `getModule(accountId, moduleId)` | `GetModule` | `ReadStates` | 15 items, or an empty `Array` |
| `isModuleInstalled(accountId, moduleType, moduleHash, additionalContext)` | `IsModuleInstalled` | `ReadStates` | `Boolean`; `additionalContext` is accepted and ignored |
| `getAuthorizedModuleId(accountId, phase)` | `GetAuthorizedModuleId` | `ReadStates` | the module id in the callback, else `-1` |
| `getOperationDigest(accountId, operation)` | `GetOperationDigest` | `ReadStates` | the 32-byte operation digest |
| `getNonce(accountId, validatorId, nonceSubkey)` | `GetNonce` | `ReadStates` | the packed nonce, or the exhaustion sentinel |
| `getNonceSequence(accountId, channel)` | `GetNonceSequence` | `ReadStates` | the cursor of the channel |
| `validateUserOp(accountId, operation)` | `ValidateUserOp` | `ReadStates` | `[accepted, digest]`; writes nothing, consumes no nonce |
| `validateMember(accountId, memberId, operationDigest, operation)` | `ValidateMember` | `ReadStates` | `Boolean`; only from a routed composite validator |
| `verify(accountId)` | `Verify` | `ReadOnly` | `Boolean` |

Write entries:

| Method | Source | Result |
| --- | --- | --- |
| `createAccount(accountId, custody, salt, actions)` | `CreateAccount` | `Void` |
| `createAccounts(accountIds, custody, salts)` | `CreateAccounts` | `Void` |
| `executeUserOp(accountId, operation)` | `ExecuteUserOp` | the target result |
| `freezeAccount(accountId)` | `FreezeAccount` | `Void` |
| `unfreezeAccount(accountId)` | `UnfreezeAccount` | `Void` |
| `installModule(accountId, moduleType, moduleContractHash, initData)` | `InstallModule` | the new `moduleId` |
| `removeModule(accountId, moduleId, deInitData)` | `RemoveModule` | `Void` |
| `configureModule(accountId, moduleId, data)` | `ConfigureModule` | `Void` |
| `setBuiltinAuthorization(accountId, defaultOperationAuthorization, defaultMessageAuthorization)` | `SetBuiltinAuthorization` | `Void` |
| `applyConfigurationActions(accountId, actions)` | `ApplyConfigurationActions` | `Void` |
| `revokeModuleCredentials(accountId, moduleId)` | `RevokeModuleCredentials` | `Void` |
| `resetAccount(accountId, newCustody)` | `ResetAccount` | `Void` |

There is exactly one execution entry, the two-parameter
`executeUserOp(accountId, operation)`. The authority epoch and the
configuration nonce that an operation must carry are fields 9 and 10 of the
13-field operation, not entry arguments. The IDL lists the batch entry
`executeUserOps` as retired, together with the module-owned recovery,
threshold, message and hook-order methods
(`retiredNativeSurface.methods`).

## Who may call a write entry

Three helpers decide every authorization:

- `Witness(engine, address)`: `address` is non-zero and
  `engine.CheckWitnessInternal(address)` is true.
- `RequireGovernanceCaller(engine, accountId)` (`TryRequireGovernanceCaller`):
  `engine.CallingScriptHash` is the contract of an installed validator
  instance of the account whose profile declared `governance`, and that
  instance still passes `AssertModuleCodeBinding`. The custody key of the
  account is not a module-administration principal.
- `RequireRecoverySeat(engine, accountId)`: `engine.CallingScriptHash` is the
  contract of the installed module instance of type 5 (`recovery`), with its
  code binding intact.

| Entry | Account status | Caller | Other gates |
| --- | --- | --- | --- |
| `createAccount` | must not exist | the custody witness | `accountId == GetAccountId(custody, salt)`; custody is neither the core nor a registered proxy (`RequireAuthorityAddress`); every initial action is an install (code 1) |
| `createAccounts` | each must not exist | the custody witness | 1 to 64 id/salt pairs, registered in order without initial actions (`ErrorModuleLimitBatch`) |
| `freezeAccount` | `Active` | the custody witness (`RequireCustody`) | none: the custody key may always stop the account |
| `unfreezeAccount` | `Frozen` | the governance caller | the core holds no thaw delay; that policy is the governance module's |
| `installModule`, `configureModule` | `Active` | the governance caller | admission rules on the [admission page](smartaccount-module-admission.md) |
| `removeModule`, `setBuiltinAuthorization` | `Active` | the governance caller | the account must keep an operation route afterwards (`RequireFinalOperationRoute`) |
| `applyConfigurationActions` | `Active` | the governance caller, or the reset seat right after its reset | 1 to 16 actions; see the [reset page](smartaccount-recovery-epoch.md) |
| `revokeModuleCredentials` | `Active` | the custody witness or the governance caller | the instance must be a validator |
| `resetAccount` | `Active` or `Frozen` | the recovery seat | one reset per account per engine |
| `executeUserOp` | `Active` | the operation's credentials | admission, then the built-in custody signature or the routed validator module |

`RequireFinalOperationRoute` refuses with `SA_BUILTIN_ROUTE_REQUIRED` when the
account would be left with neither a required validator, nor the built-in
operation switch, nor any validator instance.

## Storage layout

A key is a platform `KeyBuilder` over the native contract id and one prefix
byte (`Key`), followed by fixed-width fields in the order below. The SmartAccount
files hold every prefix; nothing else writes under this contract id.

| Prefix | Constant | Key after the prefix | Value |
| --- | --- | --- | --- |
| `0x11` | `ProxyPrefix` (`SmartAccount.cs`) | proxy address (20 bytes) | the 20 raw `accountId` bytes |
| `0x50` | `PrefixProtocolInfo` | nothing (bare key) | reserved; the core stores nothing under it |
| `0x51` | `PrefixAccountControl` | `accountId` (20 bytes) | the tagged control record |
| `0x52` | `PrefixModuleInstance` | `accountId`, `moduleId` (8 bytes big-endian) | the tagged module instance record |
| `0x53` | `PrefixModuleIndex` | `accountId`, module type (1 byte), `moduleId` (8 bytes big-endian) | one byte, `0x01` |
| `0x56` | `PrefixNonceCursor` | `accountId`, channel (24 bytes big-endian) | the serialized `Integer` cursor |
| `0x5C` | `PrefixNonceNamespace` | `accountId`, channel (24 bytes big-endian) | the 32-byte namespace digest |

- The `0x11` row is written when the account is registered and read by
  `RequireAuthorityAddress`, so no custody address and no proxy can be a
  registered account proxy. The proxy address itself is derived from the
  account id (`GetAccountAddress`), not stored.
- The `0x53` row is written next to every `0x52` row
  (`SaveModuleInstance`) and is what the per-type enumeration and the
  per-account caps read (`EnumerateModuleIds`, `CountModulesOfType`).
- The nonce rows are described on the
  [wire-format page](smartaccount-wire-format.md), section 7. `resetAccount`
  deletes every `0x56` and `0x5C` row of the account.

## The account record in brief

The control record is one positional `Array` of 11 items,
`["SA:AC", 1, ...9 fields]` (`AccountControl.ToStackItem`,
`SmartAccountRecordSchema`). A fresh account (`AccountControl.Create`) is
`Active`, starts with authority epoch 1, configuration nonce 0, next module
id 1, both built-in switches on, no required validator and control revision
1. `getAccount` reports nine of these values and never the next module id.
Fields, decoding rules and every transition are on the
[account-state page](smartaccount-account-state.md).

## One operation, from witness to commit

- Under the `Verification` trigger the proxy script calls `verify(accountId)`.
  The core checks the proxy caller, the payer, the account status, the entry
  script and admission (deadline, epoch, configuration nonce, nonce channel
  and cursor). It verifies no signature, calls no module and writes nothing.
- Under the `Application` trigger `verify` answers only the account's own
  proxy, called directly by the target frame of that account's authorized
  dispatch (`RequireProxyFrameCalledByTargetDispatch`).
- `executeUserOp` is the only place authorization happens: validate the
  operation, admit it, verify the credentials (the built-in custody P-256
  signature, or the routed validator module, which also plans the hooks),
  consume the nonce, run the pre-hooks, dispatch the target, run the
  post-hooks in reverse order, run the completion callbacks, re-assert every
  code binding and emit `UserOpExecuted`. A target that answers `false` is a
  normal result. Any refusal or fault fails the whole transaction. The order
  and the admission rules are sections 8 and 10 of the
  [wire-format page](smartaccount-wire-format.md).
- A composite validator approves leaf members through `validateMember`; the
  core checks the caller, the member and a bound of
  `MaxCompositeMemberValidators` (10) members per operation, and stores no
  roster, weight or quorum.

## Events

`Notify` sends every event from the native contract hash.

| Id | Event | Payload | Sent by |
| --- | --- | --- | --- |
| 0 | `AccountRegistered` | `accountId`, `custody` | `CreateAccountCoreAsync` |
| 1 | `ModuleInstalled` | `accountId`, `moduleType` (name), `moduleHash` | `InstallModuleCoreAsync` |
| 2 | `ModuleRemoved` | `accountId`, `moduleType` (name), `moduleHash` | `RemoveModuleCoreAsync` |
| 3 | `UserOpExecuted` | `accountId`, `targetContract`, `method`, `nonce` | `ExecuteUserOp` |
| 4 | `ModuleInstanceInstalled` | `accountId`, `moduleId`, `moduleType` (code), `contractHash`, `credentialGeneration` | `InstallModuleCoreAsync` |
| 5 | `ModuleInstanceRemoved` | `accountId`, `moduleId` | `RemoveModuleCoreAsync`, `ResetAccount` |
| 6 | `NonceChannelOpened` | `accountId`, `channelDigest` | `ConsumeOperationNonce` |
| 7 | `NonceChannelExhausted` | `accountId`, `channelDigest` | `ConsumeOperationNonce` |
| 8 | `AccountFrozen` | `accountId`, `authorityEpoch` | `FreezeAccount` |
| 9 | `AccountUnfrozen` | `accountId`, `authorityEpoch` | `UnfreezeAccount` |
| 10 | `ModuleCredentialsRevoked` | `accountId`, `moduleId`, `credentialGeneration` | `RevokeModuleCredentials` |
| 12 | `AccountReset` | `accountId`, `custody`, `authorityEpoch` | `ResetAccount` |
| 13 | `BuiltinAuthorizationSet` | `accountId`, `defaultOperationAuthorization`, `defaultMessageAuthorization` | `ApplyBuiltinPolicy` |
| 16 | `ModuleInstanceConfigured` | `accountId`, `moduleId`, `credentialGeneration` | `ConfigureModuleCoreAsync` |
| 17 | `RequiredValidatorSet` | `accountId`, `validatorId`, `required` | `ApplyRequiredValidator` |

The epoch of `AccountFrozen`, `AccountUnfrozen` and `AccountReset` is the
value after the advance. Ids 11, 14 and 15 are retired
(`RecoveryPolicySet`, `ThresholdPolicySet`, `MessageSubjectUpdated` in the
IDL `retiredEvents`) and are never reused.

## Cost

- `BaseCpuFee` (32768) per method, the same flat fee for every entry.
- `engine.AddNativeCpuFee(ApplicationEngine.CheckSigPrice)` once per built-in
  custody signature that is verified (`VerifyBuiltInOperationSignature`).
- `engine.AddNativeCpuFee(1 << 12)` per canonical operation view decoded for
  a callback (`BuildCanonicalOperationView`).
- No per-callback gas budget and no composite budget: a callback runs inside
  the declared system fee of the transaction (`CallModuleAsync`).

## Errors

Refusals raise `InvalidOperationException` (or `FormatException` for shape
errors) whose message starts with one of the `SA_*` codes of
`SmartAccountModuleProtocol`. The wire, nonce and admission codes are tabled
in section 12 of the [wire-format page](smartaccount-wire-format.md); the
module codes on the [admission page](smartaccount-module-admission.md). The
account-level codes are:

| Code | Raised by | Condition |
| --- | --- | --- |
| `SA_ACCOUNT_NOT_FOUND` | `RequireControl` | unknown account |
| `SA_ACCOUNT_FROZEN` | `RequireActive` | the account is `Frozen` |
| `SA_ACCOUNT_STATUS` | `RequireActive`, `UnfreezeAccount`, `Verify` | a status the call does not accept |
| `SA_UNAUTHORIZED` | `RequireCustody`, `RequireGovernanceCaller`, `RequireRecoverySeat`, `RequireAuthorityAddress`, `CreateAccountCoreAsync`, `Verify` helpers | the caller is not the required principal |
| `SA_REENTRANCY_FORBIDDEN` | `EnterAccount` | the account is already entered |
| `SA_BUILTIN_ROUTE_REQUIRED` | `RequireFinalOperationRoute` | the account would lose every operation route |
| `SA_CREDENTIAL_STALE` | `ResolveRouting`, `ValidateMember` | the operation names a credential generation that is not the current one |
| `SA_MODULE_NOT_ROUTABLE` | `ResolveRouting`, `ApplyRequiredValidator`, `RequireFinalOperationRoute` | the route is switched off, not a validator, or not the required one |

## Related pages

- [smartaccount-wire-format.md](smartaccount-wire-format.md): identity,
  scripts, the 13-field operation, digest, nonce channel, admission.
- [smartaccount-account-state.md](smartaccount-account-state.md): the control
  record and every state transition.
- [smartaccount-module-admission.md](smartaccount-module-admission.md):
  module admission, profile binding, code identity.
- [smartaccount-recovery-epoch.md](smartaccount-recovery-epoch.md): the
  recovery seat and the reset landing.
- [smartaccount-native-callbacks.md](smartaccount-native-callbacks.md) and
  [smartaccount-invocation-context.md](smartaccount-invocation-context.md):
  the engine bridge, witness checks, re-entrancy lock and target frame.

## Tests

The editable copies are under `tests/SmartAccount.Native.Tests/` in the
neo-os-aa checkout; the copies under
`tests/Neo.UnitTests/SmartContract/Native/` here are generated from them.

```sh
dotnet test tests/Neo.UnitTests/Neo.UnitTests.csproj --filter 'FullyQualifiedName~UT_SmartAccount'
```

`UT_SmartAccount` covers the service surface (identity and manifest, the
control record written at creation, the single entry, the proxy witness
rules, nonce cursors, and that freeze is immediate while the thaw belongs to
the governance instance). `UT_SmartAccountAuthorization` covers the entry
authorizations of the table above, and `UT_SmartAccountKernel` the kernel
paths (creation, configuration actions, reset, composite members). The full
node suite remains the release gate; the focused filter alone is not.

## Referenced source symbols

Native contract (`contracts/native/SmartAccount/`, neo-os-aa checkout):

- `SmartAccount.cs`: `BaseCpuFee`, `ParameterDigest`, `ProxyPrefix`,
  `AccountImplementationId`, `Activations`, the `ContractEvent` attributes,
  `OnManifestCompose`, `Key`, `Write`, `RequireApplication`, `Context`,
  `Notify`, `RequireAuthorityAddress`, `Witness`, `Require`,
  `RequireAccountId`, `TryControl`, `RequireControl`, `SaveControl`,
  `RequireCustody`, `RequireActive`, `CreateAccount`, `CreateAccounts`,
  `CreateAccountCoreAsync`, `FreezeAccount`, `UnfreezeAccount`,
  `GetAccountImplementationId`, `GetProtocolInfo`, `GetAccount`,
  `GetAccountAddress`.
- `SmartAccount.Execution.cs`: `ExecuteUserOp`, `ConsumeOperationNonce`,
  `GetNonce`, `GetNonceSequence`, `ResolveRouting`, `ValidateMember`,
  `VerifyBuiltInOperationSignature`, `ValidateOperationAsync`,
  `GetOperationDigest`, `ValidateUserOp`, `Verify`,
  `RequireProxyFrameCalledByTargetDispatch`, `RequireProxyWitnessOfTransaction`.
- `SmartAccount.Modules.cs`: `EnumerateModuleIds`, `CountModulesOfType`,
  `SaveModuleInstance`, `InstallModuleCoreAsync`, `RemoveModuleCoreAsync`,
  `InstallModule`, `RemoveModule`, `ConfigureModule`,
  `ConfigureModuleCoreAsync`, `SetBuiltinAuthorization`, `ApplyBuiltinPolicy`,
  `ApplyRequiredValidator`, `ApplyConfigurationActions`,
  `TryRequireGovernanceCaller`, `RequireGovernanceCaller`,
  `RequireFinalOperationRoute`, `RevokeModuleCredentials`, `ResetAccount`,
  `RequireRecoverySeat`, `DeleteAccountPrefix`, `CallModuleAsync`,
  `BuildCanonicalOperationView`, `GetModules`, `GetModule`,
  `IsModuleInstalled`, `GetAuthorizedModuleId`.
- `SmartAccountModulePolicy.cs`: `AssertCodeBinding`.
- `SmartAccountModuleProtocol.cs`: `ModuleProtocolVersion`,
  `MaxCompositeMemberValidators`, `PrefixProtocolInfo`, `PrefixAccountControl`,
  `PrefixModuleInstance`, `PrefixModuleIndex`, `PrefixNonceCursor`,
  `PrefixNonceNamespace`, `ErrorModuleLimitBatch`, `ErrorAccountNotFound`,
  `ErrorAccountFrozen`, `ErrorAccountStatus`, `ErrorUnauthorized`,
  `ErrorReentrancyForbidden`, `ErrorBuiltinRouteRequired`,
  `ErrorCredentialStale`, `ErrorModuleNotRoutable`.
- `SmartAccountProtocol.cs`: `Version`, `ServiceHash`, `GetAccountId`,
  `GetAccountAddress`.
- `SmartAccountRecords.cs`: `SmartAccountRecordSchema`,
  `AccountControl` (`ToStackItem`, `Create`).
- `SmartAccountInvocationContext.cs`: `EnterAccount`.

Platform (`src/Neo/` here): `SmartContract/ApplicationEngine.Crypto.cs`
(`ApplicationEngine.CheckSigPrice`); `SmartContract/ApplicationEngine.cs`
(`AddNativeCpuFee`, `CheckWitnessInternal`); `SmartContract/Native/NativeContract.cs`
(`NativeContract`); `SmartContract/Helper.cs` (`GetContractHash`).

IDL (neo-os-aa checkout): `docs/proposals/smartaccount-v4.1.idl.json`
(`methods`, `events`, `retiredEvents`, `retiredNativeSurface.methods`,
`nativeContract.manifestExtra`).

Tests: `tests/Neo.UnitTests/SmartContract/Native/UT_SmartAccount.cs`,
`UT_SmartAccountAuthorization.cs`, `UT_SmartAccountKernel.cs` (here and in
`tests/SmartAccount.Native.Tests/` in neo-os-aa).
