# ADR 0003: Semantic automation first, independent overlay cursor, pointer borrowing last

- Status: Accepted
- Date: 2026-12-02

## Context

The assistant should act without seizing the user's mouse. Windows has a single system pointer:
any `SendInput` mouse action moves it. Posted window messages are ignored by many modern apps.

## Decision

1. Act through semantic interfaces wherever they exist: UI Automation patterns, application
   automation APIs, CDP for browsers, filesystem APIs for files.
2. Show intent with an independent overlay cursor that animates to the target element and pulses on
   interaction. It is purely visual and never moves the user's pointer.
3. Fall back to `SendInput` only when nothing semantic exists, by briefly borrowing the pointer while
   the user is idle (or with consent) and restoring it afterwards. Never send input into protected
   games.

## Consequences

- Most actions do not disturb the user's pointer or focus.
- Some apps (games, custom-drawn UIs) cannot be operated without pointer borrowing; those actions are
  confirmed and visible.
- The assistant cursor doubles as a transparency mechanism: the user always sees where the assistant
  is acting.
