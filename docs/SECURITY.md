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
| Modify its source, binaries, or updates | Install and source directories are self-protected roots in `PathGuard` (non-removable); installed binaries are admin-writable only; launching shells and script hosts is blocked by default |
| Change its system instructions, model, or provider settings | Held by the broker's model gateway; no tool reads or writes them |
| Change its policy, tool allowlist, or permission boundaries | `policy.json` lives in an admin-only directory; a user-writable policy file is refused; the policy directory is a self-protected root; `ToolCatalog` is compiled code; `ActionGateway` is sealed after startup |
| Change its operating mode or approve its own prompts | `ModeController` and the confirmation dialog are only reachable from broker UI; input executors refuse broker windows; no pipe verb exists for either |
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
are honoured only for the current turn (with a per-turn cap on model calls).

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

## Secrets and trusted settings

* API keys are entered only in the trusted settings window, stored in Windows Credential Manager
  (DPAPI, per user), read only by the model gateway, and never displayed back, logged, or audited.
  If Credential Manager refuses new entries (other software, notably the Xbox app's `XblGrts` tokens,
  can fill it until every write fails with Win32 error 8), the key is encrypted with DPAPI for the
  same user and stored in `%LOCALAPPDATA%\CursorAssistant\secrets`, a self-protected root. The
  protection is equivalent; the settings window says which store was used.
* Provider, model, and voice settings are written only by the settings window. There is no tool or
  pipe message that reads or changes them. Changing the provider or model starts a new conversation.

## Installing a protected policy

The app works with built-in defaults. To customize the policy, an administrator creates it in a
location only administrators can write. From an elevated PowerShell:

```powershell
New-Item -ItemType Directory -Force "$env:ProgramData\CursorAssistant"
Copy-Item .\docs\policy.sample.json "$env:ProgramData\CursorAssistant\policy.json"
icacls "$env:ProgramData\CursorAssistant" /inheritance:r /grant:r "*S-1-5-32-544:(OI)(CI)F" "*S-1-5-18:(OI)(CI)F" "*S-1-5-32-545:(OI)(CI)RX"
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
* **GUI equivalence:** once input tools exist, any app the agent may drive is a capability. A file
  manager can delete files without passing through `PathGuard`. Per-application input allowlists
  (Phase 4) and the OS ACL boundary are the controls; path checks alone are not sufficient.
* **Hard links:** a hard link to a protected file inside an allowed directory cannot be detected from
  its path. File executors (Phase 6) will refuse to write files whose link count is above one and
  will re-verify the final path from the opened handle.
* **Audit log:** hash chaining is tamper-evident only against partial edits. A separate service
  account is planned (Phase 8).
* **Injected input into the confirmation dialog** from another user-level process: injected-input
  rejection is planned (Phase 4).
* **DNS rebinding:** hostnames are not resolved before opening; a public hostname resolving to a
  private address is not caught. Opening a page in the user's browser does not grant the agent the
  response, which limits impact.
* **User-level secrets:** Credential Manager entries and the settings file are readable or writable
  by any process running as the user. The sandboxed agent cannot reach them, but a future GUI-driving
  agent could; the installed layout and per-application input allowlists (Phase 4) are the controls.
* **Provider data handling:** whatever the user asks, and any tool output in the conversation (for
  example a window title), is sent to the selected AI provider. The settings window states this; the
  provider's own retention policy applies.
