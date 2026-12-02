# ADR 0010: Actions follow the window they were planned for, not the focus

- Status: Accepted
- Date: 2026-12-02

## Context

Every `ui.*` tool acted on "the active window": the preview resolved whatever had focus, element
numbers were honoured only while the window read last was still in front, and execution failed with
"the active window changed" if focus moved between the preview and the action. Keyboard and mouse
fallbacks brought the target to the front and left it there.

That made the assistant unusable alongside the user. In one session the user asked it to skip a
Spotify track, then switched to Firefox while the action was pending. The click either failed with
"active window changed" or, for tools that resolved the window again, went to Firefox. With voice
especially, the user is almost never looking at the window the assistant works in.

## Decision

**The reading names the target.** `screen.read_window` remembers the window it read along with its
numbered elements. Every `ui.*` tool acts on that window, whether or not it has focus. The broker
never asks which window is in front when choosing the target, so switching windows cannot redirect
an action. `ui.press_keys` and `ui.scroll` need a fresh reading too.

**Background windows can be read.** `screen.read_window` takes an optional `window` number from
`window.list` and reads that window where it is, without bringing it forward. Private applications
are still refused, and the SCREEN badge still lights.

**The same checks, on the planned window.** The preview and the action both re-check the planned
window: still open, same process and window class (handles can be reused), not private, not
blocked, not fullscreen without a title bar, and its title not showing a protected location. The
element is re-validated as before. Destructive previews name the window's selected items, read
through UI Automation's selection patterns so this works in the background. The assistant cursor
points at a control only where it is visible.

**Accessibility first, and give focus back.** UI Automation patterns don't need focus. Some apps
still come to the front when used through accessibility (Windows' helpers for classic controls focus
the window first, and Store apps activate themselves). When that happens and the user was in
another window and hasn't pressed a key or clicked since, the broker gives them their window back.
Windows often refuses that right after an app activates itself, so the give-back holds Alt for the
moment of the switch (the same allowance Alt+Tab uses). The Alt key-down and key-up land in
different windows, so neither app sees an Alt press.

**Borrowed focus is short and checked.** Keyboard and mouse fallbacks (`ui.press_keys`, typing into
fields without a value pattern, clicks without a pattern) wait up to 10 s for the user to pause, bring
the target forward, confirm it really is in front immediately before every send (and before every
typed character), and then give the user's window back unless they have moved on. If another window
takes over in between, the input isn't sent. The approval dialog says when a key press will bring a
background window forward.

## Consequences

- The user can keep working, gaming, or watching something while the assistant operates another
  app. A pending action is no longer interrupted by a focus change.
- Verified against real Calculator with Character Map standing in for the user's window: five
  background clicks and a background key press, Calculator's display correct, and the user's window
  back in front after each action.
- An action can take effect in a window the user can't see. The approval dialog, the result text,
  and the audit log name the window; Co-pilot still asks before every action.
- Every background action waits up to 250 ms to see whether the app took focus.
- The Alt-held give-back is a synthetic key press. It runs only when the user hasn't pressed a key or
  clicked since the action began, and only for the window the user was in.
- If a click opens a new window (a dialog), it is not pushed back: it is new interface the user may
  need to see. The assistant finds it with `window.list`.

## Alternatives considered

- **Keep following focus but tolerate changes.** Still misdirects keys and pointer fallbacks, and
  "this window" is ambiguous when the user is in the middle of switching.
- **Post window messages to background windows.** Chromium, DirectX, and raw-input apps ignore
  synthetic `WM_KEYDOWN`/`WM_LBUTTONDOWN`, and posted keys skip the app's own focus handling (see
  ARCHITECTURE 7.1).
- **Block focus changes with `LockSetForegroundWindow`.** Only the foreground process can call it,
  and the assistant's process usually isn't.
