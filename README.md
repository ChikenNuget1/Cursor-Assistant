# Cursor Assistant

A Windows desktop companion: a small animated character that lives on your desktop, listens and talks,
understands what is on screen, and can operate the computer for you, within limits you set and it
cannot change.

> **Status: Phase 5 of 8.** Phase 1 delivered the desktop companion, assistant cursor, window
> awareness, emergency stop, and the permission/security layer. Phase 2 added conversation: push-to-talk
> voice with local speech recognition, spoken replies, typed questions, and DeepSeek or Anthropic
> Claude in a sandboxed agent process. Phase 3 added screen awareness. Phase 4 lets the assistant
> open and operate apps: press buttons, type, scroll, and arrange windows, asking you first. Phase 5
> adds web research, with graded sources shown on your other monitor without leaving your game.
> See [docs/ROADMAP.md](docs/ROADMAP.md).

## Getting started

1. Run the app (see below). The orb appears in the bottom-right corner.
2. Right-click the orb, choose **Settings...**, pick **DeepSeek** or **Anthropic Claude**, and save
   your API key (stored in Windows Credential Manager).
3. In Settings, under **Speech recognition**, download the speech model (488 MB, verified by checksum).
4. Hold **Right Ctrl** and talk, or click the orb and type. Press the key again or say "stop" to
   interrupt.
5. Optional, for web research: in Settings, under **Web research**, save a Tavily API key (free at
   app.tavily.com) and choose where the research panel appears.

## What works today

- **Conversation**: hold the push-to-talk key and speak, or click the orb and type. Replies stream
  into the speech bubble and, for voice questions, are spoken. Speech is recognized locally with
  Whisper on your GPU (Vulkan) or CPU; your voice never leaves the PC.
- **Two AI providers**, switchable in Settings: DeepSeek (`deepseek-flash`) and Anthropic Claude
  (`claude-opus-5-5`). The AI can call the same permission-checked tools as the menu tests below.
- **Sandboxed agent**: the AI's reasoning loop runs in a separate low-integrity process that cannot
  touch your files, windows, or programs; it can only ask the app, which decides.
- **Screen awareness**: ask about "this error" or "this character" and the assistant reads the
  active window's text through Windows accessibility, or takes a screenshot when it needs to see.
  It only looks when a request needs it, the SCREEN badge lights every time, password managers and
  credential prompts are never observed, and screenshots are never saved. Pause it any time from the
  companion or tray menu. To see exactly what it would see, use *Test the permission controller*.
- **Operating apps** (Co-pilot mode and up): the assistant can press buttons, tick boxes, fill in
  fields, press keys, scroll, and focus, minimize, maximize, or move windows between monitors. It
  works through Windows accessibility, so your mouse and keyboard stay yours; its own cursor shows
  where it is acting. It acts in the window it read, even in the background, so you can keep using
  another window (or switch away mid-action) without misdirecting it. It can operate any app except blocked ones (terminals, the Start menu, system
  and security tools, password managers), fullscreen games, and windows showing its own files. In
  Co-pilot mode it asks before every action, and the approval dialog names the real button in the
  real app. In **Operator mode it just acts**, except that anything labelled Delete, Send, Pay, and the
  like still asks, and so does everything in apps that can run commands (File Explorer, code editors,
  Office's macro editor). If accessibility can't do it, it borrows your mouse or keyboard only after
  you've been idle, stops the moment you touch them, and puts your window back in front. The emergency stop halts it at any time.
- **Web research** (any mode): ask something that needs the web, such as "what's the recommended
  build for this character?", and the assistant looks at your screen if needed, searches, reads the
  best sources, and answers in a sentence or two. The sources appear in a research panel on your
  other monitor (or the one you choose) that never takes focus, so your game keeps the keyboard. Each
  source is graded Official, Reputable, Community, or Unverified and flagged if it may be outdated,
  and the panel previews pages in a private view with no sign-ins, downloads, or pop-ups. Follow-up
  questions reuse the same sources. Searching and page reading go through Tavily; pages are fetched
  on Tavily's servers, never from your PC.
- **Opening apps** (Co-pilot mode and up): ask it to open anything in your Start menu by name, such as
  Google Chrome, Discord, or a Steam game. It asks first in Co-pilot mode; in Operator mode it just
  opens it. It never opens terminals, command-line
  programs, system and security tools, installers or uninstallers, or shortcuts to files and web
  links, and it never passes options to a program.

- **Companion orb** that floats above your windows, never steals focus, can be dragged to any monitor,
  and remembers where you left it. Eight animated states (idle, listening, thinking, speaking,
  browsing, acting, waiting for approval, error) plus badges for microphone, screen observation,
  emergency stop, and elevated modes.
- **Assistant cursor**: its own violet pointer with an "AI" tag. It always rests beside the orb and
  feels alive: it breathes, wanders and twirls now and then, hops over the orb, glances towards your
  pointer (only with screen awareness on), dozes when you step away, pulses while listening, circles
  while thinking, and glides to whatever it is working on, staying there until the task is done.
  It keeps still during fullscreen apps and goes grey on an emergency stop. Your mouse pointer is
  never moved. Turn it off, or just its idle play, under **Assistant cursor** in the orb's menu.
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
- A DeepSeek or Anthropic API key for conversation
- A microphone for voice; a Vulkan-capable GPU makes speech recognition faster but is optional
- Optional: a Tavily API key for web research, and the Microsoft Edge WebView2 Runtime (part of
  Windows 11) for page previews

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
an approval request. `--settings` opens the settings window at start.

## Using it

- **Hold Right Ctrl** (configurable) and talk; release to send. **Left-click** the orb to type.
- **Right-click the orb** for the menu: ask, interrupt, new conversation, show or close the last
  research, settings, mode, screen
  awareness, assistant cursor, a *Test the permission controller* submenu, previews, emergency stop,
  audit-log verification, hide, and quit.
- **Drag** the orb anywhere.
- To let it operate an app, switch to **Co-pilot** mode and ask, for example: "In Notepad, type a
  heading that says Shopping list." It reads the window, then asks you to approve each step. Switch
  to **Operator** to let it work without asking (it still asks before anything destructive).
- **Tray icon**: left-click to show the companion; right-click to ask, open settings, change mode or
  privacy, stop/resume, or quit.
- Requests you make, and any tool results in the conversation, are processed by the AI provider you
  select in Settings. Web searches and the pages the assistant reads are processed by Tavily.
- The *Test the permission controller* submenu sends real requests through the gateway, exactly as the
  AI will: some succeed, some need Co-pilot mode, *Open Notepad* asks for your approval, and attempts
  to rewrite the assistant's own policy, read SSH keys, open `file://` links, or start PowerShell are
  always refused.

Data lives in `%LOCALAPPDATA%\CursorAssistant` (preferences, `logs\app.log`, `audit\audit.jsonl`).
Settings files are sealed: if something edits them outside the app, the app ignores them, starts from
safe defaults, and tells you.
An optional administrator-protected policy goes in `%ProgramData%\CursorAssistant\policy.json`; start
from [docs/policy.sample.json](docs/policy.sample.json).

## Layout

```
src/CursorAssistant.Core       Shared contracts: modes, states, tools, actions, conversation, pipe protocol
src/CursorAssistant.Security   Policy, guards, permission controller, gateway, audit log, e-stop, secrets
src/CursorAssistant.Models     AI provider adapters: DeepSeek (OpenAI-compatible) and Anthropic Claude
src/CursorAssistant.Broker     Sandboxed agent hosting and the model gateway (system prompt, settings)
src/CursorAssistant.Agent      The sandboxed agent process (conversation and tool loop)
src/CursorAssistant.Voice      Microphone capture, local Whisper STT, Windows TTS, model download
src/CursorAssistant.Vision     Screen capture, blank-frame detection, UI Automation reading and actions
src/CursorAssistant.Research   Web search and page reading (Tavily), source grading, research session
src/CursorAssistant.App        WPF broker: companion, bubble, cursor, tray, settings, ask box, executors
tests/CursorAssistant.Tests    Unit and integration tests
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
