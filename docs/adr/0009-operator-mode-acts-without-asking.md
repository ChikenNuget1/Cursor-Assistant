# ADR 0009: Operator mode acts without asking, except where it matters most

- Status: Accepted
- Date: 2026-12-02

## Context

ADRs 0007 and 0008 made every click, keystroke, and launch ask for approval in every mode. Operator
mode could only skip approvals for applications an administrator listed by name, and the built-in
defaults listed none, so Operator mode asked exactly as often as Co-pilot. The user found pressing
Allow for every step too slow and asked for the assistant to just act.

Approvals were also the main control for GUI equivalence: File Explorer's address bar, an IDE's
built-in terminal, or Office's macro editor can run commands, and the assistant's source and
settings are user-writable when it runs from source.

## Decision

**Co-pilot asks, Operator acts.** The mode the user picks decides. Co-pilot keeps asking before
every action that changes something. In Operator mode, `autoApproveSensitiveInOperatorMode` (now on
in the built-in defaults) lets sensitive actions run at once: clicking, typing, pressing keys,
opening apps, creating files. Only the user can switch to Operator mode, and the emergency stop
works throughout.

**What still asks in Operator mode:**

- Destructive actions, as before: controls labelled Delete, Send, Pay, Buy, Sign out, Restart, Run
  anyway, Keep anyway and the like, the Delete key, replacing a document's text, deleting files.
- Every action in applications that can run commands (`alwaysAskApplications`): File Explorer
  (address bar and Run box), VS Code, Cursor, Windsurf, Visual Studio, JetBrains IDEs, Android
  Studio, Zed, Sublime Text, Notepad++. Office's macro editor window asks by title.

**What never happens, in any mode:** the blocked list (now including SmartScreen, so "Run anyway" on
an unrecognised program is out of reach), private apps, windows showing the assistant's own files,
typed paths into protected folders, fullscreen games, and launches of terminals, command-line
programs, installers, and non-program shortcuts.

**Old policies keep their meaning.** A policy file without `autoApproveSensitiveInOperatorMode`
means false (Operator asks like Co-pilot); safe mode never auto-approves.

## Consequences

- In Operator mode, "open Chrome and search for X" runs without a single prompt.
- A model misled by something it reads can act without the user seeing each step. Destructive
  detection works from labels, so an unlabelled destructive step (select all, then Backspace) or
  opening a downloaded file from a browser can slip through. Co-pilot mode remains the careful mode;
  SECURITY.md lists this gap.
- The approval dialog stays the guard for the assistant's own code where it matters most: the apps
  that can run commands.

## Alternatives considered

- **Never ask, in any mode, including destructive actions.** Offered and declined by the user:
  sending, paying, and deleting without a prompt is one misread web page away from real harm.
- **Keep asking in Operator mode for unlisted apps (the previous rule).** Correct but defeats the
  purpose of the mode.
