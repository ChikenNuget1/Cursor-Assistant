# ADR 0008: Launching installed applications by Start-menu name

- Status: Accepted (asking in Operator mode superseded by [ADR 0009](0009-operator-mode-acts-without-asking.md))
- Date: 2026-12-02

## Context

Until now `app.launch` started only applications on the policy's allowlist (Notepad, Calculator,
Paint by default). After operating apps moved from an allowlist to a blocked list (ADR 0007), the
launch allowlist became the obvious gap: the assistant could operate Chrome but not open it.

Launching is a stronger capability than operating. A Start menu holds terminals, interpreters,
management consoles, uninstallers, web links, and shortcuts that pass their own arguments
(`cmd.exe /k VsDevCmd.bat`, `msiexec /x {...}`). The model must still never supply a path, a command
line, or arguments.

## Decision

**Names only, resolved by the broker.** The model sends a name. Names on the allowlist run their
policy command as before. Any other name, when `launchInstalledApplications` is on, is matched
against the Start menu's application list, which the broker reads itself from the shell's
Applications folder (`shell:AppsFolder`): exact name first, then all words as whole words in the
shortest name. Equally good matches are not guessed between, except that if exactly one of them may
be started it wins (two "Get Help" entries, one a web link).

**Judge what the entry really runs.** Windows reports each entry's shortcut target and arguments, or
for Store apps the package folder, whose manifest names the program. `ApplicationGuard.CheckInstalled`
refuses:

- programs that are blocked or private, by file name and by its words (`git-bash` contains `bash`);
- command-line programs, read from the executable's PE header (Python, Node, CLI tools);
- installers, uninstallers, and repair tools, by name, program, or shortcut arguments;
- anything named for restarting the computer or signing out;
- Store apps whose ID is blocked or whose manifest can't be read or points outside the package;
- shortcuts to anything but a local program: documents, scripts, `.msc` consoles, web links,
  network paths, and shell folders, except File Explorer and Steam games (`steam://rungameid/<n>`).

**Always ask, check again, start the entry.** Opening a Start-menu app always asks, in every mode.
Just before starting, the executor runs the check again, then opens the entry through
`shell:AppsFolder\<id>`, exactly as a Start-menu click would, so the only arguments are the ones the
installed shortcut already has.

**Close the obvious side doors.** Interpreters (`python`, `pythonw`, `py`, `pyw`, `node`), Power
Automate's host, Command Palette, PowerToys Run, and the MSYS2 shells join the default blocked list,
so they can be neither opened nor operated. Controls labelled Restart, Reboot, or Shut down become
destructive clicks.

**Old policies keep their meaning.** A policy file without `launchInstalledApplications` means
false; only the built-in defaults turn it on.

## Consequences

- "Open Chrome", "open Discord", or "open Counter-Strike" work, each after one approval.
- On the development machine 182 of 240 Start-menu entries can be opened; the 58 refused include
  every terminal, PowerShell, Settings, Windows Tools, the management consoles, uninstallers, and
  documentation links.
- Apps that need administrator rights raise Windows' UAC prompt, which only the user can answer.
- Apps with built-in terminals or macro editors (IDEs, Office) can be opened. That is the same
  GUI-equivalence gap ADR 0007 accepted for operating them; every action in them still asks.

## Alternatives considered

- **Keep the allowlist.** Safe but useless for "open Chrome" unless every user edits a protected
  policy file.
- **Resolve names with `where`/App Paths and start the program directly.** Misses Store apps, and
  starting the program bypasses the shortcut's own working directory and arguments, so the check and
  the launch could disagree.
- **Let the model pass a path or AUMID.** Turns the tool into "run anything"; rejected.
