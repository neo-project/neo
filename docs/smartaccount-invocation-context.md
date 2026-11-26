# Native SmartAccount invocation authority

## Purpose

`SmartAccountInvocationContext` is the engine-local state the native core keeps
while an entry of one account is in progress. It answers five questions and
nothing else:

- which account is entered (the re-entrancy lock),
- which module callback is in progress, and in which phase,
- which frame is the account's dispatched target,
- which composite validation is in progress and which members approved,
- whether a recovery seat holds the restricted post-reset initialization claim.

It is reached through `ApplicationEngine.GetState` and is never serialized into
ledger storage. It does not establish a witness, validate code identity, admit
plugins or register SmartAccount; those obligations remain with the complete
native service. It carries no gas counter: a callback runs inside the declared
system fee of the transaction, so the class has nothing to count.

The editable source is
`contracts/native/SmartAccount/SmartAccountInvocationContext.cs` in the
neo-os-aa checkout. The copy under
`src/Neo/SmartContract/Native/` here is generated from it
(`scripts/sync_native_smartaccount.py`). This page follows that source.

## Lifetime

The context is created on first use (`SmartAccount.Context(engine)` in
`SmartAccount.cs`) and lives with the engine. Every grant inside it lives
exactly as long as the native call that opened it:

- the account lock and the target grant are `using` scopes, so they are
  released when the entry returns and when it throws;
- a module callback is restored in the `finally` block of the call that opened
  it (`CallModuleAsync` in `SmartAccount.Modules.cs`);
- the composite validation state is cleared in the `finally` block of the
  validation pass (`ValidateOperationAsync` in `SmartAccount.Execution.cs`).

There is no revoke path and no reset method. A VM `FAULT` ends the engine, and
engine-local state is not carried into another engine, so nothing has to be
revoked. Ledger rollback remains the engine snapshot's responsibility.

## The account re-entrancy lock

`EnterAccount(accountId)` validates the identity (non-null and non-zero,
otherwise `SA_OPERATION_MALFORMED`), refuses the entry while any account is
already entered (`SA_REENTRANCY_FORBIDDEN`), records the account and derives its
proxy address with `SmartAccountProtocol.GetAccountAddress`. It returns an
`IDisposable` scope that clears both fields.

The refusal covers both cases named in spec §3.6: entering the same account
again is direct re-entry, and entering a different account while one is entered
is cross-account recursion. Accounts therefore do not nest.

`IsAccountProxyActive(address)` is true while `address` is the proxy of the
entered account. `ApplicationEngine.CheckWitnessInternal` uses it so that an
active account proxy is never authorized through the transaction-signer fast
path: the proxy is routed to `IsWitnessAuthorized` instead. The service's own
hash is never a witness.

## The current callback identity

`SmartAccountCallbackPhase` names the phases a callback may belong to:
`Validation`, `HookPre`, `TargetDispatch`, `HookPost`, `Completion`,
`Configuration`, `MemberValidation` and `HookPlanning`.

`EnterCallback(accountId, moduleId, contract, phase, anchor)` requires the
entered account, returns the callback it suspends (module id, contract, phase
and anchor), and records the new one. `ExitCallback(suspended)` puts the
suspended callback back. The anchor is the `ExecutionContextState` of the core
frame that made the call, captured by `CallModuleAsync` right after
`CallFromNativeContractRawAsync`.

A leaf member validated through its composite parent is the case the
suspend-and-restore pair exists for: the parent's `validateUserOp` callback is
open, the parent calls `validateMember`, the member's own `validateUserOp`
callback replaces the current identity, and the parent's identity is restored
when the member returns.

`IsModuleAuthorized(engine, accountId, phase)` is true only when all of the
following hold:

- a callback is open and its anchor is set;
- the entered account is `accountId`;
- the open callback's phase is `phase`;
- `AllowsPhase(engine, phase)`: an Application invocation may address every
  phase; a Verification invocation may address only `Validation`,
  `MemberValidation` and `HookPlanning`; no other trigger addresses account
  state;
- the frame calling the core is the anchor itself, by reference equality.

`QueryCaller` returns no caller while the engine is in `FAULT` or when the
current script hash is not the service, so the query cannot be answered from
another contract's frame. A nested call made by the module, or a fresh call to
the same contract, has a different frame and does not inherit the grant.
`CallbackModuleId` and `CallbackContract` expose the open callback's identity
to `validateMember`.

## The target anchor frame

`EnterTarget(accountId, target, anchor)` requires the entered account, refuses
the service itself as target (`SA_PHASE_VIOLATION`; `executeUserOp` refuses it
earlier as well) and records the target's frame. The returned scope clears it.
Any other contract, native ones included, may be the target.

`IsTargetAuthorized(engine, accountId)` and `IsWitnessAuthorized(engine,
accountAddress)` are true only during an Application invocation, while no
module callback is open, and when the frame that called the account proxy is
the anchored target frame. `IsWitnessAuthorized` additionally requires
`accountAddress` to be the entered account's own address.

Only that exact frame acts as the account. Anything the target calls in turn
(nested contracts, native ones included, dynamic scripts) is excluded, and a
module callback never carries the account witness. Both queries are additional
constraints, not replacements for the transaction witness and scope checks.

## The composite validation state

`Validation` holds the operation of record of one validation pass:
`ValidatorId`, `CredentialGeneration`, copies of the signed bytes and the
digest, the set of `ValidatedMembers`, and the `ApprovedIds` and
`ApprovedModules` lists.

`ValidateOperationAsync` writes it before routing and clears it in its
`finally` block. `validateMember` requires a `Validation`-phase module grant
and a present state, checks that the forwarded digest and the re-encoded
forwarded operation equal the state's copies, that the open callback is the
routed validator itself, and that the parent still carries the captured
credential generation. It refuses a member that is already in
`ValidatedMembers`, calls the member under the `MemberValidation` phase, and
records the approval. When the composite's `validateUserOp` returns approved,
`ValidateAsync` copies the approved ids and modules into the outcome, which
the completion pass later dispatches.

## The restricted post-reset initialization

`resetAccount` removes every module instance of the account. The same recovery
seat must be able to land one install-only composition in the same
transaction, so the reset ends with `OpenResetInitialization(accountId, seat,
authorityEpoch)`. The claim is engine-local and single-use, and it is bound to
the account, to the seat that reset it and to the post-reset authority epoch.

- `HasResetInitialization(accountId)` makes a second reset of the same account
  in the same engine fail with `SA_PHASE_VIOLATION`.
- `IsResetInitialization(accountId, caller, authorityEpoch)` is consulted by
  `applyConfigurationActions`. For the claiming seat every action must be
  `installModule` (`SA_UNAUTHORIZED` otherwise); any other caller still needs
  the bound governance instance. The claim cannot reach custody, `configure`,
  `uninstallModule`, the built-in switches or the required-validator pin.
- A successful restricted landing must leave a governance-capable validator
  installed, is saved without a second configuration step (the reset already
  advanced epoch, nonce and control revision once), and ends with
  `CloseResetInitialization(accountId)`.

## Errors raised by this class

| Condition | Error |
| --- | --- |
| Identity null or zero (`EnterAccount`) | `SA_OPERATION_MALFORMED` |
| An account is already entered | `SA_REENTRANCY_FORBIDDEN` |
| A grant is requested without the entered account | `SA_PHASE_VIOLATION` |
| The dispatch target is the service itself | `SA_PHASE_VIOLATION` |

Malformed input is rejected before any state is installed. A rejected entry
changes nothing. Resource use is constant for the lock, the callback and the
target grants, and the reset-initialization dictionary holds at most one entry
per account reset in the engine.

## Example and verification

For account A, a hook's `HookPre` callback cannot query the `Validation` grant:
its phase differs. A leaf member reached through `validateMember` holds the
`MemberValidation` identity while it runs, and the parent's `Validation`
identity is back when it returns; a contract the member calls in turn holds
neither. While A's target frame runs, only that frame may act as A's witness,
and a module callback open at the same time makes the target queries false.

Tests of this component need exact frame identity, phase and account
separation, the Verification-trigger limit, the suspend and restore of a
nested callback, the duplicate-member refusal, the reset claim's binding to
seat and epoch, and release on both the return and the exception path. These
checks are engine-integration evidence, not a complete native service or full
NeoVM refinement certificate. No network activation or ordinary contract
migration is performed by this engine-local component.
