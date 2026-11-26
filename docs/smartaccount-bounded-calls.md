# Bounded contract callbacks (removed)

`System.Contract.CallWithGasLimit(contractHash, method, callFlags, gasLimit, args)`
and the per-callback budgets it enforced are removed from this core (native
SmartAccount v4.1). No engine service of that name is registered;
`UT_ApplicationEngine_NativeRawCall` asserts its absence. A contract call has no
child budget: the transaction's declared `SystemFee` is the only limit, and every
frame of the engine shares it. The bounded-call tests and receipts described by
the previous version of this page were evidence for the removed design only.

## What the engine keeps for native SmartAccount

Outside the generated native contract (`src/Neo/SmartContract/Native/SmartAccount*.cs`),
the engine differs from upstream Neo in these places:

- `ApplicationEngine.CallFromNativeContractRawAsync(caller, target, method, flags, args)`
  (`ApplicationEngine.NativeCalls.cs`): the current native contract calls a deployed
  contract with explicit call flags and receives the exact VM type of the result.
  It requires `HF_SmartAccountV1`, a native current script hash and a matching
  `caller`, and charges the `System.Contract.Call` price. It creates no budget.
- `ApplicationEngine.AddNativeCpuFee(cpuFee)` (`ApplicationEngine.cs`): charges CPU
  work in the currently resumed native frame.
- `ApplicationEngine.CheckWitnessInternal` (`ApplicationEngine.Runtime.cs`), three
  checks under `HF_SmartAccountV1`: the native SmartAccount hash itself is never a
  witness; an account proxy is a witness only for the frame of its own target
  dispatch (`SmartAccountInvocationContext.IsAccountProxyActive`); a signer whose
  verification script is an account proxy script
  (`SmartAccountProtocol.IsProxyVerificationScript`) is never a witness through
  signer scopes or the caller-identity shortcut.
- Engine state: `SmartAccountInvocationContext`, read through `GetState<T>`. It
  holds the entered account, the module callback in progress, the target frame and
  the composite validation of one native entry.
- Activation: `HF_SmartAccountV1` must be configured explicitly.
  `ProtocolSettings.EnsureOmmitedHardforks` does not default it to 0,
  `NativeContract.IsActive` keeps the native service disabled when its height is
  omitted, and `ApplicationEngine.IsHardforkEnabled` evaluates the gate against the
  committed chain index when no block is persisting.

No nested `ExecutionEngine`, opcode interpreter or lease scope stack is used: the
core reads the operation back from the transaction script by a fixed-tail byte
comparison plus literal decoding (`SmartAccountProtocol.ValidateEntryScript`) and
never executes or builds a script.
