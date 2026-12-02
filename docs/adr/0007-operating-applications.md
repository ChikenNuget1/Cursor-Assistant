# ADR 0007: Operating applications through accessibility, borrowing input last

- Status: Accepted
- Date: 2026-12-02

## Context

Phase 4 lets the assistant act in other applications: click controls, type, press keys, scroll, and
arrange windows. Windows has one pointer and one keyboard focus, both belonging to the user, who may
be in the middle of a game. Every application the assistant can drive also becomes a capability: a
file manager can delete files and a terminal can do anything, without passing through the path rules.
The assistant must also never be able to approve its own requests.

## Decision

**Act semantically.** Each action resolves to a UI Automation element and uses its pattern: Invoke,
Toggle, SelectionItem, ExpandCollapse, Value, Scroll. None of these move the pointer or take focus.
The assistant's own cursor glides to the element so the user can see what it is about to do.

**Numbered elements, short-lived.** `screen.read_window` numbers the controls it reports (`[button #7]
Save`). The broker keeps the real element references; the model only ever sends a number. Numbers
are honoured only for the same window (handle and process), for three minutes, and only if the
control still has the name it had when read (so "Save" cannot have become "Delete").

**Preview before asking.** Executors implement `IActionPreviewer`. Before any confirmation, the
gateway asks the executor what the action will really touch. The dialog then names the live control
in the live application, and the preview can raise the risk: a control labelled Delete, Send, Pay,
Don't save and similar becomes destructive (always asks, in every mode), as does replacing the text
of a document that already has content. A preview can also refuse outright.

**Default-deny application allowlist.** Clicking, typing, and pressing keys work only in
`interactiveApplications` (Notepad, Paint, Calculator by default). Blocked and private applications
can never be operated, even if listed. Scrolling and window management change nothing and work in any
non-private window. Pausing screen awareness also pauses operating apps.

**Typed text is checked.** Text that points at the assistant's own folders or credential stores
(drive paths, `%VARS%`, `~`, `file://`, `shell:`, or protected folder names next to a separator) is
refused, so a file dialog cannot be steered around the path rules.

**Borrow input last, and politely.** When a control has no usable pattern, the click or typing falls
back to `SendInput`, but only after the user has not touched the keyboard or mouse for 0.9 s, only
after the target is in front, and for clicks only if the target window is actually the one under that
point. The pointer is put back afterwards. Typing stops the instant the user presses a key or clicks
(low-level hooks distinguish physical from injected input), and before select-all the executor
confirms that keyboard focus really is in the target control. An administrator can turn pointer
borrowing off (`allowPointerFallback`).

**Keys from a list.** `ui.press_keys` accepts only navigation and editing keys and a few safe
shortcuts. There is no Alt, no Windows key, no Alt+F4, and no paste (the assistant cannot read the
clipboard, so it must not paste unseen content).

**The approval dialog only answers to a person.** The Allow button exposes no UI Automation Invoke
pattern (screen readers still see it and it works from the keyboard), presses in the first 0.7 s after
the dialog appears are ignored, and a press that Windows marks as injected is treated as a refusal.
The gateway runs one request at a time, so nothing the agent asks for can act while a dialog is open.
Randomizing the button layout was considered and dropped: it would cost every user muscle memory to
defend against blind coordinate clicks, which the injected-input check already stops.

**Settings are sealed.** Because the assistant may drive an editor, it could otherwise open its own
settings file and, for example, point the DeepSeek endpoint at another server to collect the API key.
Settings and preferences are now signed with an HMAC key kept in the secret store (DPAPI). A file
edited outside the app is ignored: assistant settings fall back to defaults, preferences fall back to
defaults with screen awareness paused, and the user is told.

## Consequences

- Most clicks never touch the user's pointer; a game keeps its input.
- Apps with poor accessibility trees (games, custom-drawn UIs) cannot be operated precisely; the
  assistant says so instead of clicking at guessed coordinates. Vision-planned clicks are not
  implemented.
- Each new interactive application is a policy decision with real consequences; the sample policy
  says so next to the setting.
- The seal key lives in the user's own secret store, so a process running as the user with code
  execution could still forge a seal. The seal stops GUI-only tampering (an editor the assistant was
  driving), which is the threat this phase introduces.
