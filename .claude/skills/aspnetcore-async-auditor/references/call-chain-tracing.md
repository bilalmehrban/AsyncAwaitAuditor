# Call-chain tracing protocol

The scanner and `grep` are **discovery** only. A candidate becomes a finding only after the trace below. Never rate severity from the line alone.

## Tool preference (fewest tokens for the same answer)
1. Roslyn-backed MCP tools if available (e.g. `find_callers`, `find_references`, `find_implementations`, `find_overrides`, `get_di_registrations`, `get_endpoint_map`, `get_type_hierarchy`, `get_symbol_source`, `get_diagnostics`, `detect_antipatterns`, `analyze_change_impact`). They resolve overloads, interfaces and extension methods that text search cannot.
2. A C# language server (LSP): go-to-definition, find-references, call hierarchy.
3. `dotnet build` diagnostics (CS4014, CS1998, CA2016, CA1849 ... see `modern-dotnet-guidance.md`).
4. `Grep`/`Glob` only for non-semantic targets (string literals, config keys, `AddScoped` registrations, file discovery) or when no semantic tool covers the file.
If no semantic tool is available, say so in the report's limitations and lower Confidence accordingly.

## The ten-step trace (run for each candidate)
1. **Containing member.** Name the method/lambda/local function, its class, and whether it is `async`, a constructor, a property getter, an iterator, an event handler, an override/interface implementation.
2. **Callers.** Find every caller (not just the first). Include interface callers: resolve the interface method and list its implementations *and* the call sites typed against the interface.
3. **Path across boundaries.** Follow caller-of-caller until a **root**: controller action, Minimal API handler, middleware, filter, hub method, hosted service, `Main`/startup, timer/event, test. Record the chain as `Root -> A -> B -> Candidate`.
4. **Is the task awaited by each caller?** At each hop check: `await`, `return task` (propagates to the next hop), stored in variable then awaited later, passed to `WhenAll`, discarded (`_ =`), dropped (statement), `.Result`/`.Wait()`, `ContinueWith`, handed to a queue. One discard anywhere breaks observation for everything below it.
5. **Follow to completion.** Where does the task finally complete or get abandoned? Who owns the scope/resources until then (`using`, DI scope, `CancellationTokenSource`)?
6. **Exception path.** Where would an exception surface? A `try/catch` at which hop? Does it swallow cancellation? Does a fire-and-forget body have its own catch?
7. **Cancellation path.** Does a token enter at the root (`RequestAborted`/`stoppingToken`)? List every hop that accepts it and the first hop that drops it. Check overloads: does the dropped call have a token overload on this library version?
8. **DI lifetimes.** For each type in the chain, find registrations (`AddScoped/Singleton/Transient/AddHostedService/AddHttpClient`). Flag captive dependencies and scoped state used after scope end. Remember factory/`implementationFactory` registrations and `TryAdd*`, plus conditional registration by environment.
9. **Lifecycle.** Classify the root: request / hosted / startup / ambient (`aspnetcore-lifecycle.md`). Hosting model (`modern-dotnet-guidance.md`): decides deadlock vs. starvation language and severity.
10. **Runtime consequence.** State what actually happens, to whom, under what load, using the vocabulary in `finding-format-and-severity.md`. If it needs runtime data (traffic, pool settings, configuration), say "Potential defect requiring runtime context" and say which data decides it.

Record a compact trace in every finding (`Trace:` line): `POST /orders (OrdersController.Create) -> OrderService.PlaceAsync -> OrderRepository.Save -> db.SaveChanges() [blocking]`.

## Dynamic dispatch and unresolved targets (report, do not guess)
- **Interfaces / virtual members:** enumerate all implementations; analyze each that is registered in DI for that interface (check `RegisterType`/`AddScoped<IFoo, Foo>` and decorators). If implementations live in another assembly/NuGet package you cannot inspect, write "external implementation not analyzed" and downgrade Confidence.
- **Delegates / `Func<Task>` / event handlers / `Action`:** find assignments and invocations; async lambdas stored as `Action` are `async void`. Callbacks registered at runtime (plugins, reflection, `MapGroup` + `AddEndpointFilter`) may be invisible - say so.
- **Extension methods:** resolve to the static method (`get_symbol_source`); library extensions (`IQueryable.ToListAsync`) are semantically known; custom ones need reading.
- **Generic host / middleware order:** read `Program.cs` pipeline order when middleware affects the lifecycle (e.g. response buffering, exception handler position).
- **Source generators, T4, partial classes:** read generated outputs when relevant.
- **Reflection/DI-by-convention (Scrutor assembly scanning, MediatR handlers, MassTransit consumers, Hangfire jobs):** handlers are invoked by a framework; find the dispatch contract (does the framework await the handler's task and pass a token?).
- **MediatR/mediator indirections:** `Send(request, ct)` -> `Handle(request, ct)`; confirm the token is actually forwarded by pipeline behaviors.
- **Azure Functions / WebJobs triggers:** the runtime awaits the function's `Task` and supplies a token binding; treat as a request-like root.

## Chain patterns worth recognizing
| Pattern | What to verify |
|---|---|
| Service awaits correctly, controller discards the returned task | the *controller* line is the defect; the service is fine (report at controller, mention service as callee) |
| Token threaded through services, repository drops it before EF | report at repository/EF call; callers are "affected" |
| Sync wrapper (`GetFoo() => GetFooAsync().Result`) used by many callers | one finding at the wrapper with N callers listed; fix = make wrapper async and migrate callers bottom-up or keep wrapper and explain why |
| `async void` handler subscribed to an event | legitimate only if the delegate type is `void` and the body is guarded |
| Fire-and-forget in a singleton hosted service loop vs. in a scoped controller | different lifecycle, different severity |
| `Task` returned through 3 layers and awaited at the root | no defect; do not report intermediate non-async pass-through methods |

## Stopping rule
Stop tracing when you reach a root that awaits the task and observes exceptions, or when the call leaves analyzable code (external assembly) - then record the limitation. Do not trace beyond what changes severity or the fix.

## References
- Roslyn / semantic navigation: use the available MCP/LSP tools; no external documentation required.
- Hosted services and lifetimes: <https://learn.microsoft.com/aspnet/core/fundamentals/host/hosted-services>
- DI lifetimes: <https://learn.microsoft.com/dotnet/core/extensions/dependency-injection#service-lifetimes>
