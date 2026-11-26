# Native SmartAccount callback dispatch

Native SmartAccount (v4.1) calls deployed contracts from the native core for
validator and hook callbacks, lifecycle callbacks, module profile reads and the
operation target. These calls go through one engine bridge,
`ApplicationEngine.CallFromNativeContractRawAsync`. There is no per-callback gas
budget: a callback runs inside the declared `SystemFee` of the transaction, like
every other frame. `System.Contract.CallWithGasLimit` and
`CallFromNativeContractWithGasLimitAsync` are removed; see
[smartaccount-bounded-calls.md](smartaccount-bounded-calls.md).

This page describes what the engine keeps outside the native contract itself
(`src/Neo/SmartContract/Native/SmartAccount*.cs`).

## `CallFromNativeContractRawAsync`

`ApplicationEngine.CallFromNativeContractRawAsync(caller, target, method, flags,
args)` (`ApplicationEngine.NativeCalls.cs`) returns `ContractTask<StackItem>`.

Admission, all before any callee code runs:

- `HF_SmartAccountV1` is active, `caller` equals the current script hash and
  `caller` is a native contract; otherwise
  `InvalidOperationException("Raw native dispatch requires an activated native caller.")`.
- The dispatching frame holds `ReadStates | AllowCall`.
- `method` is non-empty, does not start with `_`, and `flags` is a subset of
  `CallFlags.All`.

What it does:

- Charges the `System.Contract.Call` price once (`FixedPrice * _execFeeFactor`),
  before the target is resolved, so a refused dispatch has paid. The whitelist
  state of the dispatching native frame decides whether that price is waived.
- Loads the target through the ordinary `CallContractInternal` path: a blocked
  contract is refused, a safe method loses `WriteStates | AllowNotify`, the
  manifest `CanCall` check applies, and the callee receives `flags & callerFlags`,
  so a callback can never be elevated above the native caller.
- Passes `hasReturnValue: false` only for `Void` methods. The result keeps its
  exact VM type (`Boolean` stays `Boolean`, `Integer`, `ByteString`, `Array`,
  `Map` are returned as is) and a `Void` method yields `Null`. The native protocol
  checks types itself; nothing is coerced.
- Marks the new context as a dynamic call whose native caller is `caller`, so
  `Runtime.CallingScriptHash` inside the callback is the native core, not the
  transaction script.
- Reports the dispatch to the diagnostic once (`Diagnostic?.CallFromNative`).

The callback is scheduled as a dynamic call: when its context unloads, an empty
stack produces `Null`, more than one result is refused, and the native
continuation resumes with `CurrentScriptHash == caller`. The result is delivered
to the awaiting native frame and never pushed to the result stack. A VM fault in
the callback surfaces as `VMUnhandledException` and faults the outer invocation;
consumed fees are not refunded.

Call sites in the native contract:

| Caller | Flags | Phase |
| --- | --- | --- |
| `executeUserOp` target dispatch (`SmartAccount.Execution.cs`) | `All` | `TargetDispatch` |
| `validateUserOp`, `planHooks` | `ReadOnly` | `Validation`, `HookPlanning` |
| `preCheck`, `postCheck`, `onUserOpComplete` | `All` | `HookPre`, `HookPost`, `Completion` |
| `onInstall`, `configure`, `onUninstall` | `All` | `Configuration` |
| `getModuleProfile` (`SmartAccountModulePolicy.cs`) | `ReadStates` | profile binding |

## `AddNativeCpuFee`

`ApplicationEngine.AddNativeCpuFee(long cpuFee)` (`ApplicationEngine.cs`) charges
CPU work that the core does itself instead of executing a script. It rejects a
negative fee and a current frame that is not native, charges `cpuFee *
_execFeeFactor`, and applies the whitelist state of the current native frame, not
the one of the instruction that is returning. It is used in two places:

- `CheckSigPrice` (1 << 15) per built-in custody P-256 signature in
  `executeUserOp`, where the signature is verified;
- `1 << 12` per canonical operation-view decode handed to a callback.

## The three proxy checks in `CheckWitnessInternal`

`ApplicationEngine.CheckWitnessInternal(hash)` (`ApplicationEngine.Runtime.cs`)
runs three checks before the upstream `CallingScriptHash` shortcut and signer
rules, all under `HF_SmartAccountV1`:

1. `hash` equals the native SmartAccount hash: the result is `false`. Anyone may
   request its dispatch, so its caller identity is never a witness principal.
2. Under the `Application` trigger, when the engine holds a
   `SmartAccountInvocationContext` and `IsAccountProxyActive(hash)` is true: the
   result is `IsWitnessAuthorized(engine, hash)`. An account proxy is a witness
   only for the target frame of its own dispatch, with no callback open.
3. The script container is a transaction in which the signer `hash` carries a
   witness whose verification script is an account proxy script
   (`SmartAccountProtocol.IsProxyVerificationScript`): the result is `false`.
   Signer scopes and witness rules never authorize a proxy.

Only `executeUserOp`, through a verified target dispatch, authorizes an account.
Under the `Verification` trigger `verify` performs admissibility only.

## Engine-local state

`SmartAccountInvocationContext` (`Native/SmartAccountInvocationContext.cs`) is
created lazily by `SmartAccount.Context(engine)` with `GetState<T>`/`SetState`,
so it lives in the engine and dies with the invocation. It records:

- the entered account, and refuses re-entrancy (`ErrorReentrancyForbidden`);
- the callback in progress: account, module id, module contract, phase and the
  anchor `ExecutionContextState` (`EnterCallback`/`ExitCallback`);
- the target frame (`EnterTarget`); the core itself is never a target;
- the validation of the current operation (validator id, credential generation,
  signed bytes, digest, validated members, approved ids and modules);
- the post-reset initialization claim.

It answers `IsModuleAuthorized`, `IsTargetAuthorized`, `IsWitnessAuthorized` and
`IsAccountProxyActive`, which the checks above and the native contract use.

## Hardfork activation wiring

- `Hardfork.HF_SmartAccountV1` is the single activation of the native service:
  `SmartAccount.Activations`, its methods and its events are declared with it.
- `ProtocolSettings.EnsureOmmitedHardforks` does not default it to `0`: an omitted
  height keeps the service disabled (`NativeContract.IsActive` returns `false`).
- `ApplicationEngine.IsHardforkEnabled(HF_SmartAccountV1)` evaluates the gate
  against the committed chain index (`Ledger.CurrentIndex`) when no block is
  persisting, so a memory-pool or RPC engine sees the live height. An explicit
  future height stays disabled; a persisting block uses its own index.
- `NativeContractsCache.GetAllowedMethods` applies the same rule, so an inactive
  service exposes no method.
- `SmartAccount.OnManifestCompose` adds the manifest extra `smartAccount`
  (`abiVersion`, `profileParameterDigest`) once the service is active.

## Tests

```sh
dotnet test tests/Neo.UnitTests/Neo.UnitTests.csproj \
  --filter 'FullyQualifiedName~UT_ApplicationEngine_NativeRawCall'
```

`UT_ApplicationEngine_NativeRawCall` covers admission, exact return types, the
single diagnostic report, caller identity, activation before and at the
activation height, `ReadOnly` and safe methods that cannot write, no flag
elevation, rollback with a native continuation, the whitelist policy of the
dispatching frame, and that `System.Contract.CallWithGasLimit` is not registered.
The SmartAccount suites under `tests/Neo.UnitTests/SmartContract/Native/`
(`UT_SmartAccountInvocationContext`, `UT_SmartAccountAuthorization`,
`UT_SmartAccountSignerSet`, `UT_SmartAccountEnvelope`, `UT_SmartAccountKernel`)
cover the proxy checks, the invocation state and the entry script. The full node
suite remains the release gate; the focused filter alone is not.
