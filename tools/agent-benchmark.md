# Measure agent cost without confusing it with tool output

## Local CLI comparison (no model calls)

Before editing, keep a Release build of the tool and its sibling runtime files in a disposable directory. Build the candidate to another one. Do not overwrite the baseline or compare different checkouts:

```powershell
./scripts/benchmark-tools.ps1 -AdaptiveOnly -Samples 5 `
  -BaselineToolDll "$baseline/Mkx.Tools.dll" -ToolDll "$candidate/Mkx.Tools.dll" `
  -OutputFile "$env:TEMP/mkx-adaptive.json"
```

The script alternates old/new order and records each attempt, wall time, exact JSON bytes before shell or MCP wrapping, result verification and failures. Native feature context must still surface client, domain, application, server and shared anchors. The stale/malformed optional-provider case counts fallback as successful only if useful native anchors remain visible. These are warm file-cache CLI measurements, not agent tasks. `modelUsage.measured` is false and token fields are null, not zero; cheaper output does not establish token savings. The non-adaptive benchmark compares the full Release policy with actual scoped test runs.

## Controlled agent comparison (opt in)

Use a model runtime with usage reporting that is already authorized for this repository. Do not send private source to a new provider to fill in the numbers. Run the same prompt and starting checkout in isolated worktrees, with the same model, reasoning setting, tool/channel and permissions. Compare (1) the normal manual/native workflow with (2) the adaptive workflow, without forcing Mkx in tasks where a direct read wins. For this follow-up alone, optionally compare the frozen original Mkx CLI with the candidate. Keep fresh-session/cold cache runs separate from deliberately warmed ones. Repeat and alternate order rather than measuring only each variant's best attempt.

Use identical acceptance criteria: a known docs edit, a mapped JS or Razor fix, a shared authorization change, a conventional CRUD addition, a bespoke feature where bulk scaffolding is inappropriate, and a stale optional graph packet. Judge correctness using the resulting diff and independent expected tests. Include unsuccessful attempts, follow-up repairs and any avoidable package/build/test duplication.

Record one JSONL entry per complete attempt. The following is a shape example, not measured data:

```json
{
  "scenario": "mapped-razor",
  "variant": "adaptive",
  "trial": 1,
  "sourceRevision": null,
  "modelId": null,
  "reasoningSetting": null,
  "cacheCondition": "cold",
  "usage": {
    "inputTokens": null,
    "cachedInputTokens": null,
    "outputTokens": null,
    "totalTokens": null
  },
  "wallSeconds": null,
  "toolCalls": null,
  "modelVisibleToolBytes": null,
  "builds": null,
  "testsExecuted": null,
  "accepted": null,
  "retries": null,
  "failureReason": null
}
```

Sum usage across all model calls that contribute to the attempt, including retries and delegation when visible. Cached input is normally a subset of input; report it separately using the runtime's own definition, not in addition to total. Keep unavailable fields null and do not infer model tokens from bytes, screenshots, or an account-limit percentage. Retain useful timings and failure evidence without logging secrets or full source dumps. Compare median and range for time/tokens, the share of accepted attempts, and cost to a correct result; a faster tool that misses regressions is not an improvement.
