# Cursor Assistant: Architecture

Cursor Assistant is a Windows-first desktop companion: a small animated character that lives on
the desktop, listens and talks, understands what is on screen, and can operate the computer on the
user's behalf within limits the user sets and the assistant cannot change.

This document records the environment survey, the technology decision, the component model, the
security architecture, the known hard problems, and how they map onto the roadmap
([ROADMAP.md](ROADMAP.md)). Decisions with lasting consequences have their own records in
[`docs/adr`](adr). The security model is detailed in [SECURITY.md](SECURITY.md).

---

## 1. Environment survey (2026-12-02)

| Item | Finding |
|---|---|
| Repository | Empty clone of `github.com/ChikenNuget1/Cursor-Assistant`, no commits, no existing code or dependencies. |
| OS | Windows 11 Home 10.0.26200 |
| .NET | SDK 10.0.400 (WPF and WinForms templates available, no extra workloads) |
| Node / Python | Node 24.13, npm 11.8, Python 3.13 (available, not required by the chosen stack) |
| Rust | Not installed (relevant to Tauri) |
| Git | 2.49; `gh` CLI not installed |

Nothing in the repository constrains the stack, so the choice below is made purely on requirements.

---

## 2. Technology evaluation

The requirements that dominate the decision are: transparent, click-through, always-on-top overlay
windows on multiple monitors with mixed DPI; deep native Windows integration (UI Automation, WinEvent
hooks, global hotkeys, Raw Input, Windows.Graphics.Capture, Credential Manager, ACLs, integrity
levels); low idle overhead while games run; and a security boundary that can be enforced by the OS.

| Option | Overlays / multi-monitor | Native Windows APIs (UIA, hooks, capture, ACLs) | Idle overhead | Security boundary | Maintainability |
|---|---|---|---|---|---|
| **C# / .NET 10 + WPF** | Layered transparent windows built-in; per-monitor DPI v2 via manifest | First-class: P/Invoke, COM UIA, CsWinRT for WinRT capture/speech | Low (one runtime, no browser engine unless needed) | Strong typing for policy code; easy multi-process split; signed assemblies | One language end to end; mature tooling |
| WinUI 3 | Transparent overlay windows are awkward (no `AllowsTransparency`) | Same .NET access | Low-medium | Same | Packaging and windowing friction |
| Electron | Transparent windows work, click-through is coarse | Needs native Node add-ons for UIA, hooks, capture | High (Chromium per window; bad while gaming) | Renderer/main split helps, but native add-ons widen the surface | Two worlds (JS + C++) |
| Tauri | Transparent windows have Windows quirks | Rust `windows` crate is good but verbose | Low | Rust core is strong | Two languages; Rust not installed |
| Python (PyQt + pywinauto) | Possible | Good automation libraries | Medium | Hard to protect and sign; GIL limits responsiveness | Packaging and integrity are weak points |

**Decision: C# on .NET 10 with WPF** for the desktop shell, the trusted broker, and the agent
process. WebView2 (Edge, already on every Windows 11 machine) is added only where a browser surface is
needed (the research panel, Phase 5). See [ADR 0001](adr/0001-technology-stack.md).

Supporting choices, made when each phase needs them rather than up front:

| Concern | Planned approach | Phase |
|---|---|---|
| UI automation | UI Automation (COM `IUIAutomation`) patterns first; `SendInput` only as a fallback | 4 |
| Window awareness | `SetWinEventHook` (out-of-context, no injection) + `QueryFullProcessImageName` | 1 |
| Screen capture | GDI capture of what the user sees, on demand only ([ADR 0006](adr/0006-on-demand-gdi-capture.md)); Windows.Graphics.Capture if continuous or occluded capture is ever needed | 3 |
| Push-to-talk | Raw Input (`RIDEV_INPUTSINK`) for key down/up while another app has focus | 2 |
| Speech-to-text / TTS | `ISpeechToText` / `ITextToSpeech` abstractions; Windows built-in engines first, cloud or local Whisper behind the same interface | 2 |
| AI model | `IChatModel` provider abstraction; first provider is the Anthropic Messages API (official C# SDK), manual tool loop so every tool call passes the local permission controller | 2 |
| Browser research | Search and page reading through the Tavily API (pages fetched on Tavily's servers, never from this PC); numbered, graded sources; a non-activating WebView2 research panel on another monitor ([ADR 0011](adr/0011-web-research.md)) | 5 |
| Persistence | JSON files for preferences now; SQLite for memory and task history | 7 |
| Secrets | Windows Credential Manager (DPAPI-backed), never in files or model-visible logs | 2 |

---

## 3. Process model and trust boundary

The central design rule: **the AI model reasons and requests; trusted code decides and acts.** The
model never holds a handle, a path, or an API that can change its own authority.

```mermaid
flowchart LR
    subgraph User["User (only source of authority)"]
        U1[Voice / text]
        U2[Trusted settings + confirmations]
        U3[Emergency stop hotkey]
    end

    subgraph Broker["CursorAssistant.exe — trusted broker (medium integrity, never elevated)"]
        UI[Companion overlay, speech bubble, assistant cursor, tray]
        MC[ModeController]
        ES[EmergencyStop]
        GW[ActionGateway]
        PC[PermissionController]
        EX[Tool executors]
        AL[(Audit log, hash-chained)]
        MG[Model gateway + credentials]
    end

    subgraph Agent["CursorAssistant.Agent.exe — untrusted reasoning (Phase 2, restricted token)"]
        OR[Orchestrator / planner]
    end

    subgraph Protected["Protected components (admin-writable only when installed)"]
        BIN[Program files]
        POL[policy.json]
    end

    U1 --> UI --> OR
    OR -- "named pipe: request tool / speak / set visual state" --> GW
    OR -- "complete(messages)" --> MG
    GW --> PC
    PC -- reads --> POL
    GW --> EX --> OS[(Windows, apps, browser, files)]
    GW --> AL
    U2 --> MC
    U3 --> ES
    ES -. cancels / kills .-> OR
    ES -. cancels .-> GW
```

* **Broker (`CursorAssistant.App`)** is the process the user starts. It owns everything with
  authority: the current mode, the emergency stop, the permission controller, the tool executors, the
  confirmation UI, the audit log, the model credentials, and every window on screen.
* **Agent (`CursorAssistant.Agent`, Phase 2)** runs the conversation and planning loop. It talks to
  the broker over a named pipe whose protocol has exactly three verbs: *request a tool*, *say
  something*, and *set my visual state*. There is no verb for modes, permissions, policy, tools, or
  updates, so those operations do not exist from its point of view. It is launched with a restricted
  token so that, even if the orchestration code were subverted, Windows mandatory integrity control
  blocks writes to the user's files and input to the user's windows. The emergency stop can kill it
  outright.
* **Model gateway** lives in the broker: the agent asks the broker to run a completion, so API keys
  and the model/provider configuration never enter the agent process or the model's context.
* **Protected components** (binaries, `policy.json`) are installed under `%ProgramFiles%` and
  `%ProgramData%` with ACLs that only administrators can write. Changing them requires UAC elevation,
  which appears on the secure desktop where synthetic input cannot reach. This is the hard boundary
  that holds even if the assistant drives the GUI as fully as the user could.

See [ADR 0002](adr/0002-process-model-and-trust-boundary.md).

---

## 4. Components

```
src/
  CursorAssistant.Core        Contracts shared by every process: modes, visual states, tool and
                              action types, IActionGateway, desktop geometry, hotkey parsing.
                              No Windows dependencies; no I/O.
  CursorAssistant.Security    The trusted permission layer: policy loading and integrity checks,
                              PathGuard / UrlGuard / ApplicationGuard, ToolCatalog,
                              PermissionController, ModeController, EmergencyStop, AuditLog,
                              ActionGateway.
  CursorAssistant.App         The broker and desktop shell (WPF): companion overlay and appearances,
                              speech bubble, assistant cursor, tray icon, global hotkeys, display and
                              foreground-window tracking, trusted confirmation and settings windows,
                              ask box, push-to-talk listener, tool executors.
  CursorAssistant.Broker      Agent hosting (sandboxed launch, pipe, turn binding) and the model
                              gateway with the compiled-in system prompt and settings.
  CursorAssistant.Models      Provider adapters behind IChatModel: DeepSeek / OpenAI-compatible
                              (HttpClient) and Anthropic Claude (official SDK). Loaded only by the broker.
  CursorAssistant.Agent       The sandboxed orchestrator process: conversation and tool loop.
                              References only Core: it contains no provider, file, or UI code.
  CursorAssistant.Voice       Microphone capture, local Whisper STT, Windows TTS, sentence chunking,
                              local voice commands, verified model download.
  CursorAssistant.Vision      Screen capture, downscaling and blank-frame analysis, UI Automation
                              window reading. Loaded only by the broker.
  CursorAssistant.Research    Search and page-reading abstractions, the Tavily client, source
                              grading, and the per-conversation research session (numbered
                              sources, page cache). The research panel itself is in App.
tests/
  CursorAssistant.Tests       Unit tests; security code is the priority.
```

Mapping to the requested subsystems:

| Requested subsystem | Where it lives |
|---|---|
| Desktop application (lifecycle, overlay, windows, monitors, UI, configuration) | `App` (`CompanionHost`, `Companion/`, `Cursor/`, `Desktop/`, `Tray/`, `Settings/`) |
| Voice subsystem | `Voice` (Phase 2), hosted by the broker so microphone state is always visible |
| AI agent and orchestrator | `Agent` (Phase 2) behind `IActionGateway` and the model gateway |
| Computer interaction | Executors in `App/Tools` (Phase 4 adds UIA and input executors) |
| Browser and research | `Research` (search, reading, grading, session); `App/Research` (panel) and `App/Executors/ResearchExecutors.cs` |
| Integration layer | Executors registered with `ActionGateway`; each declares its tool in `ToolCatalog` |
| Memory and context | Phase 7, owned by the broker, reviewable and erasable by the user |
| Permission and security controller | `Security`, independent of all of the above |

### 4.1 How an action flows

1. The agent emits a tool call, for example `browser.open_url { url: "https://…" }`.
2. `ActionGateway.RequestAsync` receives an `ActionRequest`. The gateway is sealed at startup, so no
   executor can be added later.
3. `PermissionController.Evaluate` checks, in order: emergency stop, tool exists in the compiled
   `ToolCatalog`, tool enabled by policy, every argument known and well-formed, every resource
   argument (path, URL, application) through its guard, required mode, observation consent, and
   risk. Hard denials such as self-protection are reported before mode denials, so the agent is
   never told "switch modes and retry" for something that can never be allowed.
4. If confirmation is required, the broker shows its own dialog. The agent only receives the yes/no.
   The request is then evaluated again, because the user may have lowered the mode in the meantime.
5. The executor receives a `ValidatedAction` holding the canonical arguments produced by the guards.
   Only the gateway can construct one.
6. Every decision and result goes to the hash-chained audit log. Sensitive arguments are recorded
   only as a length and hash.

### 4.2 Operating modes

| Mode | What the agent may do | Confirmation |
|---|---|---|
| Companion | Speak, show information, observe only when screen awareness is on | n/a |
| Co-pilot | Plus single reversible actions (open URL, read files in scope) | Sensitive and destructive actions |
| Operator | Plus multi-step autonomous tasks and destructive tools | Destructive actions, and anything in apps that can run commands; sensitive actions run without asking unless the policy turns that off |

The mode is held by `ModeController` in the broker. The only code path that changes it is the user
clicking the tray or companion menu. The policy sets a ceiling, and an elevated process is clamped to
Companion mode. The app starts in Companion mode every time.

---

## 5. Desktop presence

* **Companion overlay.** Transparent, topmost, non-activating tool window (`WS_EX_NOACTIVATE |
  WS_EX_TOOLWINDOW`), so clicking it never steals focus from a game or editor and it never appears in
  Alt-Tab. Transparent pixels are click-through. Appearances implement `ICompanionAppearance`. The
  first is an animated orb with eight states (idle, listening, thinking, speaking, browsing, acting,
  awaiting confirmation, error) plus privacy badges for microphone, screen observation, and stopped.
* **Speech bubble.** A separate click-through window that flips to whichever side of the companion
  has room on its monitor.
* **Assistant cursor.** A separate click-through overlay with its own arrow and "AI" tag. It
  animates to targets and pulses on interaction. It never moves the user's pointer. See section 7.1
  for what this can and cannot achieve. Between tasks it lives beside the orb (`LivingCursor`):
  `CursorChoreography` turns the companion's state into a mood (idle, listening, thinking,
  speaking, searching, working, waiting, stopped) and plans idle moves (wander, twirl, hop over the
  orb, glance towards the user's pointer, stretch, wiggle) that stay inside the companion's work
  area and end back home. Its home is beside the orb on the side facing the middle of the screen;
  the speech bubble opens on that side too, so while a bubble is up it perches on top of the orb
  instead. After a task points it somewhere it holds there while the task goes on
  or an approval is open, then returns. It keeps still while a fullscreen app is in front on its
  monitor, dozes after two minutes without input, reads the user's pointer position only while
  screen awareness is on, and turns grey and motionless during an emergency stop. Its endless
  animations run at 30 fps and stop while it is hidden.
* **Multi-monitor.** Per-monitor DPI v2 manifest; physical-pixel placement via `SetWindowPos`;
  position persisted per monitor device; re-clamped when displays change.
* **Fullscreen awareness.** When a fullscreen window is in front on the companion's monitor, the
  companion dims so it doesn't distract from the game.

---

## 6. AI integration

* `IChatModel` abstraction with streaming and tool calls; the orchestrator never references a vendor
  SDK. Two adapters, switchable in the trusted settings window:
  * **DeepSeek** (default `deepseek-flash`, thinking off for fast voice replies): a direct streaming
    Chat Completions client on `HttpClient`, so `reasoning_content` survives tool loops.
  * **Anthropic Claude** (default `claude-opus-5-5`, effort `low`): the official C# SDK on the beta
    Messages endpoint, adaptive thinking, prompt caching, and server-side refusal fallbacks.
* The agent keeps a provider-neutral history. Each assistant message also carries its provider-native
  form (`ProviderPayload`), replayed verbatim to the same provider, which preserves signed thinking
  blocks and reasoning content. Switching provider or model starts a new conversation.
* Tool names travel as `browser_open_url` (providers forbid dots) and are mapped back before the
  permission controller sees them; unknown names are refused there.
* A hosted agent service is not used because tool execution must happen on the user's machine behind
  the local permission controller.
* Content from the web, documents, and screen is labelled as untrusted data in prompts and tool
  results. This is a mitigation, not the defence: the defence is that no tool exists that could grant
  authority.

### 6.1 Screen awareness

The assistant never watches the screen. It looks only when a request needs it, through three
observation tools that run in the broker:

| Tool | What it returns | Notes |
|---|---|---|
| `screen.active_window` | Title, application, monitor | Cheapest |
| `screen.read_window` | Control names and values, and the visible text of the focused document, via UI Automation; the active window, or another one by its `window.list` number | Preferred for text; nothing visual leaves the PC |
| `screen.capture` | A JPEG of the active window or its monitor, at most 1568 px / 1.15 MP | Offered only to models that can see images |

All three target the window the user is working in (never the assistant's own; `screen.read_window`
can also read a listed window in the background), refuse private applications, light the SCREEN badge, and stop when screen awareness is paused. Captures hide the
assistant's own windows, are kept in memory only, and are refused when blank (protected content or
exclusive fullscreen) so the model asks instead of guessing.

### 6.2 Operating applications

From Co-pilot mode the assistant can act in other applications ([ADR 0007](adr/0007-operating-applications.md)):

| Tool | What it does | Risk |
|---|---|---|
| `ui.click` | Presses a numbered control from the last reading (invoke, toggle, select, expand) | Sensitive; destructive if the label says Delete, Send, Pay, ... |
| `ui.set_text` | Puts text into a numbered field (value pattern, read back) | Sensitive; destructive when it replaces a document's text |
| `ui.press_keys` | Presses one allowlisted key or shortcut | Sensitive |
| `ui.scroll` | Scrolls the window or a numbered area | Reversible |
| `window.list` / `window.focus` / `window.arrange` | Lists, brings forward, minimizes, maximizes, restores, or moves windows between monitors | Read-only / reversible |
| `app.launch` | Opens an installed application by its Start-menu name | Sensitive |

`app.launch` never passes the model's text to Windows: the broker matches the name against the Start
menu's application list and checks what the entry really runs (no terminals, command-line programs,
installers, system tools, or shortcuts to documents, scripts, or links) before asking
([ADR 0008](adr/0008-launching-installed-applications.md)).

The flow adds one step to section 4.1: before asking the user, the gateway asks the executor for a
**preview**. The executor resolves the window it read last and the element (reading at most three
minutes old, control not renamed), checks that window is still open in the same process, the
blocked list, the protected-window rules (windows showing the assistant's own files, fullscreen
games), and the typed-text rules, points the assistant cursor at the target when it is visible, and
returns a summary and risk for the dialog. Just before acting it checks the window and control again.

The `ui.*` tools act on the window the assistant read, never on whatever has focus, so the user can
switch windows while it works ([ADR 0010](adr/0010-actions-follow-the-planned-window.md)). Actions
use UI Automation patterns, so the user's pointer and focus are untouched; if the app brings itself
to the front anyway and the user hasn't pressed a key or clicked since, the broker gives the user's
window back. When a control has no pattern, the executor may borrow the real pointer or keyboard
(`SendInput`), but only after the user has been idle for 0.9 s, only while the target is really in
front (checked before every send and every typed character), only on the window actually under the
click point, with the pointer put back and the user's window given back afterwards; typing stops the
moment the user touches a key or the mouse.

### 6.3 Voice

Push-to-talk (Raw Input sink, so it works while a game has focus) records 16 kHz mono audio only while
the key is held. Whisper small transcribes it locally on the GPU through Vulkan (CPU fallback); audio
never leaves the machine. Replies stream into the speech bubble and, for voice questions, into Windows
text-to-speech one sentence at a time. Pressing the key again, or saying "stop", interrupts at once.
See [ADR 0005](adr/0005-local-voice-pipeline.md).

---

## 7. Hard problems and limitations

These are the areas where the requirements meet hard platform limits. Each has a planned mitigation;
none is papered over.

### 7.1 Windows has one system pointer
An overlay cursor can move independently, but **a real click needs either a semantic API or the real
pointer.** The plan:
1. Prefer UI Automation patterns (`Invoke`, `Value`, `Toggle`, `ExpandCollapse`, `SelectionItem`,
   `Scroll`) and application APIs. These act without touching the pointer, while the assistant cursor
   animates to the element for transparency.
2. For browsers, drive pages through CDP or Playwright rather than pixels.
3. Only when nothing semantic exists: borrow the real pointer briefly (save position, `SendInput`,
   restore), only when the user is idle (`GetLastInputInfo`) or has agreed, and never into
   protected games.

Posting `WM_LBUTTONDOWN` to background windows is unreliable (Chromium, DirectX, and raw-input apps
ignore it) and will not be used as a primary strategy.

### 7.2 Exclusive fullscreen and anti-cheat
* Nothing can draw over exclusive-fullscreen DirectX output. Borderless windowed works. In exclusive
  fullscreen the companion falls back to voice plus results on another monitor.
* The assistant never injects into, hooks, reads the memory of, or sends input to game processes.
  Window tracking uses out-of-context WinEvents; process inspection uses
  `PROCESS_QUERY_LIMITED_INFORMATION` only. Games are read-only targets by policy (screen capture and
  external research only).
* Some games and DRM content block capture (`SetWindowDisplayAffinity`), producing black frames. The
  assistant detects this and asks the user to describe the screen instead of guessing.

### 7.3 Focus stealing
Launching the default browser activates it, which would pull a gamer out of the game. The research
panel is therefore the assistant's own non-activating WebView2 window (`WS_EX_NOACTIVATE`, shown
without activation), placed on the monitor chosen in settings or else one the user isn't working on.
A live test samples the foreground window while the panel opens and loads pages and fails if any
window of the app or of WebView2 comes to the front. "Open in my browser" remains available as the
user's own click.

### 7.4 UI Automation coverage
Games, custom-drawn UIs, and some Electron apps expose little or no accessibility tree. The fallback
is vision (screenshot to the model), which is less certain, so actions planned from vision alone
require confirmation and are never destructive.

### 7.5 Integrity levels and elevation
A medium-integrity process cannot automate elevated windows (UIPI). This is desirable: the assistant
cannot drive UAC prompts, installers, or admin tools. It also means it cannot help with tasks that
need elevation. The app refuses to grant more than Companion mode if started elevated.

### 7.6 Self-protection while running from source
In development the binaries, source, and any policy file are writable by the user, and therefore by
anything the assistant can drive through the GUI. Tool-level path checks deny them, but **the hard
guarantee only exists in the installed layout** (Program Files + ACL-protected ProgramData). A policy
file the user can write is treated as untrusted: the app ignores it, warns, and allows Companion mode
only, so planting a policy can never add authority.

### 7.7 Audit log tamper resistance
The audit log is hash-chained, which detects naive edits but not an attacker who rewrites the whole
chain with the user's privileges. Phase 8 moves logging to a small Windows service running under its
own account, out of the user's write reach.

### 7.8 Confirmation spoofing
The broker's input executors never target the broker's own windows, and a borrowed click is refused
if anything (including the dialog) covers the target. Beyond that, the Allow button exposes no UI
Automation Invoke pattern, presses in the first 0.7 s are ignored, and a press that the low-level hook
reports as injected (`LLMHF_INJECTED` / `LLKHF_INJECTED`) is treated as a refusal. Another process
running as the user could still drive the dialog through means Windows does not flag as injected
(for example a kernel-mode or accessibility-privileged tool); the installed layout and Phase 8's
adversarial testing are the remaining controls.

### 7.9 Speech
Windows' free-form dictation API needs Microsoft's online speech service, so local Whisper was chosen
(Phase 2). On the development machine (Radeon RX 9060 XT) a 4.5 s utterance transcribes in about
0.7 s after warm-up; the first GPU inference compiles kernels and takes several seconds, so the app
warms up in the background at start. The loaded model costs about 0.7 GB of RAM. Wake-word detection
means an always-open microphone, so it remains off and would show a permanent indicator when on.

### 7.10 Prompt injection
Cannot be solved inside the model. Containment is architectural: tools cannot change authority, risky
actions need the user, URL schemes are restricted to http(s), private-network URLs are denied by
default, and paths are canonicalized before checks (junctions, 8.3 names, `..`, alternate data
streams, device paths).

---

## 8. Testing strategy

* Security code is unit-tested against real filesystem behaviour: junctions, 8.3 names, traversal,
  alternate data streams, reserved device names, URL obfuscation, mode ceilings, emergency-stop
  races, and audit-chain tampering.
* Desktop geometry (placement, monitor choice, clamping) is pure and unit-tested in `Core`.
* UI is verified by launching the app (`--demo` cycles every visual state and the cursor tour).
* Phase 8 adds an adversarial suite: prompt-injection pages, self-modification attempts through
  every tool, and fuzzed tool arguments.
