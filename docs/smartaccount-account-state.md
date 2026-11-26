# Native SmartAccount account state and transitions

## Purpose and status

This page describes what the native SmartAccount core stores for one account
and which exported entry moves that state from where to where. It follows the
source as implemented: `AccountControl` in `SmartAccountRecords.cs` is the only
account record, and the transitions are the `ContractMethod` entries of
`SmartAccount.cs` and `SmartAccount.Modules.cs`. Module admission is on the
[admission page](smartaccount-module-admission.md), the reset landing on the
[reset page](smartaccount-recovery-epoch.md), the byte-level rules on the
[wire-format page](smartaccount-wire-format.md).

## Identity

- `accountId = GetAccountId(custody, salt)` =
  `reverse(RIPEMD160(SHA256(0xAA524704 || custody[20] || salt)))`
  (`SmartAccountProtocol.GetAccountId`, domain `AccountIdentityDomain`). The
  salt is `SaltMinBytes` (1) to `SaltMaxBytes` (128) bytes; any other length
  raises `FormatException`. The network magic is not an input.
- `RequireIdentity` refuses a null or zero account or custody address.
- The proxy address is `GetAccountAddress(accountId)`, the script hash of the
  fixed proxy verification script (`CreateVerificationScript`). It is derived,
  never stored, and survives every transition below.

## The control record

The record lives under prefix `0x51` (`PrefixAccountControl`) plus the 20
`accountId` bytes (`TryControl`, `SaveControl`). Its value is one positional
`Array` of `AccountControlTaggedFields` (11) items,
`["SA:AC", 1, ...]` (`AccountControl.ToStackItem`,
`SmartAccountRecordSchema`), encoded with the NeoVM binary serializer.

| # | Field | Type | At registration (`AccountControl.Create`) | Decode rule |
| --- | --- | --- | --- | --- |
| 0 | `Status` | `Integer` | `Active` (0) | `StatusOf`: 0 `Active`, 1 `Frozen`, anything else refused |
| 1 | `Custody` | `ByteString` 20 | the registering custody | `Address`; `RequireDomain` refuses zero |
| 2 | `AuthorityEpoch` | `Integer` | 1 | `Unsigned`; `RequireDomain` refuses values below 1 |
| 3 | `ConfigurationNonce` | `Integer` | 0 | `Unsigned` |
| 4 | `NextModuleId` | `Integer` | 1 | `Unsigned`; `RequireDomain` refuses values below 1 |
| 5 | `DefaultOperationAuthorization` | `Boolean` | `true` | `Boolean`; a VM `Boolean` only |
| 6 | `DefaultMessageAuthorization` | `Boolean` | `true` | `Boolean` |
| 7 | `RequiredValidatorId` | `Integer` | 0 (none) | `Unsigned` |
| 8 | `ControlRevision` | `Integer` | 1 | `Unsigned`; `RequireDomain` refuses values below 1 |

`Unsigned` also refuses values of 2^64 or more. The record holds no recovery,
threshold, message or hook-order policy: that state belongs to installed
modules (class comment of `AccountControl`).

### Decoding fails closed

`AccountControl.Decode` runs `SmartAccountRecordCodec.Decode` first, which
raises `FormatException` unless all of the following hold:

- the byte string is not empty and deserializes to one `Array` with no
  trailing byte (`MaxBytes` and `MaxItems` are both 16384);
- the tree holds only `Array`, `Integer`, `ByteString` and `Boolean` items
  (`ValidateRecordTree`); a `Struct`, `Buffer`, `Map`, `Null` or interop item
  is refused;
- re-encoding the tree gives back the same bytes.

The decoder then requires exactly 11 items, the tag `SA:AC`
(`IsAccountControlTag`), version 1 (`RequireVersion`) and the per-field rules
of the table. A stored record is never repaired or migrated.

## Reading the record

`getAccount(accountId)` returns 9 items and does not fault for an unknown
account:

```text
[exists, status, custody, authorityEpoch, configurationNonce,
 defaultOperationAuthorization, defaultMessageAuthorization,
 requiredValidatorId, controlRevision]
```

- An unknown account answers
  `[false, 0, 20 zero bytes, 0, 0, false, false, 0, 0]`.
- `NextModuleId` is internal: no read entry reports it. It appears indirectly
  as the id returned by `installModule`.
- `status` is the integer of `SmartAccountStatus`: 0 `Active`, 1 `Frozen`.
- The module composition is read with `getModules(accountId, moduleType,
  cursor, limit)`, which returns `[ids, nextCursor, configurationNonce]`, and
  `getModule(accountId, moduleId)`; see the
  [admission page](smartaccount-module-admission.md).

## Counter helpers

- `AllocateModuleId()` returns `NextModuleId` and increments it; at
  `ulong.MaxValue` it throws instead of wrapping. Ids are never reused.
- `Advance()` adds 1 to `ConfigurationNonce` and to `ControlRevision`
  (`checked`, so an overflow throws before the record is saved).
- `AdvanceAuthority()` adds 1 to `AuthorityEpoch` and then calls `Advance()`.
- `SettleConfiguration` saves the record after `Advance`, or after
  `AdvanceAuthority` when called with `advanceAuthority: true`.

Every write entry holds the account for the whole call
(`EnterAccount`), so a second entry on the same account inside a callback
faults with `SA_REENTRANCY_FORBIDDEN`.

## Registration

`createAccount(accountId, custody, salt, actions)` (`CreateAccountCoreAsync`),
in this order:

1. `Application` trigger (`RequireApplication`); `accountId` and `custody` are
   non-zero; `salt` is not null.
2. `RequireAuthorityAddress`: `custody` is neither the core hash nor a
   registered proxy (an address with a row under `0x11`).
3. The custody witness (`Witness` = non-zero and `CheckWitnessInternal`),
   else `SA_UNAUTHORIZED`.
4. The account lock, and no existing control record, else
   `SA_OPERATION_MALFORMED`.
5. `GetAccountId(custody, salt) == accountId`, else `SA_OPERATION_MALFORMED`.
6. At most `MaxActionsPerRegistration` (16) actions, and every action is an
   install (code 1) with a valid shape; any other code is
   `SA_OPERATION_MALFORMED`.
7. The derived proxy differs from `custody` and is not a registered proxy,
   else `SA_UNAUTHORIZED`. The core writes `0x11 || proxy -> accountId` and the
   control record of `AccountControl.Create(custody)`.
8. With actions: they are executed in order (`ExecuteRegistrationActionsAsync`),
   then `RequireFinalOperationRoute`, then one `Advance()` (nonce 1, revision
   2). Without actions no counter moves.
9. `AccountRegistered(accountId, custody)`.

Registration is the only writer of the `0x11` row, and no path of the core
deletes it.

`createAccounts(accountIds, custody, salts)` registers 1 to 64 pairs through
the same core, each without actions. Another count raises `FormatException`
with `SA_MODULE_LIMIT_BATCH`. A failure on a later pair faults the call, so
the platform rolls back the earlier pairs with it.

## Transitions

Every row requires the `Application` trigger and the account lock. "Custody"
is `RequireCustody`, "governance" is `RequireGovernanceCaller`: the caller
(`engine.CallingScriptHash`) is the contract of an installed validator instance
whose profile declared `governance` and whose code binding is still intact.
The custody key alone is never a module-administration principal.

| Entry | Before | Authority | Effect | Epoch / nonce / revision | Events |
| --- | --- | --- | --- | --- | --- |
| `createAccount` | account absent | custody witness | new record, proxy index, optional installs | 1 / 0 / 1, or 1 / 1 / 2 with actions | `AccountRegistered` |
| `freezeAccount` | `Active` | custody witness | `Status = Frozen` | +1 / +1 / +1 | `AccountFrozen` |
| `unfreezeAccount` | `Frozen` | governance | `Status = Active` | +1 / +1 / +1 | `AccountUnfrozen` |
| `installModule` | `Active` | governance | new instance, `NextModuleId` + 1 | 0 / +1 / +1 | `ModuleInstanceInstalled`, `ModuleInstalled` |
| `removeModule` | `Active` | governance | instance and index row deleted after `onUninstall` | 0 / +1 / +1 | `ModuleInstanceRemoved`, `ModuleRemoved` |
| `configureModule` | `Active` | governance | `ModuleRevision` + 1 of the instance, then its `configure` callback | 0 / +1 / +1 | `ModuleInstanceConfigured` |
| `setBuiltinAuthorization` | `Active` | governance | both switches written | 0 / +1 / +1 | `BuiltinAuthorizationSet` |
| `applyConfigurationActions` | `Active` | governance, or the reset seat in the same engine as its reset | 1 to 16 actions in order | 0 / +1 / +1 for a governance landing; no change for a reset landing | those of the actions |
| `revokeModuleCredentials` | `Active` | custody witness or governance | `CredentialGeneration` + 1 of one validator instance | 0 / +1 / +1 | `ModuleCredentialsRevoked` |
| `resetAccount` | `Active` or `Frozen` | recovery seat | every instance and nonce row removed, defaults restored | +1 / +1 / +1 | `ModuleInstanceRemoved` per instance, `AccountReset` |

Notes on single rows:

- `freezeAccount` is the emergency stop and has no other gate: the custody
  key may always freeze, whatever route is pinned. `FreezeAccount` checks the
  witness before `RequireActive`, so a frozen account answers
  `SA_ACCOUNT_FROZEN` only after the witness passed.
- `unfreezeAccount` requires `Frozen`, else `SA_ACCOUNT_STATUS`. The core
  holds no thaw delay; delaying a thaw is the governance module's policy
  (`UnfreezeAccount`).
- `removeModule` and `setBuiltinAuthorization` end with
  `RequireFinalOperationRoute` before the nonce advances.
- `revokeModuleCredentials` calls no module. The instance must be a validator
  (`SA_MODULE_TYPE_UNSUPPORTED`) whose generation is not `ulong.MaxValue`
  (`SA_CREDENTIAL_STALE`).
- `resetAccount` is detailed on the [reset page](smartaccount-recovery-epoch.md).

`executeUserOp` changes no field of the control record. It writes only the
nonce cursor and namespace rows of its channel.

## What a counter advance invalidates

The epoch, the nonce and the credential generation are inputs, not labels:

- An operation carries `authorityEpoch` (field 9) and `configurationNonce`
  (field 10). `RequireNonceChannel` refuses a mismatch with the record before
  any authorization: `SA_EPOCH_STALE`, then
  `SA_CONFIGURATION_NONCE_STALE`. Both values are inside the 106-byte digest
  domain (`ComputeOperationDigest`), so they are signed with the operation.
- The nonce channel is derived from the authority epoch, the validator id and
  the credential generation (`ComputeNonceNamespaceDigest`). After an epoch
  advance an operation names a channel that has no cursor yet, and its
  sequence must start from 0.
- `ResolveRouting` refuses an operation whose `credentialGeneration` (field 8)
  differs from the instance record, `SA_CREDENTIAL_STALE`. The built-in route
  (`validatorId` 0) always requires generation 1.
- `getAccount` reports the current values; `getNonce` and `getOperationDigest`
  use them. A signer therefore previews after a transition, never before it.

## Operation route

Two record fields decide which credentials an account accepts
(`ResolveRouting`):

- `validatorId` 0 is the built-in route: one P-256 signature of the custody
  key. It is admitted only while `DefaultOperationAuthorization` is `true`.
- Any other id must name an installed validator instance, and must equal
  `RequiredValidatorId` when one is pinned. Otherwise the refusal is
  `SA_MODULE_NOT_ROUTABLE`, or `SA_VALIDATOR_NOT_FOUND` when no instance has
  that id.

`RequiredValidatorId` and the two switches are written only through
configuration actions: `ApplyRequiredValidator` (code 7, `true` requires a
validator instance, `false` requires the id to be the pinned one) and
`ApplyBuiltinPolicy` (code 5, `SetBuiltinAuthorization`). Both are governance
paths; `createAccount` rejects them in the initial group.

`RequireFinalOperationRoute` (`SA_BUILTIN_ROUTE_REQUIRED`) is checked after
registration with actions, `removeModule`, `setBuiltinAuthorization`,
`applyConfigurationActions` and in the reset landing. It passes when a pinned
required validator names a validator instance, or when the built-in operation
switch is on, or when at least one validator instance is installed.

## Configuration batches

`applyConfigurationActions(accountId, actions)` takes 1 to
`MaxConfigurationActions` (16) actions. An action is an `Array` whose first
item is the code (`ActionCode`), with the arity of `ActionArity`:

| Code | Name | Shape | Landing gate |
| --- | --- | --- | --- |
| 1 | install | `[1, moduleType, moduleHash, profileDigest, initData]` | none beyond the entry |
| 2 | remove | `[2, moduleId, deInitData]` | none beyond the entry |
| 3 | configure | `[3, moduleId, data]` | `RequireGovernanceCaller` again inside the batch |
| 5 | set built-in switches | `[5, defaultOperationAuthorization, defaultMessageAuthorization]` | none beyond the entry |
| 7 | set required validator | `[7, validatorId, required]` | `RequireGovernanceCaller` again inside the batch |

- An install through a batch carries a declared `profileDigest` (32 bytes)
  that must equal the digest of the profile the module returns; `installModule`
  passes none (`InstallModuleCoreAsync`).
- A governance landing ends with `RequireFinalOperationRoute` and one
  `Advance()`, whatever the number of actions.
- A reset landing (the seat that has just reset this account in this engine)
  accepts install actions only, anything else is `SA_UNAUTHORIZED`. It must
  leave at least one installed validator that keeps the `governance`
  capability with an intact code binding (`RequireGovernanceInstalled`), it
  does not advance the counters again, and it closes the claim
  (`CloseResetInitialization`).

## Status seen by each entry

| Entry | Account `Frozen` |
| --- | --- |
| `executeUserOp`, `validateMember`, `installModule`, `removeModule`, `configureModule`, `setBuiltinAuthorization`, `applyConfigurationActions`, `revokeModuleCredentials`, `freezeAccount` | `SA_ACCOUNT_FROZEN` (`RequireActive`) |
| `unfreezeAccount` | the only accepted status |
| `resetAccount` | accepted |
| `validateUserOp` | answers `[false, digest]`, no fault |
| `verify` under the `Verification` trigger | `SA_ACCOUNT_STATUS` |
| `getAccount`, `getModules`, `getModule`, `isModuleInstalled`, `getOperationDigest`, `getNonce`, `getNonceSequence` | readable, status reported |

## Errors

| Code | Raised by | Condition |
| --- | --- | --- |
| `SA_ACCOUNT_NOT_FOUND` | `RequireControl` | no record under `0x51` for the account |
| `SA_ACCOUNT_FROZEN` | `RequireActive` | the record is `Frozen` |
| `SA_ACCOUNT_STATUS` | `RequireActive`, `UnfreezeAccount`, `Verify` | a status the entry does not accept |
| `SA_UNAUTHORIZED` | `RequireCustody`, `RequireGovernanceCaller`, `RequireRecoverySeat`, `RequireAuthorityAddress`, `CreateAccountCoreAsync`, `RequireGovernanceInstalled`, `ApplyConfigurationActions` | the caller is not the required principal |
| `SA_OPERATION_MALFORMED` | `CreateAccountCoreAsync`, `ValidateActionShape`, `ApplyRequiredValidator` | duplicate account, wrong identity, non-install initial action, bad action shape, unpinning another id |
| `SA_MODULE_LIMIT_ACTIONS` | `CreateAccountCoreAsync`, `ApplyConfigurationActions` | more than 16 actions |
| `SA_MODULE_LIMIT_BATCH` | `CreateAccounts` | not 1 to 64 pairs |
| `SA_REENTRANCY_FORBIDDEN` | `EnterAccount` | the account is already entered |
| `SA_BUILTIN_ROUTE_REQUIRED` | `RequireFinalOperationRoute` | the account would lose every operation route |
| `SA_MODULE_NOT_ROUTABLE` | `ResolveRouting`, `ApplyRequiredValidator`, `RequireFinalOperationRoute` | wrong type, switched off, not the pinned validator |
| `SA_CREDENTIAL_STALE` | `ResolveRouting`, `RevokeModuleCredentials` | generation mismatch, or generation exhausted |
| `SA_EPOCH_STALE`, `SA_CONFIGURATION_NONCE_STALE` | `RequireNonceChannel` | the operation was issued for other counters |

Shape faults raise `FormatException`, authorization and state faults raise
`InvalidOperationException`; the `SA_*` code is the start of the message.

## Tests

The editable copies are under `tests/SmartAccount.Native.Tests/` in the
neo-os-aa checkout; the copies under
`tests/Neo.UnitTests/SmartContract/Native/` here are generated from them.

```sh
dotnet test tests/Neo.UnitTests/Neo.UnitTests.csproj --filter 'FullyQualifiedName~UT_SmartAccount'
```

- `UT_SmartAccountProtocol`: `IdentityCommitsToCustodyAndSalt`,
  `SaltBoundsAreInclusive`, `ZeroAccountIdentityIsRejected`.
- `UT_SmartAccountRecords`: `AccountControlRoundTripsThroughTheCanonicalCodec`,
  `AccountControlRejectsRecordsOutsideTheProtocolDomain`,
  `ExhaustedAuthorityTransitionPreservesAllCounters`,
  `AccountControlAllocatorsAreExhaustible`, `CodecRejectsNonCanonicalAndOversizedRecordBytes`.
- `UT_SmartAccount`: `CreationStoresTheV4ControlRecordAndRejectsDuplicatesOrForeignCustody`,
  `FreezeIsImmediateAndThawBelongsToTheGovernanceInstance`.
- `UT_SmartAccountAuthorization`:
  `TheGovernanceInstanceAdministersTheModuleModelAndTheThaw`,
  `SetBuiltinAuthorizationLandsTheSwitchesThroughTheGovernanceGate`,
  `CredentialRevocationBumpsValidatorsOnlyAndRetiresOutstandingCredentials`,
  `RegistrationInstallsModulesAtomicallyAgainstTheDeclaredDigest`.
- `UT_SmartAccountKernel`: `CreationAcceptsOnlyTheInitialInstall`,
  `CustodyCannotLandGovernanceConfiguration`,
  `ApplyConfigurationActionsAdvancesTheNonceOnce`,
  `AConfigurationChangeInvalidatesThePreviousOperationSnapshot`.

## Referenced source symbols

Native contract (`contracts/native/SmartAccount/`, neo-os-aa checkout):

- `SmartAccountRecords.cs`: `SmartAccountStatus`, `SmartAccountRecordSchema`
  (`Version`, `AccountControlFields`, `AccountControlTaggedFields`,
  `AccountControlTag`, `IsAccountControlTag`, `RequireVersion`),
  `SmartAccountRecordCodec` (`MaxBytes`, `MaxItems`, `Decode`,
  `ValidateRecordTree`, `Address`, `Unsigned`, `Boolean`), `AccountControl`
  (`Status`, `Custody`, `AuthorityEpoch`, `ConfigurationNonce`,
  `NextModuleId`, `DefaultOperationAuthorization`,
  `DefaultMessageAuthorization`, `RequiredValidatorId`, `ControlRevision`,
  `Create`, `AllocateModuleId`, `Advance`, `AdvanceAuthority`, `ToStackItem`,
  `Serialize`, `Decode`, `StatusOf`, `RequireDomain`).
- `SmartAccount.cs`: `ProxyPrefix`, `Key`, `RequireApplication`, `Context`,
  `RequireAuthorityAddress`, `Witness`, `RequireAccountId`, `TryControl`,
  `RequireControl`, `SaveControl`, `RequireCustody`, `RequireActive`,
  `CreateAccount`, `CreateAccounts`, `CreateAccountCoreAsync`,
  `FreezeAccount`, `UnfreezeAccount`, `GetAccount`, `GetAccountAddress`.
- `SmartAccount.Modules.cs`: `SaveModuleInstance`, `DeleteModuleInstance`,
  `CountModulesOfType`, `ActionArity`, `ApplyModuleActionAsync`, `ActionCode`,
  `ValidateActionShape`, `ExecuteRegistrationActionsAsync`,
  `InstallModule`, `InstallModuleCoreAsync`, `RemoveModule`,
  `RemoveModuleCoreAsync`, `ConfigureModule`, `ConfigureModuleCoreAsync`,
  `SettleConfiguration`, `TryRequireGovernanceCaller`,
  `RequireGovernanceCaller`, `ApplyRequiredValidator`,
  `SetBuiltinAuthorization`, `RequireFinalOperationRoute`,
  `ApplyBuiltinPolicy`, `ApplyConfigurationActions`,
  `RequireGovernanceInstalled`, `RevokeModuleCredentials`, `ResetAccount`,
  `RequireRecoverySeat`.
- `SmartAccount.Execution.cs`: `ResolveRouting`, `ResolveCredentialGeneration`,
  `RequireNonceChannel`, `AdmitOperation`, `ExecuteUserOp`, `ValidateMember`,
  `ValidateUserOp`, `GetNonce`, `GetNonceSequence`, `GetOperationDigest`,
  `Verify`.
- `SmartAccountProtocol.cs`: `AccountIdentityDomain`, `SaltMinBytes`,
  `SaltMaxBytes`, `GetAccountId`, `CreateVerificationScript`,
  `GetAccountAddress`, `ComputeOperationDigest`,
  `OperationDigestDomainSize`, `ComputeNonceNamespaceDigest`, `RequireIdentity`.
- `SmartAccountModuleProtocol.cs`: `PrefixAccountControl`,
  `MaxActionsPerRegistration`, `MaxConfigurationActions`,
  `ActionInstallModule`, `ActionUninstallModule`, `ActionConfigureModule`,
  `ActionSetBuiltinAuthorization`, `ActionSetRequiredValidator`,
  `ErrorAccountNotFound`, `ErrorAccountFrozen`, `ErrorAccountStatus`,
  `ErrorUnauthorized`, `ErrorOperationMalformed`, `ErrorModuleLimitActions`,
  `ErrorModuleLimitBatch`, `ErrorReentrancyForbidden`,
  `ErrorBuiltinRouteRequired`, `ErrorModuleNotRoutable`,
  `ErrorCredentialStale`, `ErrorEpochStale`, `ErrorConfigurationNonceStale`,
  `ErrorValidatorNotFound`.
- `SmartAccountInvocationContext.cs`: `EnterAccount`,
  `IsResetInitialization`, `CloseResetInitialization`.

IDL (neo-os-aa checkout): `docs/proposals/smartaccount-v4.1.idl.json`
(`storage.accountControl`, `configuration`, `methods`, `events`).

Tests: `tests/SmartAccount.Native.Tests/` (neo-os-aa) and
`tests/Neo.UnitTests/SmartContract/Native/` (here): `UT_SmartAccount.cs`,
`UT_SmartAccountAuthorization.cs`, `UT_SmartAccountKernel.cs`,
`UT_SmartAccountProtocol.cs`, `UT_SmartAccountRecords.cs`.
