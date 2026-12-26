# Stage 3 security review

Arvi uses a literal HTTP loopback endpoint, disables proxy, redirect and cookie processing, and verifies exact local GGUF inventory before generation or residency changes. Identifiable remote/cloud models are excluded. Ollama cloud settings and listening interfaces are controlled by the runtime operator, not the desktop. The live server logged cloud features disabled and listened on loopback only. The pre-existing tray process was not reconfigured. Loopback does not authenticate other processes and does not isolate shared residency.

The HTTP client bounds payload and response sizes, bounds NDJSON records, enforces streaming deadlines, and sanitizes runtime errors. The scheduler bounds waiting work and per-stream buffering and stops slow consumers. Configuration ranges and cross-field limits are validated before persistence. Prompt templates are bounded plain text, not executable code. WPF renders output as text. No commands, tools, cloud credentials, remote resources or automatic download calls are exposed by the integration.

The additive migration preserves existing records and uses the existing SQLite verified backup/restore path. Foreign keys and indices guard model/template invariants. Logs allow numeric timing, status and token fields, and exclude prompt, reply and reasoning strings. Compile-time boundaries keep the scheduler independent of WPF and Ollama.

The direct and transitive dependency audit used dotnet package list with --vulnerable and --include-transitive. It returned no known vulnerable packages for the eight projects from the configured sources. This is an advisory snapshot, not a guarantee against unknown issues. No new NuGet dependencies were added in Step 3.

Pending checks are the disconnected run and verification of the intended long-running runtime configuration. No elevated privileges or weakened security controls are required for normal use.

## Final stabilization audit

The refreshed direct/transitive advisory check reported no known vulnerabilities from the configured NuGet sources for all eight projects. The final review found no critical or high-severity issue in the exercised app paths. The main remaining operational risks are unauthenticated shared loopback access and the existing tray instance's cloud features, which its log still reported as enabled. The app continues to check an exact cached local GGUF tag and the controlled live tests used cloud disabled. No firewall, adapter, antivirus, database permissions, or tray-server configuration was altered. Actual disconnected operation is pending.
