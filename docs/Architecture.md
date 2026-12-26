# Architecture

| Project | Responsibility |
| --- | --- |
| Arvi.Domain | Conversation and message entities |
| Arvi.Application | Service contracts, inference scheduling, context budgeting and validation |
| Arvi.Infrastructure | SQLite conversation, model, prompt and preference repositories, legacy JSON import, migrations and per-operation access, file logging and diagnostics |
| Arvi.AI | Loopback Ollama client, local runtime health and model discovery |
| Arvi.Windows | Instance ownership, local activation, startup registration and Windows theme detection |
| Arvi.Desktop | WPF views, ViewModels, resource dictionaries and the composition root |

The desktop composes application contracts with their implementations through the Generic Host. Application and domain code have no WPF dependencies. Local inference uses `IChatResponseService` and the runtime-independent `ILLMClient` contract. Chat submits to the bounded inference scheduler, which serializes generation and residency operations behind the client. See [inference management](stage-03/inference-management/inference-management.md).

Primary ownership precedes Host startup. Settings recovery and theme selection precede the first window. Normal visible startup reports readiness at WPF's first ContentRendered event. An intentionally hidden startup records readiness after tray and activation initialization. Archive maintenance runs after readiness, and shutdown observes the scheduled task within the existing cleanup budget.

Chat and Settings retain session state through their ViewModels. View templates render the active page. Chat observes its active collection only while loaded and recycles off-screen message containers. Orb animation clocks are removed when hidden, minimized, or unloaded. Theme switching replaces one dictionary while shared templates retain dynamic brush references.

The tray restores the existing window. Shutdown cancels chat and IPC, disposes tray resources, stops the Host, and closes the log sink before releasing primary ownership. Forced Windows termination can interrupt cleanup.

The database initializer runs off the Dispatcher before loading persisted settings and applying the startup theme. It gates database operations on successful migration and connection-policy verification. See [Database foundation](Database.md).

Stage 2 management adds shared connection leases and exclusive maintenance ownership through operating-system file handles. Backup catalogs and operation journals are independent of the active SQLite database. Restore completes during restart, allowing the existing startup path to reload settings and Chat state. The automatic backup loop starts after readiness and is cancelled and observed during shutdown. See [Database management](DatabaseManagement.md).
