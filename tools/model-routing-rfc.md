# RFC: Provider-agnostic model routing for Orchestrator and Sub-agents

- **Status:** Proposed (Analysis phase — no runtime implementation)
- **Tracking issue:** `urmiaking/Mkx.Templates#8`
- **Codebase baseline:** `master` @ `52fd9f3`
- **Scope boundary:** Architecture RFC and provider capability matrix under `tools/`. No C# runtime routing code, no provider adapters, no new `mkx` CLI commands, no executable JSON Schema (deferred until Phase 1 validates at least two independent adapters), and zero modifications to `template-content/` or downstream consumer repositories.

---

## 1. Decision summary and codebase baseline

Model routing for Mkx developer tooling will be designed as an **optional, provider-agnostic, fail-closed layer** inside the independently versioned `Mkx.Tools` developer CLI ecosystem. It will never be bundled into `Mkx.Templates.Blazor` or injected into generated Blazor applications.

### Verified baseline (`master` @ `52fd9f3`)

- `tools/Mkx.Tools/Program.cs:L36-L69` dispatches exactly five CLI commands: `doctor`, `verify`, `guard`, `context`, and `scaffold`. There are no model routing modules, provider adapters, HTTP LLM clients, or orchestrator configuration contracts in `tools/Mkx.Tools/`.
- `tools/Mkx.Tools/Mkx.Tools.csproj:L1-L24` packages `Mkx.Tools` (`0.1.0`, `net10.0`, `PackAsTool=true`, command `mkx`, `TreatWarningsAsErrors=true`) as an independent local .NET tool with zero third-party NuGet dependencies.
- `tools/README.md` and `README.md` establish that `Mkx.Tools` is opt-in, separately versioned, and never ships inside generated solutions under `template-content/`.
- `tools/provider-evaluation.md` and `tools/agent-benchmark.md` establish repository conventions for evidence-based tool evaluation: separate observed behavior from unmeasured claims, represent unavailable token/usage fields as `null` rather than `0`, and never send private source to a new provider without explicit authorization.

### Downstream consumer boundary (generated templates, GoldEx, and Mini)

- `template-content/` contains no routing config, no provider SDKs, and no runtime dependency on `Mkx.Tools`.
- Downstream repositories such as **GoldEx** and **Mini** are only potential consumers of an optional developer CLI. Modifying GoldEx or introducing an Mkx dependency in GoldEx is out of scope for `#8`.
- Any GoldEx-shaped workflow examples used during Phase 4 validation must run against disposable test projects or synthetic data.
- **Opt-out guarantee:** A developer must be able to keep routing disabled (the default) and continue normal build, test, and publish workflows for generated applications, GoldEx, and Mini with zero behavioral change.

---

## 2. Provider capability matrix

### Evidence classification and verification status

In this analysis environment (`master` @ `52fd9f3`), no external provider CLI binaries (`codex`, `claude`, `gemini`, `ollama`, `lms`) or live API keys were installed or invoked. Accordingly, this matrix strictly separates three evidence states:

1. **Documented (pending Phase 1 live probe):** Official CLI/SDK behavior documented by the vendor as of the referenced release line, to be verified against pinned versions and recorded with test receipts in Phase 1.
2. **Unsupported:** Capability does not exist on that execution path.
3. **Unverified / Unavailable:** Data that the provider does not reliably expose via a stable inference API or CLI output (notably subscription remaining quota and authoritative per-call billing). Mkx must represent these as `null` and never fabricate estimates as factual quota.

### Crucial architectural distinction: CLI Agent Execution vs. API/SDK Model Invocation

The capability matrix evaluates two fundamentally different execution paths separately:

- **Path A — CLI Agent Execution:** Invoking a vendor's non-interactive agentic CLI harness (`codex exec`, `claude -p`, `gemini -p`) where the CLI owns the tool execution loop, file I/O, and internal compaction.
- **Path B — API/SDK Model Invocation:** Calling a model endpoint over HTTP/SDK (OpenAI Responses/Chat API, Anthropic Messages API, Gemini `generateContent`, Ollama/LM Studio local HTTP APIs) where **Mkx (or an external host runtime) owns the tool loop, sandboxing, state, and sub-agent delegation**.

> **Important constraint:** Calling a model over API/SDK alone does **not** prove multi-agent workflow support. API/SDK adapters provide model inference and structured tool-call declarations; orchestration, tool execution permissions, and context handoff must be implemented and tested by the host runtime.

### Path A: CLI Agent Execution

| Provider & CLI | Version / Source | Permitted Auth Modes | Non-Interactive Execution | Model & Profile Selection | Tool Calling & Permission Control | Context Limits | Usage Reporting | Rate-Limit Signals & Local Constraints |
|---|---|---|---|---|---|---|---|---|
| **OpenAI / Codex**<br>(`@openai/codex`, `codex`) | Documented (`codex` CLI; pin exact semver in Phase 1 probe).<br>Ref: [OpenAI Codex CLI docs](https://github.com/openai/codex) | **Documented:** ChatGPT subscription OAuth (`codex login`) or `OPENAI_API_KEY`.<br>**Policy note:** Respect subscription terms; never bypass plan limits. | **Documented:** `codex exec` headless mode with `--json` JSONL event stream and `--output-last-message`. | **Documented:** `-m <model>`, `-p <profile>`, and config overrides (`-c model_reasoning_effort=...`). | **Documented:** Built-in workspace/shell tools governed by `--sandbox` (`read-only`, `workspace-write`, `danger-full-access`) and `--ask-for-approval` / `--full-auto`. | **Documented:** Model-dependent; CLI manages internal compaction. Exact remaining context budget is **Unverified / Unavailable** as a stable contract. | **Documented:** Token counts emitted in JSONL turn events when present.<br>**Unverified / Unavailable:** Remaining subscription quota and live billing cost. | **Documented:** Non-zero exit / error event on 429 or limit exhaustion; structured `Retry-After` header is **Unverified / Unavailable** in CLI output. |
| **Anthropic / Claude**<br>(`@anthropic-ai/claude-code`, `claude`) | Documented (`claude` CLI; pin exact semver in Phase 1 probe).<br>Ref: [Claude Code CLI docs](https://docs.anthropic.com/en/docs/claude-code/cli-reference) | **Documented:** Claude.ai subscription OAuth, `ANTHROPIC_API_KEY`, or cloud IAM (Bedrock / Vertex via env). | **Documented:** `claude -p "<prompt>"` headless print mode with `--output-format json` or `stream-json`. | **Documented:** `--model <alias-or-id>`; reasoning/thinking controls depend on CLI version and settings (verify exact flags in Phase 1). | **Documented:** Built-in tools constrained via `--allowedTools`, `--disallowedTools`, `--permission-mode` (`default`, `plan`, `acceptEdits`), and `--max-turns`. | **Documented:** Model-dependent (e.g., 200K standard; 1M beta on eligible models/tiers); CLI auto-compacts internally. | **Documented:** `--output-format json` reports token counts and an estimated `total_cost_usd` field.<br>**Unverified / Unavailable:** Authoritative billing on subscription plans and remaining account quota. | **Documented:** Non-zero exit / error JSON on rate limits or overload; exact reset timestamps are **Unverified / Unavailable** consistently in CLI stdout. |
| **Google / Gemini**<br>(`@google/gemini-cli`, `gemini`) | Documented (`gemini` CLI; pin exact semver in Phase 1 probe).<br>Ref: [Gemini CLI docs](https://github.com/google-gemini/gemini-cli) | **Documented:** Google account OAuth (Code Assist), `GEMINI_API_KEY` (AI Studio), or Vertex AI ADC. | **Documented:** `gemini -p "<prompt>"` headless mode with `--output-format json` or `stream-json`. | **Documented:** `-m <model>`; thinking/profile flags vary by CLI version and settings file (verify in Phase 1). | **Documented:** Built-in tools with `--sandbox` and `--approval-mode` (`default`, `auto_edit`, `yolo`), plus settings-based tool restrictions. | **Documented:** Model-dependent (up to 1M tokens on supported Gemini models/tiers). | **Documented:** `--output-format json` emits `stats` with per-model token usage in supported versions.<br>**Unverified / Unavailable:** Free-tier / Code Assist remaining quota and billing cost. | **Documented:** Error exit on HTTP 429 / `RESOURCE_EXHAUSTED`.<br>**Risk to guard:** CLI may perform internal model fallback unless disabled/detected; adapter must verify `actualModel == requestedModel`. |
| **Ollama**<br>(`ollama` CLI) | Documented (`ollama` CLI; pin exact version in Phase 1).<br>Ref: [Ollama docs](https://github.com/ollama/ollama) | **Documented:** Local daemon (no auth by default on loopback). | **Unsupported as autonomous coding agent:** `ollama run` is a prompt/REPL text runner without built-in file/shell agent loop. | **Documented:** `ollama run <model>` selects local tag only. | **Unsupported** via standalone `ollama run` CLI (no native workspace tool harness). | **Documented:** Controlled by Modelfile / `num_ctx` (often defaults to 2K–4K unless raised) and bounded by VRAM/RAM. | **Documented:** `--verbose` prints human-readable eval counts/durations to stderr; no structured JSON agent receipt. | **Local constraints:** Cold model load latency, VRAM/RAM exhaustion, and CPU/GPU contention with `.NET` builds/tests. |
| **LM Studio**<br>(`lms` CLI) | Documented (`lms` CLI; pin exact version in Phase 1).<br>Ref: [LM Studio CLI docs](https://lmstudio.ai/docs/cli) | **Documented:** Local daemon (no auth by default on loopback). | **Unsupported as autonomous coding agent:** `lms` manages server/model lifecycle (`server start`, `load`, `ls`, `ps`), not agentic coding loops. | **Documented:** `lms load <model> --context-length <n>`. | **Unsupported** via standalone `lms` CLI. | **Documented:** Fixed at model load time (`--context-length`) within host VRAM/RAM. | **Unsupported** for agent task receipts via CLI alone. | **Local constraints:** Single-host VRAM/RAM limits; concurrent multi-model loading can OOM or stall local test runs. |

### Path B: API/SDK Model Invocation

| Provider & API/SDK | Version / Source | Permitted Auth Modes | Non-Interactive Execution | Model & Profile Selection | Tool Calling & Permission Control | Context Limits | Usage Reporting | Rate-Limit Signals & Local Constraints |
|---|---|---|---|---|---|---|---|---|
| **OpenAI API / SDK**<br>(Responses API `/v1/responses`, Chat Completions `/v1/chat/completions`, .NET `OpenAI` SDK) | Documented (REST v1; pin SDK semver in Phase 1).<br>Ref: [OpenAI API Reference](https://platform.openai.com/docs/api-reference) | **Documented:** `OPENAI_API_KEY` Bearer token (optional `OpenAI-Organization` / `OpenAI-Project`).<br>**Unsupported:** Consumer ChatGPT OAuth for direct API calls. | **Documented:** Native HTTP/SDK request-response & SSE streaming.<br>**Note:** Host must supply agent loop & tool runner. | **Documented:** `model`, `reasoning.effort` (reasoning models), `temperature` (unsupported on some reasoning models; must validate per capability). | **Documented:** Structured `tools` with JSON Schema (`strict: true` supported on compatible models) and `tool_choice`. Host enforces all permissions. | **Documented:** Model-dependent; must be configured/probed per model ID, never hardcoded. | **Documented:** `usage` (`input_tokens`, `input_tokens_details.cached_tokens`, `output_tokens`, `output_tokens_details.reasoning_tokens`, `total_tokens`).<br>**Unverified / Unavailable:** Live account remaining quota or real-time invoice in inference responses. | **Documented:** HTTP `429`, `retry-after`, `x-ratelimit-limit-*`, `x-ratelimit-remaining-*`, `x-ratelimit-reset-*`. |
| **Anthropic API / SDK**<br>(Messages API `/v1/messages`) | Documented (`anthropic-version: 2023-06-01`; pin SDK/HTTP spec in Phase 1).<br>Ref: [Anthropic Messages API](https://docs.anthropic.com/en/api/messages) | **Documented:** `x-api-key` (`ANTHROPIC_API_KEY`), or Bedrock/Vertex cloud IAM.<br>**Unsupported:** Consumer Claude.ai OAuth. | **Documented:** Native HTTP/SDK + SSE streaming.<br>**Note:** Host must supply agent loop & tool runner. | **Documented:** `model`, required `max_tokens`, `thinking` (`enabled` + `budget_tokens` or adaptive on newer models); `temperature` restricted when thinking is enabled. | **Documented:** Native `tools` (`input_schema`) and `tool_choice`. Host enforces all permissions. | **Documented:** Model-dependent (e.g., 200K standard; 1M requires explicit beta header & tier eligibility). | **Documented:** `usage` (`input_tokens`, `cache_creation_input_tokens`, `cache_read_input_tokens`, `output_tokens`).<br>**Unverified / Unavailable:** Live account remaining quota or billing total in inference responses. | **Documented:** HTTP `429` / `529` (overloaded), `retry-after`, `anthropic-ratelimit-requests-*`, `anthropic-ratelimit-tokens-*`. |
| **Google Gemini API / SDK**<br>(Gemini Developer API `v1beta` / Vertex AI `generateContent`) | Documented (`v1beta` / `v1`; pin .NET `Google.GenAI` or HTTP spec in Phase 1).<br>Ref: [Gemini API docs](https://ai.google.dev/api/generate-content) | **Documented:** `GEMINI_API_KEY` (AI Studio) or Google Cloud ADC/OAuth2 (Vertex AI). | **Documented:** Native HTTP/SDK (`generateContent`, `streamGenerateContent`).<br>**Note:** Host must supply agent loop & tool runner. | **Documented:** Model in resource path, `generationConfig`, `thinkingConfig` (`thinkingBudget` / `thinkingLevel` depending on model family). | **Documented:** `tools` (`functionDeclarations`) and `toolConfig` (`functionCallingConfig`). Host enforces all permissions. | **Documented:** Queryable per model via `GET /v1beta/models/{model}` (`inputTokenLimit`, `outputTokenLimit`). | **Documented:** `usageMetadata` (`promptTokenCount`, `cachedContentTokenCount`, `candidatesTokenCount`, `thoughtsTokenCount`, `totalTokenCount`).<br>**Unverified / Unavailable:** Live remaining quota or billing total in inference responses. | **Documented:** HTTP `429` (`RESOURCE_EXHAUSTED`), `503`; `Retry-After` may be absent or nested in error `RetryInfo`. |
| **Ollama Local HTTP API**<br>(`/api/chat`, `/v1/chat/completions`) | Documented (local REST API; pin server version in Phase 1).<br>Ref: [Ollama API docs](https://github.com/ollama/ollama/blob/main/docs/api.md) | **Documented:** None on localhost (`127.0.0.1:11434`). Optional proxy bearer token.<br>**Policy rule:** Non-loopback URLs must be rejected unless explicitly authorized in user egress policy. | **Documented:** Native local HTTP/streaming.<br>**Note:** Host must supply agent loop & tool runner. | **Documented:** Local model tag from `/api/tags`, `options` (`num_ctx`, `temperature`, `top_p`), `think` on supported models. | **Documented (model-dependent):** Supported only for models/templates with tool-calling support; unreliable on non-tool-tuned GGUFs. Capability registry must declare `supportsToolCalling` explicitly per model. | **Documented:** Controlled by `options.num_ctx` and bounded by local VRAM/RAM; default `num_ctx` is frequently far smaller than theoretical max context. | **Documented:** `prompt_eval_count`, `eval_count`, `total_duration`, `load_duration` (or `usage` on `/v1/chat/completions`). Dollar cost is `null` (local compute). | **Local constraints:** No cloud 429s, but bounded by `OLLAMA_NUM_PARALLEL`, `OLLAMA_MAX_LOADED_MODELS`, cold load latency, and host VRAM/RAM contention with builds/tests. |
| **LM Studio Local HTTP API**<br>(`/v1/chat/completions`, `/api/v0/models`) | Documented (local OpenAI-compatible server + REST API v0; pin version in Phase 1).<br>Ref: [LM Studio Developer docs](https://lmstudio.ai/docs/developer) | **Documented:** None on localhost (`127.0.0.1:1234`), optional local API token.<br>**Policy rule:** Loopback-only unless explicitly authorized in user egress policy. | **Documented:** Native local HTTP/streaming.<br>**Note:** Host must supply agent loop & tool runner. | **Documented:** Loaded model ID from `/v1/models` or `/api/v0/models`; context configured at load time. | **Documented (model-dependent):** OpenAI-compatible `tools`; reliability depends on loaded GGUF/MLX weights and Jinja chat template. | **Documented:** Bounded by loaded context length; queryable via `/api/v0/models` (`loaded_context_length`, `max_context_length`). | **Documented:** `usage` (`prompt_tokens`, `completion_tokens`, `total_tokens`) plus `stats` (`tokens_per_second`, `time_to_first_token`). Dollar cost is `null`. | **Local constraints:** Hardware memory ceiling and queue latency under concurrent multi-agent fan-out; recommend default `maxConcurrentAgents = 1` for local providers. |

---

## 3. Role model and execution profiles

Routing assigns an independent `(provider, model, executionPath, executionProfile)` tuple to the **Orchestrator** and each specialized **Sub-agent** role. No role is tied to a specific vendor or hardcoded model ID.

| Role | Primary Responsibility | Tool Permission Ceiling | Context Handoff Boundary | Execution Profile Characteristics |
|---|---|---|---|---|
| **Orchestrator** | Task decomposition, role dispatch, budget/depth enforcement, final synthesis | Read-only repo inspection + bounded delegation to sub-agents (no direct uncontrolled shell writes when delegating) | Receives user task + compact `mkx context` packets; emits minimal per-role briefs | High reasoning / planning capability; structured output or tool calling required |
| **Explorer** | Fast codebase discovery, symbol/path location, dependency tracing | **Read-only** (`rg`, file reads, `mkx context --json`); zero write or shell mutation tools | Receives target query + narrow file hints; returns bounded anchor list (not full file dumps) | Low latency, lower cost tier; large context helpful but optional if `mkx context` caps input |
| **Backend** | C# domain, storage/EF, services, API controllers, contracts, policies | Scoped workspace write (`src/Core`, `src/Sdk`, `src/Server`, `src/Shared`) + targeted `dotnet build` / `mkx guard` | Receives spec + exact anchor files + policy constraints; no unrelated UI/docs transcripts | Strong code-generation and tool-calling reliability; medium-to-high reasoning |
| **Frontend** | Blazor WASM pages, Razor components, CSS/RTL, JS interop helpers | Scoped workspace write (`src/Client`, `wwwroot`) + targeted `node --test` / browser smoke | Receives UI contract + target Razor/JS anchors + `UI_PATTERNS.md` references | Strong Razor/HTML/JS/CSS accuracy; medium reasoning |
| **Tester** | Unit, integration, and browser test authoring; verification execution | Scoped write to `Tests/` + execution of `mkx verify --plan|--smart|--full` and targeted test runners | Receives changed-file summary + failing receipts/logs (never full repo history) | Deterministic, low temperature; reliable command/tool execution |
| **Reviewer** | Architecture, security, policy, and regression review of diffs | **Read-only** (`git diff`, file reads, `mkx guard --json`); zero write permissions | Receives unified diff + `mkx guard` output + acceptance criteria | High reasoning / critical analysis; structured findings output |
| **Documentation** | Updating `docs/ai/`, READMEs, RFCs, and changelogs | Scoped write to Markdown/docs paths only; no code or build-script writes | Receives verified behavior summary + exact file/symbol references | Concise, accurate prose; lower reasoning/cost tier acceptable |

Each **Execution Profile** parameterizes:
- `executionPath`: `"cli-agent"` or `"api-sdk"`
- `reasoningEffort`: `"none" | "low" | "medium" | "high"` (validated against target model capability; rejected if unsupported)
- `temperature`: optional decimal (omitted/validated when incompatible with reasoning mode)
- `maxTurns` / `maxOutputTokens`: bounded per role
- `timeoutSeconds`: hard wall-clock limit per invocation
- `toolPermissionTier`: `"none" | "read-only" | "docs-write" | "scoped-workspace-write"`

---

## 4. Declarative configuration hierarchy and policy separation

### Core security principle: separate egress policy from model selection

Configuration is split into two strictly separated domains:

1. **Data Transfer & Egress Policy (User-owned security ceiling):**
   - Controls *whether* routing is enabled (`enabled`, default `false`).
   - Defines `allowedProviders` (explicit allowlist of provider IDs that may receive repository data).
   - Defines `allowNonLoopbackLocalEndpoints` (default `false`).
   - Defines `allowCrossProviderFallback` (default `false`).
   - Defines hard ceilings: `maxConcurrentAgents`, `maxDelegationDepth`, `maxTotalTokensPerRun`, `maxEstimatedCostUsdPerRun`.
   - Defines allowed authentication modes per provider (e.g., `api-key`, `cli-session`, `none-loopback`).
2. **Routing & Role Selection (Model/profile preferences):**
   - Maps logical profile names and roles (`orchestrator`, `explorer`, `backend`, `frontend`, `tester`, `reviewer`, `documentation`) to provider/model/profile tuples.
   - Configures routing mode (`disabled`, `manual`, `policy`), policy rules, and explicit fallback chains.

### Three-layer precedence and invariant rules

| Layer | Location | What It Can Set | What It **Cannot** Do |
|---|---|---|---|
| **1. User policy & defaults** | User config dir (e.g. `~/.config/mkx/routing.json` or `%APPDATA%\mkx\routing.json`) | Establishes the **immutable security ceiling** (`policy`) and personal default role/profile mappings. | Never committed to any repository; never stores plaintext API keys (references env vars / OS secret store / official CLI auth only). |
| **2. Project / repository settings** | Optional `.mkx/routing.json` in a trusted checkout (never inside `template-content/`) | Recommends role profiles, routing rules, and **tighter** limits (lower concurrency, depth, or budget; narrower provider subset). | **Cannot** enable routing if user disabled it; **cannot** add a provider outside user `allowedProviders`; **cannot** enable `allowCrossProviderFallback` when user set `false`; **cannot** raise user ceilings; **cannot** define shell commands or arbitrary binary paths. |
| **3. Per-run overrides** | CLI flags or per-invocation env overrides (e.g. `--role-override backend=local-coder`, `--minimal`, `--routing-off`) | Overrides role->profile assignment, selects Minimal Execution mode, or tightens limits for a single run. | **Cannot** widen user `allowedProviders`, enable forbidden cross-provider fallback, or exceed user policy ceilings. |

### Conceptual configuration shape (non-normative)

> **Schema deferral:** Per maintainer guidance on `#8`, an executable JSON Schema file is intentionally deferred until Phase 1 tests at least two independent provider adapters. The snippet below is a **non-normative conceptual illustration** showing the separation of user egress policy from role selection without hardcoded model names:

```json
{
  "version": 1,
  "policy": {
    "enabled": false,
    "allowedProviders": ["local-ollama", "openai-api"],
    "allowNonLoopbackLocalEndpoints": false,
    "allowCrossProviderFallback": false,
    "maxConcurrentAgents": 2,
    "maxDelegationDepth": 1,
    "maxTotalTokensPerRun": 250000,
    "maxEstimatedCostUsdPerRun": null
  },
  "providers": {
    "local-ollama": {
      "adapter": "ollama-http",
      "executionPath": "api-sdk",
      "endpoint": "http://127.0.0.1:11434",
      "auth": { "mode": "none-loopback" }
    },
    "openai-api": {
      "adapter": "openai-responses",
      "executionPath": "api-sdk",
      "auth": { "mode": "env-api-key", "envVar": "OPENAI_API_KEY" }
    }
  },
  "profiles": {
    "fast-local-reader": {
      "provider": "local-ollama",
      "model": "${MKX_LOCAL_READER_MODEL}",
      "toolPermissionTier": "read-only",
      "reasoningEffort": "none",
      "timeoutSeconds": 60
    },
    "high-reasoning-coder": {
      "provider": "openai-api",
      "model": "${MKX_CODER_MODEL}",
      "toolPermissionTier": "scoped-workspace-write",
      "reasoningEffort": "medium",
      "timeoutSeconds": 180
    }
  },
  "routing": {
    "mode": "manual",
    "roles": {
      "orchestrator": { "profile": "high-reasoning-coder", "fallbacks": [] },
      "explorer": { "profile": "fast-local-reader", "fallbacks": [] },
      "backend": { "profile": "high-reasoning-coder", "fallbacks": [] },
      "frontend": { "profile": "high-reasoning-coder", "fallbacks": [] },
      "tester": { "profile": "fast-local-reader", "fallbacks": [] },
      "reviewer": { "profile": "high-reasoning-coder", "fallbacks": [] },
      "documentation": { "profile": "fast-local-reader", "fallbacks": [] }
    }
  }
}
```

---

## 5. Routing modes and fail-closed validation

### Modes

1. **`disabled` (default):** Routing is completely inactive. Existing `mkx` commands run with zero network calls and zero provider probing.
2. **`manual`:** Deterministic lookup from `role -> profile` (with optional per-run override). No heuristic model switching.
3. **`policy`:** Deterministic rule evaluation selecting an eligible profile from the user's configured catalog based on explicit criteria:
   - **Task type:** `explore`, `backend`, `frontend`, `test`, `review`, `docs`, `scaffold-review`
   - **Complexity tier:** `low`, `medium`, `high`
   - **Required capabilities:** `requiresToolCalling`, `requiresStructuredOutput`, `requiredExecutionPath` (`cli-agent` vs `api-sdk`)
   - **Context window requirement:** estimated input tokens/bytes must fit within the adapter's verified `inputTokenLimit` or configured local `num_ctx` with safety margin
   - **Cost tier:** relative tier (`local-zero`, `low`, `medium`, `high`) or optional user-supplied local rate card (never fabricated live billing)
   - **Latency class:** `interactive-fast` vs `deep-reasoning`
   - **Verified quota / rate-limit state:** only evaluated when real API rate-limit headers (`x-ratelimit-remaining-*`, `anthropic-ratelimit-*`) or an active local cooldown circuit breaker exist; opaque subscription quotas are treated as `unknown`, never guessed.

### Fail-closed validation (no hidden fallback)

Before dispatching any request, the router validates the resolved `(provider, model, executionPath, executionProfile)` against the provider's capability descriptor and the effective user policy:

| Validation Failure | Diagnostic Code | Required Behavior |
|---|---|---|
| Provider not in user `allowedProviders` | `policy-provider-denied` | Abort before any network/process call; exit code `2` (blocked). |
| Repo config or run override attempts to widen egress/ceilings | `policy-escalation-blocked` | Reject configuration load; emit exact offending key; zero requests sent. |
| Model ID unknown or not installed locally (e.g., missing Ollama tag) | `model-unavailable` | Fail closed unless an **explicit** fallback rule matches and is policy-approved. |
| Profile requests unsupported capability (e.g., `toolCalling` on non-tool model, `reasoningEffort` on non-reasoning model, `cli-agent` on `ollama`) | `capability-unsupported` | Fail closed immediately; **never silently drop tool calling, reasoning, or switch models**. |
| Prompt + context exceeds verified context window | `context-limit-exceeded` | Fail closed with measured input size and limit; require smaller context packet (`mkx context --max-bytes`) or explicit larger-context profile. |
| CLI agent silently switched models (`actualModel != requestedModel`) | `unexpected-model-substitution` | Mark run failed/tainted in telemetry; surface explicit warning/error so no hidden fallback goes unnoticed. |

---

## 6. Explicit fallback rules and cross-provider data boundary

Fallback is never implicit. A fallback transition may occur **only** on explicitly configured trigger conditions:
- Transient transport failure or HTTP `5xx` / `529` after bounded backoff
- Provider process/endpoint unavailable (e.g., local Ollama daemon stopped)
- Verified rate-limit exhaustion (HTTP `429` / `RESOURCE_EXHAUSTED`)
- Per-invocation timeout exceeded

### Two-tier fallback authorization

1. **Same-provider fallback:** Permitted only when explicitly listed in the role's `fallbacks` array and targeting the same `provider` ID. Every attempt and trigger reason is logged.
2. **Cross-provider fallback:**
   - **Disabled by default** (`policy.allowCrossProviderFallback = false`).
   - Can only be enabled in **user-level policy**, never by repository config or per-run flags alone.
   - Even when enabled in user policy, the target provider must also appear in `policy.allowedProviders` and in the role's explicit fallback list.
   - **Zero-egress invariant:** When cross-provider fallback is disabled or denied, the router must short-circuit **before** serializing prompts or opening any connection/process to the secondary provider. Phase 3/4 tests must verify **zero outbound requests** to any non-approved provider using spy/mock adapters.

---

## 7. Concurrency, delegation depth, budgets, and Minimal Execution mode

To prevent runaway multi-agent fan-out, local VRAM exhaustion, and unexpected spend:

- **Concurrency (`maxConcurrentAgents`):** Caps simultaneous active agent executions. Default recommendation: `1` when any local runtime (Ollama / LM Studio) is active to avoid VRAM OOM and build/test contention; user-configurable ceiling (e.g., `2–4`) for cloud APIs.
- **Delegation depth (`maxDelegationDepth`):** Default `1` (`Orchestrator -> Sub-agent`). Sub-agents cannot recursively spawn further sub-agents unless explicitly authorized within the user ceiling.
- **Token and spending budgets:**
  - `maxTotalTokensPerRun`: Hard cap across orchestrator + all sub-agents + retries when usage is measured.
  - `maxEstimatedCostUsdPerRun`: Optional cap computed *only* when the user supplies a local rate card or CLI provides an explicit cost field; clearly labeled as an estimate, never authoritative billing.
  - Reaching a budget stops new dispatches cleanly and returns partial receipts with status `budget-exceeded`.
- **Minimal Execution mode (`--minimal` / single-agent):** Collapses execution to a single agent profile (`maxConcurrentAgents = 1`, `maxDelegationDepth = 0`, no sub-agent spawning). Ideal for small tasks, constrained local hardware, or single-provider workflows.

---

## 8. Security, credential hygiene, and minimal context transfer

- **Credential hygiene:**
  - Secrets are read exclusively from environment variables, OS secret stores, or official provider CLI auth sessions.
  - Plaintext keys/tokens are rejected if found in repository config files.
  - Secrets are never passed as command-line arguments (preventing exposure in process lists) and are scrubbed from stdout, stderr, error messages, and telemetry logs.
- **Least-privilege tool permissions:**
  - Each role is constrained to its `toolPermissionTier` ceiling (`Explorer` and `Reviewer` are strictly read-only; `Documentation` is docs-only; `Backend`/`Frontend`/`Tester` are scoped to workspace paths).
  - For CLI agent adapters, permissions must be mapped to native CLI sandbox/allowlist flags; if a CLI cannot enforce the requested restriction, validation fails closed.
- **Minimal context transfer:**
  - The Orchestrator passes only task-scoped briefs and bounded `mkx context` location packets to sub-agents — never full conversation histories, unrelated repository files, or environment variables.
- **Untrusted checkout safety:**
  - Consistent with `tools/README.md`, repository-level config contains declarative profile names and bounds only — never executable paths, shell hooks, or arbitrary command strings.

---

## 9. Telemetry and observability contract

Following `tools/agent-benchmark.md`, each routing decision and execution emits a structured JSONL record (opt-in local log file or `--json` summary) with strict nullability and redaction:

| Field | Type | Notes |
|---|---|---|
| `runId`, `stepId`, `timestampUtc` | `string` | Correlates orchestrator and sub-agent calls within one run. |
| `role` | `string` | `orchestrator`, `explorer`, `backend`, `frontend`, `tester`, `reviewer`, `documentation`, or `minimal`. |
| `executionPath` | `string` | `cli-agent` or `api-sdk`. |
| `requestedProvider`, `requestedModel` | `string` | Configured target before execution. |
| `actualProvider`, `actualModel` | `string?` | Observed provider/model from response/CLI receipt (`null` if failed before dispatch). |
| `selectionMode`, `selectionReason` | `string` | `manual` or `policy`, plus exact matched rule or override source. |
| `fallbackOccurred` | `bool` | `true` only when a fallback adapter/model was actually attempted. |
| `fallbackChainAttempted`, `fallbackReason` | `string[]`, `string?` | Ordered attempted targets and trigger code (e.g., `http-429`, `timeout`, `policy-denied`). |
| `usage.measured` | `bool` | `false` when the runtime returned no token counts. |
| `usage.inputTokens`, `cachedInputTokens`, `outputTokens`, `reasoningTokens`, `totalTokens` | `int?` | `null` when unavailable — **never `0` as a placeholder**. |
| `usage.estimatedCostUsd`, `usage.costBasis` | `decimal?`, `string` | `costBasis` is `"unavailable"`, `"user-rate-card"`, or `"cli-estimate"`. Never claimed as invoice truth. |
| `latencyMs` | `long?` | Measured wall-clock duration of the provider call. |
| `status`, `errorCode` | `string`, `string?` | `succeeded`, `failed`, `blocked`, `budget-exceeded`, `cancelled`. |

**Redaction invariant:** Auth headers, API keys, OAuth tokens, raw prompt bodies, and file contents are excluded from telemetry records by construction.

---

## 10. Optional integration boundaries with `Mkx.Tools`

Routing is an optional coordinator **above** existing `Mkx.Tools` commands; none of the existing commands depend on routing or on any LLM:

| Existing Module | Current Behavior (`52fd9f3`) | Optional Routing Integration | Independence Guarantee |
|---|---|---|---|
| `mkx context` (`Context.cs`) | Deterministic, bounded JSON locator (`--feature`, `--changed`, `--max-bytes`, optional `--provider-index`). | Supplies compact, byte-capped location packets to `Orchestrator` and `Explorer` to enforce minimal context transfer. | `mkx context` never calls a model or reads routing config. |
| `mkx scaffold` (`Scaffold.cs`) | Deterministic feature preview (`planId`) and guarded `--apply --expect-plan`. | `Backend` / `Frontend` roles may invoke preview/apply and focus model effort only on custom business logic/UX. | `mkx scaffold` remains 100% deterministic and offline. |
| `mkx verify` (`Verify.cs`) | Scoped `--plan`, `--smart`, `--full` .NET/Node verification with TRX/TAP receipts and separate temp logs. | `Tester` consumes structured JSON receipts and exit codes (`0`, `1`, `2`) without dumping raw build logs into model context. | `mkx verify` remains completely standalone and model-free. |
| `mkx guard` (`Guard.cs`) | Layer dependency and route/policy/DI convention checks. | `Reviewer` consumes `mkx guard --json` diagnostics alongside `git diff`. | `mkx guard` remains deterministic and offline. |

---

## 11. Phased implementation roadmap and exit criteria

### Phase 1: Contracts, capability registry, live probes, and manual routing (2+ providers)

- **Entry criteria:** Maintainer approval of this RFC on `#8`.
- **Deliverables:**
  - Core C# abstractions (`IModelProviderAdapter`, capability descriptor model, policy/config evaluator, fail-closed validator) in an opt-in routing module under `tools/`.
  - Live capability probe receipts against **at least two independent providers** (e.g., one cloud API/SDK adapter and one local Ollama/LM Studio HTTP adapter, plus pinned CLI probe notes for any tested CLI agent), updating the capability matrix with observed versions and verified behavior.
  - Manual routing (`role -> profile`) with per-run overrides and fail-closed validation.
  - **Executable JSON Schema** for routing configuration, published *after* validating the contract against the two independent adapters.
- **Exit criteria:**
  - Automated mock + opt-in live tests demonstrate manual routing across two independent providers without changing routing code.
  - Unsupported model, unsupported capability, or disallowed provider fails closed with zero hidden fallback.
  - Existing `mkx doctor|verify|guard|context|scaffold` tests and `template-content/` remain unchanged and green.

### Phase 2: Role-based routing and Orchestrator/Sub-agent adapter wiring

- **Entry criteria:** Phase 1 contracts, 2+ adapters, and executable schema merged and verified.
- **Deliverables:**
  - Role definitions and execution profiles for `Orchestrator`, `Explorer`, `Backend`, `Frontend`, `Tester`, `Reviewer`, and `Documentation`.
  - Clear adapter implementations distinguishing `cli-agent` vs `api-sdk` execution paths, enforcing `toolPermissionTier` ceilings and minimal context handoff via `mkx context`.
  - Minimal Execution mode (`--minimal` single-agent workflow).
- **Exit criteria:**
  - End-to-end test workflow runs `Orchestrator` and at least one Sub-agent on two different providers without changing routing code.
  - Per-role model/profile selection and per-run override verified in tests.
  - Documented CLI/SDK limitations verified against pinned versions and recorded in `tools/`.

### Phase 3: Policy-based routing, explicit fallback, budgets, concurrency, and telemetry

- **Entry criteria:** Phase 2 role-based orchestration verified across two providers.
- **Deliverables:**
  - Deterministic policy-based router (task type, complexity, tool calling, context window, cost tier, latency, verified rate-limit/cooldown state).
  - Explicit same-provider and user-opt-in cross-provider fallback engine.
  - Concurrency limiter (`maxConcurrentAgents`), delegation depth guard (`maxDelegationDepth`), and token/estimated-budget enforcement.
  - Structured, redacted JSONL telemetry writer with `null` for unavailable metrics.
- **Exit criteria:**
  - Mock and integration tests prove:
    1. Cross-provider fallback is **OFF by default**; when denied by user policy, **zero requests** are sent to the secondary provider.
    2. Repository settings and per-run overrides **cannot** widen user egress policy or ceilings.
    3. Concurrency, delegation depth, and budget limits stop execution deterministically.
    4. Secrets never appear in stdout, stderr, or telemetry logs.
    5. Unavailable usage/quota/cost fields emit `null`, never `0` or fabricated quota claims.

### Phase 4: Integration tests, CLI docs, multi-provider samples, and adapter authoring guide

- **Entry criteria:** Phase 3 policy, fallback, budget, and telemetry gates passing.
- **Deliverables:**
  - Comprehensive integration test suite (mock adapters in CI + opt-in live test harness).
  - Provider-agnostic sample configurations (using disposable/synthetic test projects — never live GoldEx production data).
  - CLI documentation in `tools/README.md` / `tools/NUGET.md` and an adapter authoring guide for new providers.
  - Complete opt-out verification gate.
- **Exit criteria:**
  - Disabling routing (`policy.enabled = false` or omitting routing config) leaves `mkx doctor|verify|guard|context|scaffold` and downstream GoldEx/Mini build, test, and publish flows completely unaffected.
  - All repository CI gates (`verify.yml`, `verify-tools.yml`) pass without adding any runtime dependency to `template-content/`.
  - All acceptance criteria in GitHub issue `#8` are verified and checked off.

---

## 12. Out of scope

- Writing C# runtime routing code, provider adapters, or new CLI commands during this analysis phase.
- Publishing an executable JSON Schema before validating at least two independent adapters in Phase 1.
- Requiring any paid provider service or bypassing provider subscription terms/limits.
- Modifying `template-content/` defaults or injecting model routing into generated Blazor applications.
- Modifying GoldEx or Mini, or introducing any Mkx dependency in those repositories.
- Claiming exact remaining quota or authoritative billing calculations where a provider exposes no reliable API.
