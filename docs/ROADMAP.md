# Roadmap

Built incrementally. Each phase ends with something runnable and tested, and lands on its own branch
through a pull request into `main`.

## MVP definition

The first demonstrable version shows the whole concept end to end, thinly:

1. A persistent floating companion with animated states. *(Phase 1)*
2. A permission controller that prevents unauthorized actions. *(Phase 1)*
3. Push-to-talk voice in, spoken and text replies out, from an AI model. *(Phase 2)*
4. Basic screen awareness: active window plus an on-demand screenshot. *(Phase 3)*
5. A controlled ability to research and show results on another monitor. *(Phases 4 and 5, minimal slice)*

## Phases and milestones

### Phase 1: Desktop foundation and security core (this branch)
- [x] Solution layout, build settings, tests
- [x] Floating companion: transparent, topmost, non-activating, draggable, persisted per monitor
- [x] Orb appearance with eight animated states and privacy badges; pluggable `ICompanionAppearance`
- [x] Speech bubble that flips to the side with room
- [x] Independent assistant cursor overlay with eased movement and click pulse
- [x] Living cursor: always beside the orb, idle play (wander, twirl, hop, glance, doze) and reactions to each state
- [x] Multi-monitor and mixed-DPI placement; re-clamp on display changes
- [x] Foreground-window awareness (out-of-context WinEvent hook), fullscreen detection and dimming
- [x] Tray icon; user-only mode switching; emergency stop hotkey (from protected policy) and resume
- [x] Security core: policy loading with integrity check, path/URL/application guards, tool catalog,
      permission controller, mode ceiling, emergency stop, hash-chained audit log, sealed gateway
- [x] Trusted, non-activating confirmation dialog
- [x] First executors: `companion.say`, `screen.active_window`, `browser.open_url`, `app.launch`
- [x] "Test the permission controller" menu: real gateway requests showing allow, confirm, and deny
- [x] `--demo` showcase: every state, the cursor tour across monitors, and an approval preview

**Milestone M1 (reached):** the app runs, the companion renders and animates, the emergency stop
hotkey works, and the security tests pass.

### Phase 2: Voice and conversation (branch `feature/phase-2-voice-and-agent`)
- [x] `CursorAssistant.Agent` process; JSON-lines pipe protocol (model call, tool request, speak, activity)
- [x] Agent sandbox: privilege-stripped Low-integrity token, single-process job object with UI and
      memory limits, Low-labelled pipe with process-id checks in both directions; e-stop kills it
- [x] Model gateway in the broker with the trusted system prompt and live tool list; both providers
      behind `IChatModel`: DeepSeek (OpenAI-compatible streaming client) and Anthropic Claude (official SDK)
- [x] API keys in Windows Credential Manager; trusted settings window for provider, model, keys, voice
- [x] Push-to-talk through Raw Input (default: hold Right Ctrl; configurable)
- [x] Local speech-to-text with Whisper small on the GPU (Vulkan, CPU fallback); pinned-hash model download
- [x] Windows text-to-speech, streamed sentence by sentence; barge-in and a local "stop" command interrupt
- [x] Typed questions through an ask box; spoken replies only for voice questions, and optional

**Milestone M2 (reached, pending a live API key):** hold the key, ask, hear and read the answer;
"stop" interrupts. Verified on this machine: sandboxed agent at Low integrity, Whisper on Vulkan
(~0.7 s for a 4.5 s utterance after warm-up), full tool turns through the broker, provider adapters
against recorded streams. Not yet verified: a real conversation with a provider key.

Follow-ups found in this phase:
- The loaded Whisper model costs about 0.7 GB of RAM; unload it after a period of disuse (Phase 8).
- Model and voice settings live in the per-user data folder, which the agent cannot reach through
  tools. Since Phase 4 they are sealed, so an edit made through an app the assistant drives is
  detected and ignored (ADR 0007).

### Phase 3: Computer awareness (branch `feature/phase-3-screen-awareness`)
- [x] `screen.read_window`: UI Automation reading of the active window (control names and values,
      plus the visible text of the focused document), bounded by size, depth, and time; password
      fields are never read
- [x] `screen.capture`: on-demand GDI capture of the active window or its monitor, downscaled to
      at most 1568 px / 1.15 MP and JPEG-encoded in memory; never written to disk ([ADR 0006](adr/0006-on-demand-gdi-capture.md))
- [x] Blank / protected-content detection: blank frames are refused, and the model is told to ask
- [x] The assistant's own windows are excluded from every capture (`WDA_EXCLUDEFROMCAPTURE`)
- [x] Private applications (password managers, credential and UAC prompts, the assistant itself)
      are never observed; the built-in entries cannot be removed by policy
- [x] SCREEN badge lights on every observation; the screen-awareness pause blocks all three tools
- [x] Screenshots travel to both providers as images; the capture tool is offered only to models
      that can see images; a conversation restarts after 12 screenshots instead of editing history
- [x] System prompt: read first, capture when visuals matter, never guess, ask when blocked
- [x] Companion menu tests: "Read my active window" and "Screenshot my active window"

**Milestone M3 (reached, pending a live API key):** "What does this error mean?" can be answered
from screen context. Verified: UI Automation reading of a real window, real screen capture, own-window
exclusion (100% visible to 0%), image transport to both providers against recorded requests.
Not yet verified: a live conversation that uses the screen tools.

### Phase 4: Computer interaction (merged; follow-up on `feature/background-actions`)
- [x] UIA-pattern executors: `ui.click` (invoke, toggle, select, expand), `ui.set_text` (value
      pattern with read-back), `ui.press_keys` (allowlisted keys only), `ui.scroll`
      ([ADR 0007](adr/0007-operating-applications.md))
- [x] `screen.read_window` numbers the controls it reports; numbers are valid only for the same
      window, for three minutes, and while the control keeps its name
- [x] Action previews: the approval dialog names the live control, and labels such as Delete, Send,
      or Pay (or replacing a document's text) raise the action to destructive
- [x] Pointer and keyboard borrowing through `SendInput` only after the user is idle, only on the
      visible target, pointer restored, typing aborted the instant the user acts
- [x] Any app that is not blocked or private can be operated (an optional
      `interactiveApplications` list restricts it); windows
      showing the assistant's own files and fullscreen games are never operated; broker windows never
      targetable; typed paths into protected folders refused; pausing screen awareness pauses
      operating apps too
- [x] Window management: `window.list`, `window.focus`, `window.arrange` (minimize, maximize,
      restore, move to monitor)
- [x] Assistant cursor glides to each target and pulses as it acts
- [x] Confirmation dialog: no UI Automation Invoke on Allow, injected presses refused, 0.7 s arming
      delay; gateway runs one request at a time (randomized layout dropped, see ADR 0007)
- [x] Settings and preferences sealed with an HMAC key from the secret store; tampering detected
- [x] Emergency stop cancels a pending approval and queued requests, and stops typing mid-string
- [x] Operator mode acts without asking, except destructive actions and apps that can run
      commands (`alwaysAskApplications`); Co-pilot keeps asking
      ([ADR 0009](adr/0009-operator-mode-acts-without-asking.md))
- [x] `app.launch` opens any Start-menu app by name, except blocked or private
      apps, command-line programs, installers, and shortcuts to documents, scripts, links, or system
      folders (`launchInstalledApplications`, [ADR 0008](adr/0008-launching-installed-applications.md))
- [x] Actions follow the window they were planned for: `ui.*` tools act on the window read last,
      even in the background; `screen.read_window` reads a listed window without focusing it; apps
      that pull themselves forward and borrowed focus give the user's window back
      ([ADR 0010](adr/0010-actions-follow-the-planned-window.md))

**Milestone M4 (reached, pending a live API key):** verified end to end against real Calculator
through the gateway (read, five approved clicks, display read back) with the opt-in test
`InteractionEndToEndTests` (in Operator mode the same clicks run without a prompt), and Calculator
opened from its Start-menu entry with the opt-in test in `LaunchApplicationTests`; every interaction tool is denied in Companion mode (unit tests). Not yet
verified: the keyboard fallback in a real app, and "open Notepad and type a heading" in a live
conversation.

### Phase 5: Browser and research (branch `feature/phase-5-research`)
- Search provider abstraction; page fetch and readable-text extraction: `ISearchProvider` and
  `IPageReader`, implemented with Tavily (search, and extraction on Tavily's servers with an advanced
  retry for script-built pages). See [ADR 0011](adr/0011-web-research.md).
- Source grading (official docs, reputable outlets, community, outdated, unsupported): Official,
  Reputable, Community, or Unverified (nothing supports trusting it), plus "possibly outdated" from
  the publish date or the year in the title.
- Non-activating WebView2 research panel on a configured monitor: `research.show` opens it on the
  monitor chosen in settings, or one the user isn't using, with a locked-down private preview.
- Research context kept for follow-ups: sources keep their numbers for the whole conversation and
  pages read are cached in memory; a new conversation clears them. The model only ever refers to
  sources by number, never by address.
- Tavily API key and panel monitor in Settings; research guidance in the system prompt.

**Milestone M5 (MVP complete):** while a borderless game is focused on monitor 1, "what's the
recommended build for this character?" identifies the character from screen context, researches it,
shows sources on monitor 2 without stealing focus, and gives a short spoken summary.

### Phase 6: General-purpose agent
- File tools (read, search, create, move, rename; delete in Operator mode with confirmation)
  with handle-based final-path verification and hard-link refusal
- Restricted terminal tool: allowlisted commands, run under a restricted token, no shells by default
- Multi-step planning with visible progress and step-level cancellation
- Application integrations (VS Code, Office) through their automation surfaces

### Phase 7: Memory and personalization
- SQLite store for preferences, task history, and opt-in long-term memory
- Memory review, edit, and delete UI; retention settings; nothing retained without consent

### Phase 8: Hardening and refinement
- Installer (MSIX or WiX) with Program Files and ACL-protected ProgramData; signed binaries and updates
- Audit-log service under its own account
- Adversarial test suite: prompt injection, self-modification through every tool, argument fuzzing
- Fullscreen and anti-cheat compatibility pass; performance budget while gaming
- More companion appearances and animation polish
