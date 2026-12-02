# ADR 0005: Local push-to-talk voice pipeline

- Status: Accepted
- Date: 2026-12-02

## Context

Voice is a primary input, often used while a game or editor has focus. The user wanted the fastest
practical speech recognition, and asked which option is faster. The development machine has an AMD
Radeon RX 9060 XT (no CUDA), a 6-core Ryzen CPU, and 16 GB RAM.

Options for speech-to-text, measured from releasing the key to having text:

| Option | Latency | Privacy | Cost |
|---|---|---|---|
| Streaming cloud STT | Fastest | Audio leaves the PC | Paid |
| Local Whisper small on GPU (Vulkan) | ~0.7 s for 4.5 s of speech, measured | Audio stays local | Free; ~488 MB download, ~0.7 GB RAM |
| DeepSeek speech recognition | Whole-clip upload, no streaming | Audio sent to DeepSeek | Paid |
| Windows online dictation | Streams | Audio sent to Microsoft | Free; weaker on proper nouns |

## Decision

- **Push-to-talk** through Raw Input (`RIDEV_INPUTSINK`): works while other apps have focus; no hooks
  or injection, and the key still reaches the focused app. Default key Right Ctrl.
- **Speech-to-text:** Whisper small (multilingual) via Whisper.net with the Vulkan runtime first and
  CPU fallback. The model is downloaded on request and checked against a pinned SHA-256 and size.
  The app warms the model up with one silent inference at start, because the first GPU inference
  compiles kernels and takes several seconds.
- **Text-to-speech:** Windows voices through `System.Speech`, fed one sentence at a time as the reply
  streams, so speech starts before the reply is finished.
- **Interruption:** pressing the key again stops speech and cancels the turn (barge-in); a short
  local command list ("stop", "never mind", ...) is handled without the AI.
- Spoken replies are used only for questions asked by voice, and can be turned off.

## Consequences

- Speech never leaves the machine, and voice works offline (the AI reply still needs the provider).
- About 0.7 GB of RAM is held while the model is loaded; unloading after disuse is planned.
- Windows voices sound synthetic; `ITextToSpeech`-style swapping to a neural or cloud voice remains
  possible because speech output is isolated in the Voice library.
