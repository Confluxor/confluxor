# Compiled enforcement inventory

Build the product assemblies in Release with portable PDBs. Run the inventory on the exact source checkout and all shipped Orchestrix assemblies, including the Worker and optional operator tools. The tool verifies the DLL/PDB relationship and each non-generated production source checksum. The input identifies compiled methods, native imports, IL offsets, typed call sites, delegate bindings, async state machines and possible virtual/interface implementations. It loads metadata for the selected adapters without starting them.

```sh
dotnet run --project tests/independent/governance/effect-inventory/EffectInventory.csproj -c Release -- SOURCE_CHECKOUT CALLS_JSON ASSEMBLY...
python3 -I -B tests/independent/governance/effect-inventory/project.py SOURCE_CHECKOUT CALLS_JSON BOUNDARIES_JSON
```

Each registered HTTP site retains its source expression, actual delegate metadata IDs and the possible transitive effect methods reached through those bindings. Multiple concrete endpoints can share one registration. The lookup includes possible implementations of dispatch contracts. Framework callbacks, environment-selected branches, dynamic delegate invocation, native code, operator utilities and externally held controls need separate inspection. The full IL graph retains API references outside the categorized boundary list for that inspection.

For an enforcement finding, establish the actual enabled production call path, actor, target, applicable version, authority lock, durable denial, intent, effect, outcome, disclosure and handling of a lost acknowledgment. Static reachability alone cannot establish those properties. Record independent functional, native and platform results against the same commit as the candidate they qualify. Keep generated inventories and receipts in private coordination storage.
