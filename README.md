# Cursor Assistant

A Windows desktop companion: a small animated character that lives on your desktop, listens and talks,
understands what is on screen, and can operate the computer for you, within limits you set and it
cannot change.

> **Status: Phase 1 of 8.** The desktop companion, assistant cursor, multi-monitor handling,
> window awareness, emergency stop, and the complete permission/security layer are built and tested.
> Voice and the AI model arrive in Phase 2. See [docs/ROADMAP.md](docs/ROADMAP.md).

## What works today

- **Companion orb** that floats above your windows, never steals focus, can be dragged to any monitor,
  and remembers where you left it. Eight animated states (idle, listening, thinking, speaking,
  browsing, acting, waiting for approval, error) plus badges for microphone, screen observation,
  emergency stop, and elevated modes.
- **Assistant cursor**: its own violet pointer with an "AI" tag that glides to whatever it is
  working on. Your mouse pointer is never moved.
- **Window awareness** through an out-of-context WinEvent hook (no injection into other processes).
  The companion dims when a fullscreen app is in front on its monitor.
- **Operating modes** (Companion, Co-pilot, Operator) that only you can change, from the companion's
  menu or the tray icon.
- **Emergency stop** on `Ctrl+Alt+Backspace` (configurable only through the protected policy), in the
  companion menu, and in the tray. Any unexpected error also engages it.
- **Permission controller**: every action goes through one sealed gateway that checks the tool,
  arguments, paths, URLs, applications, mode, and risk; asks you when needed; and records the decision
  in a hash-chained audit log. The assistant has no way to change its own policy, mode, tools, or
  files. See [docs/SECURITY.md](docs/SECURITY.md).

## Requirements

- Windows 10 or 11
- [.NET 10 SDK](https://dotnet.microsoft.com/download) (pinned by `global.json`)

## Build, test, run

```powershell
dotnet build CursorAssistant.slnx
```

```powershell
dotnet test CursorAssistant.slnx
```

```powershell
dotnet run --project src/CursorAssistant.App
```

```powershell
dotnet run --project src/CursorAssistant.App -- --demo
```

`--demo` plays a showcase: every visual state, a cursor tour across your monitors, and a preview of
an approval request.

## Using it

- **Right-click the orb** for the menu: mode, screen awareness, assistant cursor, a *Test the
  permission controller* submenu, previews, emergency stop, audit-log verification, hide, and quit.
- **Drag** the orb anywhere; **left-click** it for its current status.
- **Tray icon**: left-click to show the companion; right-click for mode, privacy, stop/resume, quit.
- The *Test the permission controller* submenu sends real requests through the gateway, exactly as the
  AI will: some succeed, some need Co-pilot mode, *Launch Notepad* asks for your approval, and attempts
  to rewrite the assistant's own policy, read SSH keys, open `file://` links, or start PowerShell are
  always refused.

Data lives in `%LOCALAPPDATA%\CursorAssistant` (preferences, `logs\app.log`, `audit\audit.jsonl`).
An optional administrator-protected policy goes in `%ProgramData%\CursorAssistant\policy.json`; start
from [docs/policy.sample.json](docs/policy.sample.json).

## Layout

```
src/CursorAssistant.Core       Shared contracts: modes, states, tools, actions, geometry, hotkeys
src/CursorAssistant.Security   Policy, guards, permission controller, gateway, audit log, e-stop
src/CursorAssistant.App        WPF broker: companion, bubble, cursor, tray, confirmation, executors
tests/CursorAssistant.Tests    Unit tests (security boundary and placement logic)
docs/                          Architecture, security model, roadmap, ADRs, policy sample
```

## Documentation

- [Architecture](docs/ARCHITECTURE.md): stack evaluation, process model, components, hard problems
- [Security model](docs/SECURITY.md): the self-preservation boundary and how it is enforced
- [Roadmap](docs/ROADMAP.md): phases, milestones, and the MVP definition
- [Decision records](docs/adr)

## Contributing

Work happens on feature branches merged into `main` through pull requests; nothing is pushed to `main`
directly. Builds treat warnings as errors.
