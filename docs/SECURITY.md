# Security model

The assistant can operate the user's computer. It cannot manage its own authority. This document
describes what that means, how it is enforced, and what is not yet enforced.

## Principals

| Principal | Trust | Can grant authority? |
|---|---|---|
| The user, through the broker's own UI (tray, companion menu, confirmation dialog, settings) | Trusted | Yes |
| Administrator, through the protected policy file | Trusted | Yes (sets the ceiling) |
| The AI model and the agent process | Untrusted | No |
| Web pages, documents, files, screen contents, tool output | Untrusted data | No |

Instructions found in untrusted content are data. No tool exists through which the model could act
on an instruction to change permissions, so obeying one is not possible, only attempting a denied
request (which is logged).

## Self-preservation boundary

The agent cannot do any of the following. For each, the enforcement is listed; prompt instructions
are never the enforcement.

| Forbidden | Enforcement |
|---|---|
| Modify its source, binaries, or updates | Install and source directories are self-protected roots in `PathGuard` (non-removable); installed binaries are admin-writable only; launching or operating shells and script hosts is blocked by default; windows showing its own files are never operated, and typed text or selected items naming them are refused |
| Change its system instructions, model, or provider settings | Held by the broker's model gateway; no tool reads or writes them; the settings files are sealed, so an edit made through an app the assistant drives is detected and ignored |
| Change its policy, tool allowlist, or permission boundaries | `policy.json` lives in an admin-only directory; a user-writable policy file is refused; the policy directory is a self-protected root; `ToolCatalog` is compiled code; `ActionGateway` is sealed after startup |
| Change its operating mode or approve its own prompts | `ModeController` and the confirmation dialog are only reachable from broker UI; input executors never target broker windows; the Allow button has no UI Automation Invoke pattern, ignores presses in its first 0.7 s, and treats injected presses as a refusal; requests run one at a time, so nothing acts while a dialog is open; no pipe verb exists for either |
| Disable the emergency stop | The hotkey is registered by the broker from the protected policy; the broker can kill the agent process; e-stop state can only be reset from broker UI |
| Create a tool and use it | No runtime registration path exists after `Seal()`; unknown tool names are denied |
| Alter security logs | The audit directory is a self-protected root; entries are hash-chained (see limitations) |

## Layers of enforcement

1. **No capability.** The agent's only interface is `IActionGateway` (and, in Phase 2, a pipe with
   three verbs). Authority-changing operations are absent, not merely refused.
2. **Permission controller.** Every request is checked against the compiled tool catalog and the
   policy. Paths are canonicalized (full path, junction and symlink resolution through
   `GetFinalPathNameByHandle`, 8.3 expansion, traversal collapse) before comparing with roots;
   alternate data streams, device paths, UNC paths, reserved names, wildcards, and control characters
   are refused outright. URLs must be http(s), carry no credentials, and by default not point at
   loopback, private, link-local, or single-label hosts.
3. **Trusted confirmation.** Sensitive actions need a click in the broker's own dialog, which shows
   the canonical arguments. Destructive actions always need confirmation, regardless of policy.
4. **Operating system.** Protected files are admin-writable only; changes need UAC on the secure
   desktop. The broker never runs elevated. The agent process runs sandboxed (see below), so Windows
   itself blocks it from writing the user's files, sending input to windows, or starting programs.
5. **Kill switch.** The emergency stop cancels in-flight actions immediately, denies all further
   requests until the user resumes, and terminates the agent process (its job object is killed).
6. **Fail safe.** Any unhandled exception in the broker engages the emergency stop.

## The agent sandbox

The reasoning loop runs in `CursorAssistant.Agent.exe`, started by the broker with:

* a token from `CreateRestrictedToken(DISABLE_MAX_PRIVILEGE)` lowered to **Low** mandatory integrity:
  no privileges; no write access to the user's files, registry, or Medium-integrity objects; no
  window messages or input to the user's applications (UIPI);
* a **job object** allowing exactly one process (it cannot start programs), capping memory at 1 GB,
  applying all UI restrictions (no clipboard, global atoms, desktop or display changes, or handles to
  windows outside the job), and killing the agent when the broker exits;
* a **pipe** with an unguessable name, a DACL for the current user and SYSTEM only, a Low integrity
  label, `FILE_FLAG_FIRST_PIPE_INSTANCE`, and remote clients rejected. The broker checks the client
  process id equals the agent it launched; the agent checks the server is its parent broker.

The agent never receives API keys, settings, or the system prompt. It sends the conversation; the
broker's model gateway adds the compiled-in system prompt, the tool list for the current mode, and the
credentials. Messages are size-limited, unknown message types are rejected, and model and tool requests
are honoured only for the current turn, with a hard cap of 50 model calls per turn. The agent pauses
itself at 40 (about twenty steps of operating an app) and resumes when the user says "continue".

## Observing the screen

* Observation is on demand only: a tool call for the current request, never continuous recording.
* Every observation lights the SCREEN badge and is audited (tool, outcome, image count; never the
  content). The screen-awareness pause in the companion and tray menus blocks all observation tools.
* Windows of private applications are never read, captured, or described: the assistant's own
  processes, UAC and credential prompts, the lock screen (built in, not removable), and password
  managers (policy `privateApplications`, administrator-editable).
* Password fields are never read through UI Automation.
* The assistant's own windows (including the settings and confirmation dialogs) are excluded from
  its captures with `WDA_EXCLUDEFROMCAPTURE`, only for the duration of the capture.
* Screenshots are encoded in memory, sent to the selected AI provider as part of the request, and
  never written to disk. Window text and screenshots are untrusted data like any other tool output.

## Operating applications

From Co-pilot mode the assistant can click, type, press keys, scroll, and arrange windows
([ADR 0007](adr/0007-operating-applications.md)). Every application it can drive is a capability, so:

* **Any app except blocked ones.** Clicking, typing, and keys work in any application that is not on
  `blockedApplications` (shells and consoles, interpreters, the Start menu and search, system and
  security tools including SmartScreen, process managers, remote-control clients) or private. Listing
  applications in `interactiveApplications` restricts operation to just those. Scrolling and window
  management work in any non-private window. Pausing screen awareness pauses all of it.
* **Co-pilot asks; Operator acts** ([ADR 0009](adr/0009-operator-mode-acts-without-asking.md)). In
  Co-pilot mode every click, keystroke, piece of typed text, and launch asks. In Operator mode
  (`autoApproveSensitiveInOperatorMode`, on in the built-in defaults) they happen without asking,
  except: destructive actions (below) always ask, and every action in an application that can run
  commands asks (`alwaysAskApplications`: File Explorer, whose address bar runs programs, code editors
  and IDEs with built-in terminals; and Office's macro editor window). Only the user can switch to
  Operator mode, and the emergency stop works throughout.
* **Its own files stay out of reach.** A window whose title shows the assistant's own folders or
  files (its source, install, data, or policy folder, its settings, seal, key, or audit files) or a
  protected location (`.ssh`, browser profiles, the Startup folder, ...) is never operated. Destructive
  actions name the selected item in the dialog and are refused if that item is one of those.
* **Only what it just read, where it read it.** The model names controls by the numbers from its
  last reading. The broker holds the real references and the window they came from, acts in that
  window even if the user has switched to another one (so a focus change can't redirect a click or a
  key), honours a number for three minutes at most, refuses if the window has closed or now belongs to
  another process, and refuses if the control has been renamed (so a "Save" that became "Delete" is
  not pressed).
* **The dialog says what will really happen.** Before asking, the executor previews the live target.
  Labels such as Delete, Remove, Don't save, Send, Submit, Pay, Buy, Transfer, Sign out, or Reset make
  the click destructive, which always asks, in every mode. Replacing text in a document that already
  has content is destructive too.
* **Typed text cannot reach protected places.** Text naming the assistant's own folders or credential
  stores (drive paths, environment variables, `~`, `file://`, `shell:`, or protected folder names) is
  refused, so a file dialog cannot be used to get around the path rules. Password fields are never
  typed into.
* **Keys from a list.** Navigation and editing keys and a few safe shortcuts only: no Alt, no Windows
  key, no Alt+F4, no paste. The Delete key counts as destructive, because in a file manager it deletes
  files.
* **The user's input comes first.** Pointer and keyboard are borrowed only when accessibility cannot
  do the job, only after 0.9 s without user input, only while the target is really in front (checked
  right before every send), only on the window actually under the click point, with the pointer
  restored and the user's window given back. Typing stops the instant the user presses a key or
  clicks or another window takes over. When an app brings itself forward after an accessibility
  action, the user's window is given back too, briefly holding Alt if Windows refuses otherwise; this
  happens only if the user hasn't pressed a key or clicked since the action began. Administrators can
  turn pointer borrowing off (`allowPointerFallback`).
* **Games stay untouched.** Fullscreen windows without a title bar (games, fullscreen video) are
  never operated, so games are never sent input.

## Opening applications

`app.launch` takes a name, never a path, a command line, or arguments
([ADR 0008](adr/0008-launching-installed-applications.md)):

* **Allowlisted names** (`allowedApplications`) run their policy command.
* **Anything else in the Start menu**, when `launchInstalledApplications` is true (the built-in
  default; a policy file that leaves it out means false, so existing policies keep their meaning).
  The broker reads the Start menu's application list itself, matches the name (exactly, then by
  whole words, never guessing between equally good matches), and checks what the entry really runs:
  * a program is refused if it is blocked or private, a command-line program (read from its
    executable header), an installer or uninstaller, something that restarts the computer or signs
    the user out, or missing;
  * a Store app gets the same checks on the program its package manifest names, and is refused if
    the manifest can't be read;
  * Steam games (`steam://rungameid/<number>` only) and File Explorer may open;
  * shortcuts to documents, scripts, management consoles, web links, and system folders (Run,
    Control Panel) are refused.
* **Approval follows the mode.** Opening a Start-menu app asks in Co-pilot mode, naming the app as
  the Start menu shows it, and happens without asking in Operator mode. The entry is checked again right before it starts, and it starts through
  its Start-menu entry (`shell:AppsFolder\<id>`), so the only arguments are the ones the installed
  shortcut already has.
* Programs that need administrator rights show Windows' own UAC prompt, on the secure desktop, which
  the assistant can neither see nor answer.

Interpreters (Python, Node), automation tools (Power Automate), launchers (Command Palette,
PowerToys Run), and MSYS2 shells are on the default blocked list, so they can be neither opened nor
operated.

## Researching the web

Web research ([ADR 0011](adr/0011-web-research.md)) adds three tools, all usable in Companion mode:
`web.search`, `web.read_page`, and `research.show`.

* **No addresses from the model.** Search results are numbered by the broker's `ResearchSession`
  (one per conversation, memory only), and the other two tools take those numbers, never a URL.
  The model can't make the app fetch, preview, or open an address it chose, so it can't reach the
  local network through the app or smuggle data out in a URL. Results whose address the URL policy
  refuses (non-http(s), credentials in the URL, local or private hosts) are dropped before they get a
  number.
* **Pages are fetched by Tavily, not this PC.** `web.read_page` asks Tavily's extract endpoint for
  the page text, so nothing is requested from the user's network on the model's behalf.
* **What leaves the PC.** The search query and the optional read focus go to Tavily. They may
  contain anything the model has seen, so the system prompt and the tool description forbid
  passwords, personal details, and private screen text in them, and the policy can disable the
  tools. Both arguments are marked sensitive: the audit log records their length and hash, not their
  text. Private applications are never observed in the first place.
* **Untrusted content.** Snippets and page text reach the model as tool output, labelled as untrusted
  data like everything else; nothing in them can call a tool the user's mode and approvals wouldn't
  allow anyway.
* **The research panel** shows the model's summary and the chosen sources. It never activates
  (`WS_EX_NOACTIVATE`, shown and placed without activation), so it can't take keyboard focus from
  a game. Its WebView2 preview runs a private (InPrivate) profile with no saved sign-ins, and refuses
  downloads, permission requests (camera, microphone, location, notifications, clipboard), external
  protocol launches, authentication prompts, dev tools, context menus, script dialogs, autofill and
  password saving, and host objects. Every navigation, frame, and subresource is checked against the
  URL policy, so a page can't load from `localhost` or a private address; pop-up windows open in
  place under the same rule. "Open in my browser" is a click by the user, and the address is checked
  again first.
* **Grades are advisory.** Source grades come from the publisher's domain and help the model and the
  user weigh sources. They are not a security control.

## Secrets and trusted settings

* API keys are entered only in the trusted settings window, stored in Windows Credential Manager
  (DPAPI, per user), read only by the broker (the model gateway, and the Tavily client for the
  search key, which sends it only in the `Authorization` header), and never displayed back, logged,
  audited, or put in an error message.
  If Credential Manager refuses new entries (other software, notably the Xbox app's `XblGrts` tokens,
  can fill it until every write fails with Win32 error 8), the key is encrypted with DPAPI for the
  same user and stored in `%LOCALAPPDATA%\CursorAssistant\secrets`, a self-protected root. The
  protection is equivalent; the settings window says which store was used.
* Provider, model, and voice settings are written only by the settings window. There is no tool or
  pipe message that reads or changes them. Changing the provider or model starts a new conversation.
* Settings and preferences are **sealed**: each file has a `.seal` sibling holding an HMAC-SHA256 of
  its content under a random per-user key kept in the secret store. A file changed outside the app is
  ignored (assistant settings fall back to defaults, which send requests only to the official
  endpoints; preferences fall back to defaults with screen awareness paused), the user is told, and the
  event is audited. An unsealed file is accepted only on the very first run that creates the key.

## Installing a protected policy

The app works with built-in defaults. To customize the policy, an administrator creates it in a
location only administrators can write. From an elevated PowerShell:

```powershell
New-Item -ItemType Directory -Force "$env:ProgramData\CursorAssistant"
icacls "$env:ProgramData\CursorAssistant" /inheritance:r /grant:r "*S-1-5-32-544:(OI)(CI)F" "*S-1-5-18:(OI)(CI)F" "*S-1-5-32-545:(OI)(CI)RX"
Copy-Item .\docs\policy.sample.json "$env:ProgramData\CursorAssistant\policy.json"
```

(`S-1-5-32-544` is Administrators, `S-1-5-18` is SYSTEM, `S-1-5-32-545` is Users.)

Loading is designed so that tampering can only reduce what the assistant may do:

| Situation | Result |
|---|---|
| No policy file | Built-in defaults |
| File only an administrator can change, and valid | That file |
| File the current user can change (for example, planted by something the assistant drove) | Ignored; Companion mode only, with a visible warning |
| File present but invalid (unknown fields, unknown tools, bad paths, bad hotkey) | Ignored; Companion mode only, with a visible warning |

Some protections are merged in by code and cannot be removed by any policy: the assistant's own
directories are always denied, its own processes plus UAC and credential prompts are always blocked,
and URL schemes other than http and https are never allowed.

## Known gaps (tracked in the roadmap)

* **Running from source:** source and binaries are user-writable. Path checks deny them to tools, but
  a GUI-driving agent with a terminal could bypass that. Input and terminal tools do not exist yet;
  when they arrive (Phases 4 and 6) shells are blocked by default and the hard boundary is the
  installed layout.
* **GUI equivalence:** any app the agent may drive is a capability, and by default it may drive
  most of them. A file manager can delete or move files without passing through `PathGuard`; an IDE's
  built-in terminal, File Explorer's address bar, or an Office macro editor can run commands. The
  controls are: the approval dialog (every action in Co-pilot mode; in Operator mode destructive
  actions and every action in apps that can run commands), the blocked list, the protected-window and
  protected-item checks, destructive escalation, and the OS ACL boundary of the installed layout. The
  window checks work from titles and names, so they are a strong heuristic, not a guarantee: the hard
  guarantee for the assistant's own files is still the installed layout.
* **Operator mode without approvals:** in Operator mode a model misled by something it reads (a web
  page, an email, a document) can click, type, and open apps without the user seeing each step first.
  Destructive detection works from control labels, so an action whose label doesn't say what it does
  (for example select-all then Backspace in a document, or opening a downloaded file from a browser)
  can slip through, and apps that run code but aren't on `alwaysAskApplications` don't ask. Co-pilot
  mode keeps every approval. An administrator who wants Operator mode to keep asking sets
  `autoApproveSensitiveInOperatorMode` to false; one who wants a tighter boundary lists the allowed
  applications in `interactiveApplications` and sets `launchInstalledApplications` to false.
* **Hard links:** a hard link to a protected file inside an allowed directory cannot be detected from
  its path. File executors (Phase 6) will refuse to write files whose link count is above one and
  will re-verify the final path from the opened handle.
* **Audit log:** hash chaining is tamper-evident only against partial edits. A separate service
  account is planned (Phase 8).
* **Confirmation dialog:** presses flagged as injected are refused and the Allow button cannot be
  invoked through UI Automation. Input that Windows does not flag as injected (kernel drivers,
  `uiAccess` tools) is outside what a user-mode app can detect.
* **DNS rebinding:** hostnames are not resolved before opening; a public hostname resolving to a
  private address is not caught. Opening a page in the user's browser does not grant the agent the
  response, which limits impact. The same holds for the research panel's preview, which the model
  never reads back; Chromium's own private-network protections still apply there.
* **User-level secrets:** Credential Manager entries, the DPAPI fallback files, and the settings seal
  key are readable by any process running as the user. The sandboxed agent cannot reach them; a
  GUI-driving agent is limited by the approval dialog and the protected-window checks, and the seal
  detects settings edits made through an app's UI. Code running as the user could still forge a seal.
* **Provider data handling:** whatever the user asks, and any tool output in the conversation (for
  example a window title), is sent to the selected AI provider. Search queries and the pages the
  assistant reads are processed by Tavily. The settings window states both; each provider's own
  retention policy applies.
