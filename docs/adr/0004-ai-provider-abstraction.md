# ADR 0004: Provider-neutral model interface with a locally hosted tool loop

- Status: Accepted (implementation in Phase 2)
- Date: 2026-12-02

## Context

The application must not be tightly coupled to one AI provider, and every tool call must pass the
local permission controller before anything happens on the user's machine.

## Decision

- Define `IChatModel` (streamed messages, tool definitions, tool calls, cancellation) in the agent
  layer. Provider implementations are adapters.
- The first adapter uses the official Anthropic C# SDK and the Messages API, with a manual tool loop
  run by the local orchestrator. Default model: `claude-opus-5-5`.
- Hosted agent services that execute tools in a remote sandbox are not used for computer actions,
  because the tools must run locally behind the permission controller.
- Provider, model, effort, and keys are trusted settings held by the broker's model gateway. The
  agent asks the broker to run completions and never sees credentials.

## Consequences

- Swapping or adding a provider touches one adapter.
- The orchestrator owns retries, cancellation, and context management.

## Implementation (Phase 2)

- The user chose both DeepSeek and Anthropic Claude, switchable in the settings window.
- DeepSeek uses a hand-written streaming Chat Completions client (also suitable for other
  OpenAI-compatible endpoints) so `reasoning_content` can be passed back in tool loops as DeepSeek
  requires. Thinking defaults to off (`reasoning_effort: none`) for fast spoken replies.
- Claude uses the official Anthropic C# SDK on the beta Messages endpoint with adaptive thinking,
  effort `low` by default (configurable), top-level prompt caching, eager tool-input streaming, and
  server-side refusal fallbacks (`fallbacks: "default"`).
- Assistant messages carry a provider-native payload that is replayed unchanged to the same provider
  and model, so signed thinking blocks and reasoning content survive; histories are append-only.
