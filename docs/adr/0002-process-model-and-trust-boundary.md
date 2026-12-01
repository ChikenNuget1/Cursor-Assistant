# ADR 0002: Trusted broker, untrusted agent, OS-protected components

- Status: Accepted
- Date: 2026-12-02

## Context

The AI must never be able to change its own permissions, configuration, mode, code, or emergency
stop, and this must be enforced architecturally rather than by prompt. At the same time the
assistant must be able to operate the computer, which at the limit means anything the user can do
through the GUI.

## Decision

1. **Broker process** (`CursorAssistant.exe`, medium integrity, never elevated) owns all authority:
   modes, policy, permission checks, executors, confirmations, emergency stop, audit, credentials,
   model gateway, and every window.
2. **Agent process** (Phase 2) runs reasoning only. It reaches the broker through a named pipe with
   three verbs: request a tool, say something, set its visual state. It runs under a restricted
   token and can be killed by the emergency stop.
3. **Protected components** (binaries, `policy.json`) live in admin-only locations. A policy file
   that the current user can write is refused.
4. **Single entry point:** every action is an `ActionRequest` to `ActionGateway`, which is sealed
   after startup. Executors receive only gateway-constructed `ValidatedAction`s with canonical
   arguments.
5. **Capability absence over refusal:** authority-changing operations have no tool, no pipe verb,
   and no API reachable from agent code.

## Consequences

- Even total control of the GUI by the agent cannot change policy or binaries without UAC, which
  synthetic input cannot reach.
- Development builds are weaker (source is user-writable); this is documented and visible in the UI.
- Cross-process plumbing (pipe protocol, process launch with restricted token) is needed in Phase 2.
- Phase 1 has no agent process yet, so the gateway is exercised by tests and a debug-only menu.
