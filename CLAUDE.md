# Working in this repository

Cursor Assistant: a Windows desktop AI companion (C# / .NET 10 / WPF). Read `docs/ARCHITECTURE.md`
and `docs/SECURITY.md` before changing anything in `src/CursorAssistant.Security` or adding a tool.

## Git workflow

- Never commit or push directly to `main`. Create a branch for every change
  (`feature/<topic>`, `fix/<topic>`, `docs/<topic>`), commit there, and merge through a pull request.
- Keep commits focused, with conventional prefixes (`feat:`, `fix:`, `docs:`, `test:`, `chore:`).
- Push only when asked.

## Commands

```powershell
dotnet build CursorAssistant.slnx
dotnet test CursorAssistant.slnx
dotnet run --project src/CursorAssistant.App -- --demo
```

Warnings are errors. The WPF project strips `System.IO` from implicit usings; add `using System.IO;`
where needed.

## Security invariants (do not break)

- Every agent action goes through `ActionGateway`; executors only receive `ValidatedAction`.
- Tools are compiled into `ToolCatalog`. Never add a tool that reads or changes modes, policy,
  permissions, the tool list, model/provider settings, updates, logs, or the emergency stop.
- `ModeController.SetByUser` and `EmergencyStop.ResumeByUser` are called only from trusted UI
  (companion menu, tray, settings), never from anything reachable by the agent.
- Policy loading may only fail towards less authority (safe mode = Companion only).
- Resource arguments are canonicalized by their guard before any check; executors use the canonical
  value, never the raw text.
- Security changes need tests in `tests/CursorAssistant.Tests/Security`.
- `CursorAssistant.Agent` references only `Core`. Never give it provider SDKs, file access, UI, or a
  new pipe message type that carries authority; the protocol in `Core/Agent/AgentProtocol.cs` is the
  whole vocabulary.
- The system prompt, provider settings, and API keys live in the broker (`Broker/ModelGateway.cs`,
  `SystemPrompt.md`, Credential Manager). Keys are never logged, audited, or sent to the agent.
- Never log conversation text or transcripts in `AppLog`.

## Testing notes

- `AgentSandboxTests` launch the real agent executable in the real sandbox.
- `WhisperIntegrationTests` run only when the speech model is installed in
  `%LOCALAPPDATA%\CursorAssistant\models`.
- Vision tests capture a small region of the real screen into memory, read an off-screen WPF test
  window through UI Automation, and briefly show a 120 px magenta square in the top-left corner to
  prove capture exclusion works.
- Observation tools must go through `ScreenObservation` (target resolution, private-app refusal,
  SCREEN badge, own-window exclusion). Never write captures or window text to disk or logs.
- Interaction executors derive from `WindowActionExecutor` (preview, blocked-list check,
  protected-window and fullscreen checks, always-ask for apps that can run commands, element
  re-validation). They act on the window `InteractionSession` read last, never on whatever has
  focus; re-check it with `ScreenObservation.Recheck` (ADR 0010). Never send input without
  `InputInjector.WaitForIdleAsync` and a `FocusLease` from `BorrowFocusAsync`, check
  `FocusLease.StillInFront` right before every send, never type before `UiActions.TryFocus` confirms
  focus, and never make the Allow button in `ConfirmationWindow` invokable through UI Automation.
  The only other synthetic input is `WindowActivator.GiveBack`'s Alt hold, for returning focus to the
  user's own window.
- `app.launch` never hands the model's text to Windows: names are matched against the Start menu
  (`InstalledApps`, `InstalledApplicationMatcher`) and the entry must pass
  `ApplicationGuard.CheckInstalled`, which the executor runs again right before starting it.
- `InteractionEndToEndTests` drive real Calculator and run only with `CURSOR_ASSISTANT_E2E=1`
  (Calculator and Character Map must be closed first, and the keyboard and mouse left alone while
  they run: the background test checks the user's window stays in front); so does the end-to-end test in `LaunchApplicationTests`, whose
  other tests read this PC's real Start menu. Desktop UI tests share the non-parallel
  `DesktopUiCollection`.
- Research tools never take an address from the model: sources are numbered by `ResearchSession`
  and referred to by number (ADR 0011). Pages are read through Tavily's extract endpoint, never
  fetched from this PC. The research panel must never activate (`WS_EX_NOACTIVATE`, `ShowActivated`
  false, `SWP_NOACTIVATE`), and its WebView2 preview checks every navigation and subresource with
  `PreviewRules`. `ResearchPanelFocusTests` (E2E) shows it with Character Map in front and fails if
  any app or WebView2 window comes to the front; it needs the network, and it can only check that
  Character Map stays in front when nobody touches the keyboard or mouse.
- Settings files are sealed (`SettingsSeal`); write them only through their stores.
- Credential Manager on the development machine refuses all writes (Win32 error 8; it is full of
  Xbox `XblGrts` tokens). The credential test reports that instead of failing, and the app falls
  back to `ProtectedFileSecretStore` (DPAPI files).
