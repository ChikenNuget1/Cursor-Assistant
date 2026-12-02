# ADR 0006: On-demand GDI capture, accessibility first

- Status: Accepted
- Date: 2026-12-02

## Context

Phase 3 lets the assistant understand what the user refers to on screen ("what does this error
mean?"). The requirements prefer semantic information over screenshots, ask for efficient and
privacy-conscious capture, and require the assistant to ask rather than guess when it cannot see.

Capture options on Windows:

| Option | Strengths | Weaknesses |
|---|---|---|
| GDI copy of the screen region | Simple, no Direct3D or WinRT plumbing, no capture border, a single frame in milliseconds; respects display affinity, so protected content comes back black | Captures what is visible, so an occluded window shows what covers it |
| Windows.Graphics.Capture | Captures occluded windows, efficient for continuous capture | Direct3D device and WinRT interop, yellow capture border (removable only with extra capability), more moving parts |
| DXGI desktop duplication | Fast continuous capture | Whole outputs only, heavier, needs GPU interop |

## Decision

- **Read before looking.** `screen.read_window` uses UI Automation to return exact text (editors,
  terminals, browsers, dialogs) without any image leaving the PC. The system prompt tells the model
  to prefer it.
- **Capture with GDI, on demand.** `screen.capture` copies the active window's on-screen region (or
  its monitor), downscales it to at most 1568 px on the long edge and 1.15 megapixels, and encodes a
  JPEG in memory. The target is always the foreground window, which is by definition visible, so
  occlusion is not a practical limitation.
- **Refuse blank frames.** A frame that is almost entirely black or a single flat colour is not sent;
  the model is told the window probably blocks capture and to ask the user.
- **Hide our own windows** with `WDA_EXCLUDEFROMCAPTURE` during each capture only, so the user's own
  screenshots and streams still show the companion.

## Consequences

- No continuous capture exists to leak or to cost GPU time while gaming.
- Games in exclusive fullscreen and DRM-protected windows yield blank frames, which are reported.
- If the assistant ever needs to see a window that is not in front, Windows.Graphics.Capture can be
  added behind the same executor.
