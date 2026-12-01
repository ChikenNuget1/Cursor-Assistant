# ADR 0001: C# / .NET 10 with WPF as the application stack

- Status: Accepted
- Date: 2026-12-02

## Context

The application needs transparent click-through overlays across monitors with different DPI, a
cursor overlay, deep Windows integration (UI Automation, WinEvent hooks, Raw Input, global hotkeys,
Windows.Graphics.Capture, Credential Manager, file ACLs, process integrity levels), low overhead while
games run, and a security boundary enforced outside the AI model. It is Windows-first.

## Decision

Use C# on .NET 10 for every process, with WPF for the desktop shell. Add WebView2 only for browser
surfaces (research panel). Use P/Invoke (`LibraryImport`) for Win32, COM interop for UI Automation,
and CsWinRT for WinRT APIs when needed.

## Consequences

- One language and toolchain for UI, security, agent, and tests.
- WPF layered windows give per-pixel transparency and click-through without custom compositors.
- No browser engine is loaded unless a browser surface is open, keeping idle cost low during games.
- WinForms is referenced only for the notification-area icon.
- Cross-platform support is not a goal. If it becomes one, `Core` and `Security` contracts are
  portable, but the shell would need rewriting.

## Alternatives considered

- **Electron:** heavy per-window cost, native add-ons needed for most requirements.
- **Tauri:** viable, but transparent windows have Windows quirks and it adds Rust (not installed).
- **WinUI 3:** no simple transparent overlay window; packaging friction.
- **Python:** weak packaging, integrity, and signing story for a component that must be protected.
