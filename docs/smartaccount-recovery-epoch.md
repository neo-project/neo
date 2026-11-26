# Native SmartAccount recovery seat and account reset

## Purpose and status

This page describes the one recovery landing of the native SmartAccount core:
which module may reset an account, what `resetAccount` changes, and how the
account is made usable again in the same transaction. It follows the source
as implemented: `ResetAccount`, `RequireRecoverySeat`,
`ApplyConfigurationActions`, `RequireGovernanceInstalled` and
`AssertResetsLanded` in `SmartAccount.Modules.cs`, the post-reset record in
`SmartAccountInvocationContext.cs`, the end-of-script check in
`ApplicationEngine.Execute`, and the `reset` section of the IDL.

The split of work is fixed:

- The core stores no recovery policy. Guardians, the recovery authority, the
  timelock and the pending request are state of the installed recovery module.
- The core stores one thing only: that the account has an installed module of
  type 5, bound to a deployment and a revision. That instance is the recovery
  seat.
- The module decides when a recovery is mature. The core checks the caller,
  the landing and the counters, nothing else (IDL `reset.maturity`).

## Registering the seat

A recovery seat is a module instance of type 5 (`ModuleTypeCodeRecovery`,
name `recovery`). It is installed like any other module, through
`installModule` (a governance landing) or through an install action at
registration, and it must pass the admission rules of the
[admission page](smartaccount-module-admission.md). At most one seat exists
per account (`MaxRecoveryModuleInstances`); replacing one is a remove
followed by an install.

Its profile declares no capability and no routed callback: the canonical
profile of a recovery seat has empty `callbacks`, `compositeLayer` 0 and the
three booleans `false` (`BindProfileAsync` refuses the other capabilities for
a non-validator). The core calls only its `onInstall`, `onUninstall` and, if
declared, `configure`. A seat is never a route: `ResolveRouting` accepts only
validator instances and the built-in route.

## The permission: `RequireRecoverySeat`

The caller of `resetAccount` must be the seat itself:

- `engine.CallingScriptHash` equals `ContractHash` of the installed instance
  of type 5.
- That instance still passes `AssertCodeBinding`: the deployment id and the
  update counter equal the ones recorded at install.

Anything else is `SA_UNAUTHORIZED`. Three consequences follow:

- The custody key, a validator, a governance-capable validator and a witness
  of any kind cannot reset an account.
- A seat whose contract was updated or redeployed cannot reset until it is
  reinstalled, because the recorded identity no longer matches.
- A module calls the entry from inside its own code, so the caller is its
  hash. The shared helper for that is `ModuleSupport.ResetAccount`, one
  `Contract.Call` of `resetAccount` with `CallFlags.All`.

## `resetAccount(accountId, newCustody)`

`ResetAccount` runs these steps in order. Nothing is written before step 6.

1. `Application` trigger; `accountId` is non-zero; the account lock is taken
   (`EnterAccount`).
2. The account exists (`RequireControl`) and is `Active` or `Frozen`. Any
   other status is `SA_ACCOUNT_STATUS`.
3. `RequireRecoverySeat`.
4. A non-zero `newCustody` is neither the core nor a registered proxy
   (`RequireAuthorityAddress`), else `SA_UNAUTHORIZED`. Zero means the
   custody is unchanged.
5. The account has not been reset in this engine
   (`HasResetInitialization`), else `SA_PHASE_VIOLATION`.
6. Every instance is deleted, validators first, then hooks, then the seat
   itself. `ModuleInstanceRemoved(accountId, moduleId)` is sent for each. No
   module is called, not even `onUninstall`.
7. Every `0x56` cursor row and every `0x5C` namespace row of the account is
   deleted (`DeleteAccountPrefix`).
8. The control record is restored to defaults: `Custody` is `newCustody`
   when non-zero; `RequiredValidatorId` is 0; both built-in switches are
   `true`; `Status` is `Active`. Then `AdvanceAuthority` adds 1 to the
   authority epoch, 1 to the configuration nonce and 1 to the control
   revision, and the record is saved.
9. `OpenResetInitialization(accountId, seat, authorityEpoch)` opens the
   post-reset claim for the seat.
10. `AccountReset(accountId, custody, authorityEpoch)` is sent with the
    custody and the epoch after the change.

What a reset does not touch:

- the `accountId` and the proxy address; the `0x11` proxy row stays;
- `NextModuleId`: the allocator continues, so no module id is ever reused;
- the storage of any module. The core only removes its own rows; a module
  keeps whatever it stored under the old instance identity.

The core verifies no witness for `newCustody` and does not require it to
differ from the current custody: who may rotate custody is the seat's policy.
A fault after step 6 fails the whole transaction, reset included.

The reset is the first half of one transaction, not a state an account can
rest in. When the script halts, `ApplicationEngine.Execute` calls
`AssertResetsLanded`, which runs `RequireGovernanceInstalled` once more for
every account this engine has reset (`ResetAccounts`). Without that rule the
seat could let the transaction end right after the reset, and the account
would have no instance and therefore no governance caller for any later
configuration. The IDL states the rule as a condition on the transaction:
it has to end with a governance-capable, code-bound validator.

## What the counters invalidate

- Operations signed before the reset carry the old authority epoch and
  configuration nonce. `RequireNonceChannel` refuses them with
  `SA_EPOCH_STALE` before any authorization. Both counters are inside the
  digest domain, so this cannot be re-signed into validity
  (`ComputeOperationDigest`).
- An operation that names a validator id names an instance that no longer
  exists: `ResolveRouting` answers `SA_VALIDATOR_NOT_FOUND`.
- The nonce channels of the old epoch are gone twice over: the derivation
  includes the authority epoch (`ComputeNonceNamespaceDigest`), and the
  cursor rows were deleted in step 7.
- A reinstalled module starts again with `ModuleRevision` 1,
  `CredentialGeneration` 1 and a new module id. `revokeModuleCredentials` is
  not part of a reset; it adds 1 to the generation of one validator instance
  that stays installed.

## The post-reset landing

After step 6 the account has no instance, so it has no governance caller: a
later `installModule`, `removeModule`, `configureModule` or
`setBuiltinAuthorization` would be refused with `SA_UNAUTHORIZED`. The core
therefore hands the seat one restricted landing, in the same engine:

- The record is engine-local (`_resetInitializations`), keyed by the account and
  bound to the seat and to the authority epoch after the reset
  (`IsResetInitialization`). The claim it carries is single-use:
  `CloseResetInitialization` clears the epoch and so ends the claim. It cannot
  be used from another transaction, by another caller, or after the epoch
  moved again.
- It is reachable only through
  `applyConfigurationActions(accountId, actions)`. The account must be
  `Active`, the batch has 1 to `MaxConfigurationActions` (16) actions, and
  every action must be an install (code 1). A remove, a configure, a
  built-in switch change or a required-validator pin is `SA_UNAUTHORIZED`.
  Any other caller still needs `RequireGovernanceCaller`.
- The installs run in order and pass every admission rule; each carries the
  32-byte `profileDigest` that must equal the digest of the profile the module
  returns. The control record is saved before each following action.
- The landing must pass `RequireFinalOperationRoute` and
  `RequireGovernanceInstalled`: at least one installed validator must keep the
  `governance` capability with an intact code binding, else
  `SA_UNAUTHORIZED`. This keeps the account governable afterwards.
- The landing does not advance the counters again: the reset advanced the
  epoch, the nonce and the revision exactly once.

The row outlives the claim: it stays for the whole engine as the record that
this engine reset the account. One record therefore serves the claim and the
end-of-script check, and it is also what refuses a second reset of the same
account after a landing (step 5).

A transaction that ends without the landing faults with `SA_UNAUTHORIZED`
and the reset is rolled back. So does a transaction in which the seat lands a
composition and a later call, for example a governance call of the new
instance, removes the last governance-capable validator: the check reads the
state at the halt, not the state at the landing.

## Reading the result

- `getAccount(accountId)` reports the post-reset custody, status, authority
  epoch, configuration nonce and control revision. There is no separate
  epoch getter.
- `getModules(accountId, "recovery", 0, limit)` is empty after the reset
  until a new seat is installed.
- `AccountReset` is the only event of the reset landing. Ids 11, 14 and 15
  (`RecoveryPolicySet`, `ThresholdPolicySet`, `MessageSubjectUpdated`) are
  retired and never reused (IDL `retiredEvents`).

## Retired native surface

The IDL lists the recovery lifecycle as retired native methods
(`retiredNativeSurface.methods`): `setRecoveryPolicy`, `beginRecovery`,
`cancelRecovery`, `executeRecovery`, `getRecoveryStatus`. Their replacements
are the corresponding methods of `RecoveryModule`; `executeRecovery` hands the
approved custody to the native `resetAccount`. No native method stores or
returns a recovery policy.

## Errors

| Code | Raised by | Condition |
| --- | --- | --- |
| `SA_UNAUTHORIZED` | `RequireRecoverySeat` | the caller is not the installed, code-bound seat |
| `SA_UNAUTHORIZED` | `RequireAuthorityAddress` | `newCustody` is the core or a registered proxy |
| `SA_PHASE_VIOLATION` | `ResetAccount` | a second reset of the account in the same engine |
| `SA_ACCOUNT_STATUS` | `ResetAccount` | the stored status is neither `Active` nor `Frozen` |
| `SA_ACCOUNT_NOT_FOUND` | `RequireControl` | unknown account |
| `SA_REENTRANCY_FORBIDDEN` | `EnterAccount` | the account is already entered |
| `SA_UNAUTHORIZED` | `ApplyConfigurationActions` | a non-install action in the restricted landing, or a caller that is neither the seat nor the governance caller |
| `SA_UNAUTHORIZED` | `RequireGovernanceInstalled` | the landing leaves no governance-capable validator |
| `SA_UNAUTHORIZED` | `AssertResetsLanded` | the script halts and an account reset in this engine has no governance-capable, code-bound validator |
| `SA_BUILTIN_ROUTE_REQUIRED` | `RequireFinalOperationRoute` | the landing leaves no operation route |

## Tests

The editable copies are under `tests/SmartAccount.Native.Tests/` in the
neo-os-aa checkout; the copies under
`tests/Neo.UnitTests/SmartContract/Native/` here are generated from them.

```sh
dotnet test tests/Neo.UnitTests/Neo.UnitTests.csproj --filter 'FullyQualifiedName~UT_SmartAccount'
```

- `UT_SmartAccountAuthorization`:
  `TheAccountResetBelongsToTheRecoverySeatAlone`,
  `AFaultAfterTheResetRevertsTheWholeRotation`.
- `UT_SmartAccountKernel`: `AResetRequiresTheRecoverySeat`,
  `AResetInitializationLandsOneUsableComposition`,
  `ARestrictedInitializationCannotLandAnythingButInstalls`,
  `AResetWhoseTransactionEndsWithoutAGovernanceFaults`,
  `AGovernanceRemovedAfterTheLandingFaultsTheTransaction`,
  `AnOrdinaryLandingNeedsTheBoundCodeGovernanceCaller`.
- `tests/SmartAccount.Native.Tests/Integration/UT_SmartAccountStandardModules.cs`
  (neo-os-aa only): `FrozenAccountRecoversThroughDeployedSeatAfterTimelock`.

## Referenced source symbols

Native contract (`contracts/native/SmartAccount/`, neo-os-aa checkout):

- `SmartAccount.Modules.cs`: `ResetAccount`, `RequireRecoverySeat`,
  `ApplyConfigurationActions`, `AssertResetsLanded`,
  `RequireGovernanceInstalled`,
  `RequireGovernanceCaller`, `RequireFinalOperationRoute`, `DeleteAccountPrefix`,
  `DeleteModuleInstance`, `EnumerateModuleIds`, `RevokeModuleCredentials`,
  `InstallModuleCoreAsync`, `AssertModuleCodeBinding`, `ModuleTypeCodeFromName`.
- `SmartAccountInvocationContext.cs`: `SmartAccountInvocationContext`
  (`_resetInitializations`, `HasResetInitialization`,
  `OpenResetInitialization`, `IsResetInitialization`,
  `CloseResetInitialization`, `ResetAccounts`, `EnterAccount`).
- `ApplicationEngine.cs`: `Execute`, `OnFault`.
- `SmartAccount.cs`: `ProxyPrefix`, `Key`, `RequireApplication`,
  `RequireAuthorityAddress`, `TryControl`, `RequireControl`, `SaveControl`,
  `GetAccount`.
- `SmartAccount.Execution.cs`: `ResolveRouting`, `RequireNonceChannel`.
- `SmartAccountProtocol.cs`: `ComputeOperationDigest`,
  `ComputeNonceNamespaceDigest`.
- `SmartAccountRecords.cs`: `AccountControl` (`AdvanceAuthority`,
  `AllocateModuleId`).
- `SmartAccountModulePolicy.cs`: `BindProfileAsync`, `AssertCodeBinding`.
- `SmartAccountModuleProtocol.cs`: `ModuleTypeCodeRecovery`,
  `MaxRecoveryModuleInstances`, `MaxConfigurationActions`,
  `ActionInstallModule`, `PrefixNonceCursor`, `PrefixNonceNamespace`,
  `ErrorUnauthorized`, `ErrorPhaseViolation`, `ErrorAccountStatus`,
  `ErrorAccountNotFound`, `ErrorReentrancyForbidden`,
  `ErrorBuiltinRouteRequired`, `EventNameAccountReset`,
  `EventNameModuleInstanceRemoved`.

Modules (neo-os-aa checkout): `contracts/modules/RecoveryModule/RecoveryModule.cs`
(class comment, `ModuleProfileJson`),
`contracts/modules/Shared/ModuleSupport.cs` (`ResetAccount`).

IDL (neo-os-aa checkout): `docs/proposals/smartaccount-v4.1.idl.json`
(`reset`, `retiredNativeSurface.methods`, `retiredEvents`, `methods`
`resetAccount` and `applyConfigurationActions`).

Tests: `tests/SmartAccount.Native.Tests/` (neo-os-aa):
`UT_SmartAccountAuthorization.cs`, `UT_SmartAccountKernel.cs`,
`Integration/UT_SmartAccountStandardModules.cs`; the first two also under
`tests/Neo.UnitTests/SmartContract/Native/` here.
