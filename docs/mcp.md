# Complete MCP Reference

> [!NOTE]
> This is the canonical MCP protocol, policy, tool, and troubleshooting
> reference.

CrossMacro can expose its desktop automation features to a trusted local
Model Context Protocol (MCP) host. The server runs over standard input/output,
uses the permissions of the current user, and applies CrossMacro's own capability
and path policies before an action runs.

> [!CAUTION]
> An MCP host can request real keyboard, mouse, clipboard, file, window, and
> screen actions. Configure only hosts and agents you trust. Start with
> restricted mode when you only need status and macro metadata.

The server is a focused API over CrossMacro. It does not open a network listener
and is not a general-purpose remote shell or file server.

## Quick Start

Start the first connection in restricted mode:

```bash
crossmacro mcp --restricted
```

After reviewing and narrowing local policy, start the full server only when the
host needs effectful desktop automation:

```bash
crossmacro mcp
```

Configure the host with an absolute executable path and pass `mcp` as a separate
argument. The exact configuration format depends on the host. DMG installs on
macOS normally use `/Applications/CrossMacro.app/Contents/MacOS/CrossMacro.UI`;
portable Windows and Linux installs need the absolute path to the downloaded
executable.

```text
command: /absolute/path/to/crossmacro
arguments: ["mcp", "--restricted"]
```

Do not add the normal CLI `--json` option. MCP owns standard output and writes
JSON-RPC messages there.

After connecting:

1. Call `status.get` to inspect the session and available capabilities.
2. Call `help.get` for safe usage guidance.
3. Use `tools/list` as the authoritative schema for the installed version.
4. Prefer a dedicated tool over `command.execute`.

## Protocol And Runtime

- Transport is local stdio only. CrossMacro does not expose an HTTP listener or remote MCP transport.
- Standard output contains MCP JSON-RPC only. Send diagnostics to standard error or normal log files.
- Tool names in this document are exact, case-sensitive MCP names. They are not prefixed with `crossmacro.`.
- The server supports MCP tools. It does not currently implement Resources,
  Prompts, Sampling, Roots, Tasks, or MCP Apps.
- The server stops when its client closes standard input or cancels the process.
- MCP does not acquire the GUI/headless startup lock. Multiple MCP processes may run, and they may run alongside GUI or headless mode.
- That startup separation is not cross-process coordination. Concurrent MCP, GUI, and headless processes can still contend for input, clipboard ownership, settings, profiles, and scheduled tasks.
- A desktop session is still required. MCP is not a display-less server mode.

The runtime `tools/list` response is authoritative for the installed version's
complete JSON schemas, required arguments, optional arguments, and annotations.

## Security Model

Starting the server gives it the normal permissions of the user account that started it. Treat any configured host and repository configuration as trusted local code.

CrossMacro applies capability, path, command, platform, size, timeout, and operation checks. Denied calls are written to the CrossMacro log without request payloads. Host approval UI is additional host behavior; it is not a replacement for the CrossMacro policy.

### Default Policy

These persisted capabilities default to enabled:

`mcp.macroRead`, `mcp.screenRead`, `mcp.clipboardRead`,
`mcp.clipboardWrite`, `mcp.inputAutomation`, `mcp.recording`,
`mcp.windowRead`, `mcp.windowControl`, `mcp.fileRead`, `mcp.settingsRead`,
`mcp.profileManage`, and `mcp.textExpansionRead`.

These capabilities default to **disabled** and must be enabled explicitly:

`mcp.commandExecute`, `mcp.shellExecute`, `mcp.fileWrite`,
`mcp.settingsWrite`, `mcp.textExpansionWrite`, and `mcp.taskManage`. The last
two let an MCP client create persistent text expansions, schedules, shortcuts,
and triggers that keep acting after the session ends.

Even an enabled file capability cannot touch any path until a root is configured
for its path class (see [Paths And Shell Steps](#paths-and-shell-steps)).

Settings that are already stored in the settings file keep their stored value;
only keys that are absent take these defaults. Inspect your installation with
`crossmacro settings get --all --json` after upgrading. `status.get` reports
`enabledCapabilities`, `availableTools` (tools whose capabilities are enabled),
and `pathRoots` (which path classes have a configured root); `help.get` marks
each tool as enabled or disabled.

Tool-specific checks, such as argument parsing, path authorization, platform
support, and operation limits, run when the tool handles the request and can
still reject it. There is no interactive approval step: an effectful call runs as
soon as its capability policy passes.

An MCP session can read supported settings, but cannot set or reset `mcp.*` security settings. Change those local-policy settings through the GUI or the local CLI instead.

### Enabling Capabilities

Enable only what the host needs, and configure the roots it may use:

```bash
crossmacro settings set mcp.paths.macroRead /home/user/macros
crossmacro settings set mcp.paths.macroWrite /home/user/macros
crossmacro settings set mcp.fileWrite true
crossmacro settings set mcp.commandExecute true
```

Disable capabilities that are enabled by default but not needed, for example
`crossmacro settings set mcp.inputAutomation false`. Review
`crossmacro settings get --all --json` before starting a server for a host.

### Restricted Mode

`crossmacro mcp --restricted` permits status reads and, when `mcp.macroRead` is
enabled and a macro-read root is configured, macro metadata reads. It denies
screen, clipboard, window, file, command, input, recording, settings, profile,
text-expansion, and task operations for that process, whatever the settings say.

### Paths And Shell Steps

File-backed operations require absolute regular paths. Path traversal and
symbolic-link/reparse-point paths are rejected where applicable.

Each path class is constrained to semicolon-separated absolute roots. **File
access is denied until a root is configured for its class**; the error names
the setting to configure. The path classes are:

```text
mcp.paths.macroRead
mcp.paths.macroWrite
mcp.paths.imageRead
mcp.paths.imageWrite
mcp.paths.fileRead
mcp.paths.fileWrite
```

Every configured root must exist, be a directory, and contain no symbolic
link/reparse point. Invalid configured roots are ignored; if a path class has a
non-empty setting but no valid roots remain, all paths in that class are denied.

For example:

```bash
crossmacro settings set mcp.paths.macroRead /home/user/macros
crossmacro settings set mcp.paths.macroWrite /home/user/macros
crossmacro settings set mcp.paths.imageRead /home/user/images
```

`command.execute` accepts a CrossMacro command token and an argument array, not a
shell command string. Inline `run` DSL shell steps require `mcp.shellExecute`.
Any `run --file` or MCP `stepFilePath` also requires `FileRead` and
`ShellExecute`, even when the file does not contain a shell step.
MCP adds no separate shell sandbox: native and AppImage builds use the normal
user shell, while Flatpak keeps CrossMacro's stricter, network-disabled nested
sandbox. Do not grant this capability to an untrusted agent.

These checks are repeated at execution time for the script itself. Whatever file
it came from (a `.macro` file played by MCP, a step file, or a stored schedule,
shortcut or trigger task), a `shell` step needs `mcp.shellExecute`,
`clipboard get` and `clipboard capture` need `ClipboardRead`, `clipboard set` and
`screenshot ... clipboard` need `ClipboardWrite`, and `screenshot output <path>`
needs `FileWrite` plus a path under `mcp.paths.imageWrite`. A denied step fails
the run before the effect happens.

## Tool Catalog

All tools return structured content. For exact request and response schemas, use the server's `tools/list` result. The tables below summarize the stable v1 surface. **Read** tools do not intentionally mutate CrossMacro or the desktop; **effectful** tools require the capability policy described above.

### Server And Settings

| Tool | Access | Required policy | Primary input | Purpose |
| --- | --- | --- | --- | --- |
| `status.get` | Read | `StatusRead` | None | Returns runtime, session, active-profile, capability, policy, and active-operation status. |
| `help.get` | Read | `StatusRead` | None | Returns safe usage guidance and the currently enabled tool catalog. |
| `setup.status` | Read | `StatusRead` | None | Reports whether temporary input setup applies to the current package and session. |
| `daemon.status` | Read | `StatusRead` | None | Returns bounded Linux daemon handshake and socket diagnostics; unavailable off Linux. |
| `settings.get` | Read | `SettingsRead` | Optional `key` or `all: true` | Reads supported settings; sensitive values are redacted. |
| `settings.list_keys` | Read | `SettingsRead` | None | Lists supported settings keys. |
| `settings.set` | Effectful | `SettingsWrite` | `key`, `value` | Updates one supported non-`mcp.*` setting. |
| `settings.reset` | Effectful | `SettingsWrite` | `key` | Restores one supported non-`mcp.*` setting to its default. |

### Profiles And Text Expansions

| Tool | Access | Required policy | Primary input | Purpose |
| --- | --- | --- | --- | --- |
| `profile.list` | Read | `ProfileManage` | None | Lists profiles and the active profile. |
| `profile.current` | Read | `ProfileManage` | None | Returns the active profile. |
| `profile.create` | Effectful | `ProfileManage` | `name` | Creates a profile. |
| `profile.switch` | Effectful | `ProfileManage` | `profile` | Switches the active profile. |
| `profile.rename` | Effectful | `ProfileManage` | `profile`, `newName` | Renames a profile. |
| `profile.delete` | Effectful | `ProfileManage` | `profile`; optional `force` | Deletes a profile. |
| `text_expansion.list` | Read | `TextExpansionRead` | Optional `profile` | Lists text expansions. |
| `text_expansion.test` | Read | `TextExpansionRead` | `trigger`; optional `profile` | Resolves an expansion without sending input or running a macro. |
| `text_expansion.add` | Effectful | `TextExpansionWrite`; additional checks for macros below | `trigger`, either `replacement` or absolute `macroPath`; optional `profile` | Adds an expansion. Insertion options apply only to replacement text. |
| `text_expansion.remove` | Effectful | `TextExpansionWrite` | `trigger`; optional `profile` | Removes an expansion. |
| `text_expansion.enable` | Effectful | `TextExpansionWrite`; additional checks for macros below | `trigger`; optional `profile` | Enables an expansion after checking any stored macro path. |
| `text_expansion.disable` | Effectful | `TextExpansionWrite` | `trigger`; optional `profile` | Disables an expansion. |

For example, call `text_expansion.add` with
`{"trigger":":job","macroPath":"/home/user/macros/job.macro"}` to run a saved
macro when you type `:job`. Adding or enabling a macro expansion also requires
`InputAutomation`, `MacroRead`, and an existing `.macro` file under an allowed
`mcp.paths.macroRead` root. These checks apply to `command.execute` too.
`text_expansion.list` and `text_expansion.test` return an empty `macroFilePath`
for macro entries when `MacroRead` is disabled or the path is not allowed.

### Schedules, Shortcuts, And Triggers

| Tool | Access | Required policy | Primary input | Purpose |
| --- | --- | --- | --- | --- |
| `schedule.list` | Read | `TaskManage` | None | Lists schedule tasks. |
| `schedule.next` | Read | `TaskManage` | `taskId` | Returns the next run time for a schedule. |
| `schedule.run` | Effectful | `TaskManage`, `InputAutomation`, `MacroRead` | `taskId` | Runs a schedule task after checking its stored macro path. |
| `schedule.add` | Effectful | `TaskManage`, `InputAutomation`, `MacroRead` | `name`, absolute `macroPath` | Adds a schedule; interval, time, and enablement fields are optional. |
| `schedule.edit` | Effectful | `TaskManage`, `InputAutomation`, `MacroRead` | `taskId` | Updates supplied schedule fields. |
| `schedule.remove` | Effectful | `TaskManage` | `taskId` | Removes a schedule. |
| `schedule.enable` | Effectful | `TaskManage`, `InputAutomation`, `MacroRead` | `taskId` | Enables a schedule after checking its stored macro path. |
| `schedule.disable` | Effectful | `TaskManage` | `taskId` | Disables a schedule. |
| `shortcut.list` | Read | `TaskManage` | None | Lists shortcut tasks. |
| `shortcut.run` | Effectful | `TaskManage`, `InputAutomation`, `MacroRead` | `taskId` | Runs a shortcut task after checking its stored macro path. |
| `shortcut.add` | Effectful | `TaskManage`, `InputAutomation`, `MacroRead` | `name`, absolute `macroPath`, non-empty `hotkeys[]` | Adds a shortcut with one or more exact trigger chords; playback and window-rule fields are optional. |
| `shortcut.edit` | Effectful | `TaskManage`, `InputAutomation`, `MacroRead` | `taskId` | Updates supplied shortcut fields. |
| `shortcut.remove` | Effectful | `TaskManage` | `taskId` | Removes a shortcut. |
| `shortcut.enable` | Effectful | `TaskManage`, `InputAutomation`, `MacroRead` | `taskId` | Enables a shortcut after checking its stored macro path. |
| `shortcut.disable` | Effectful | `TaskManage` | `taskId` | Disables a shortcut. |
| `shortcut.bind` | Effectful | `TaskManage` | `taskId`, non-empty `hotkeys[]` | Replaces the complete shortcut trigger list. |
| `trigger.list` | Read | `TaskManage` | None | Lists trigger tasks. |
| `trigger.add` | Effectful | `TaskManage`, `InputAutomation`; `MacroRead` for `RunMacro` | `name`, `field`, `value` | Adds a trigger; match, action, macro, and timing fields are optional. |
| `trigger.edit` | Effectful | `TaskManage`, `InputAutomation`; `MacroRead` for `RunMacro` | `taskId` | Updates supplied trigger fields. |
| `trigger.remove` | Effectful | `TaskManage` | `taskId` | Removes a trigger. |
| `trigger.enable` | Effectful | `TaskManage`, `InputAutomation`; `MacroRead` for `RunMacro` | `taskId` | Enables a trigger. |
| `trigger.disable` | Effectful | `TaskManage` | `taskId` | Disables a trigger. |

Shortcut mutation rules: `add` and `bind` require a non-empty `hotkeys` array. `edit` preserves the existing list when `hotkeys` is omitted and replaces it when supplied; an empty supplied list is invalid. Returned shortcut task objects expose canonical `hotkeys` arrays, and `Space`, `Shift+Space`, and `Ctrl+Space` remain exact distinct chords.

For `shortcut.add` and `shortcut.edit`, set `runOnRelease: true` to run the
primary `macroPath` once on release and do nothing on press. Use
`runOnPressAndRelease: true` with `releaseMacroFilePath` instead for separate
press and release macros. Neither mode accepts held, loop, or repeat options.
Omit mode fields to keep the current mode on edit, or set `runOnRelease: false`
to return to normal playback. `shortcut.run` runs an on-release task immediately.

### Automation, Command Compatibility, And Macros

| Tool | Access | Required policy | Primary input | Purpose |
| --- | --- | --- | --- | --- |
| `automation.start` | Effectful | Depends on `kind` | `kind` | Starts one bounded `play`, `run`, or `record` operation and returns an opaque operation ID. |
| `automation.get` | Read | `StatusRead` | `operationId` | Returns operation state and a redacted final outcome. |
| `automation.stop` | Effectful | Any of `InputAutomation`, `Recording`, `CommandExecute` | `operationId` | Requests cancellation. Repeated calls are safe. |
| `command.execute` | Effectful | `CommandExecute` plus command-specific policy | `command`, optional `arguments` array | Runs one permitted CLI command token with structured arguments. |
| `macro.list` | Read | `MacroRead` | Absolute `directoryPath` | Lists up to 100 direct `.macro` files. |
| `macro.inspect` | Read | `MacroRead` | Absolute `macroPath` | Returns macro metadata and validation diagnostics without macro events or embedded assets. |
| `macro.validate` | Read | `MacroRead` | Absolute `macroPath` | Validates a macro without playing it. |

`automation.start` requirements by `kind`:

- `play`: absolute `macroPath`, `MacroRead`, and `InputAutomation`.
- `run`: `steps` or `stepFilePath`, `CommandExecute`, and `InputAutomation`; named
    image assets (`imageAssets`, names matching `[A-Za-z_][A-Za-z0-9_]*`, the same
    rule as CLI `--asset`) receive further path and capability checks. `stepFilePath`
    additionally requires `FileRead`, an authorized file-read path, and
    `ShellExecute`.
- `record`: absolute `outputPath`, `Recording`, and `FileWrite`.

`command.execute` with `play`, `run`, or `record` enforces exactly the same
capabilities as the matching `automation.start` kind.

`command.execute` accepts only these command tokens:

```text
macro, play, doctor, settings, profile, text-expansion, text, schedule,
shortcut, trigger, record, run, move, click, down, up, scroll, key, tap,
type, delay, clipboard, window, screen, screenshot
```

It rejects recursive `mcp` hosting, GUI/headless lifecycle commands, setup and quick-setup commands, privilege-elevation paths, blocked display-startup options, path-like command tokens, oversized arguments, and arbitrary process execution. Use a dedicated tool whenever one exists.

### Clipboard, Windows, Screen, And Images

| Tool | Access | Required policy | Primary input | Purpose |
| --- | --- | --- | --- | --- |
| `clipboard.get_text` | Read | `ClipboardRead` | None | Reads text clipboard content, up to 65,536 characters. |
| `clipboard.set_text` | Effectful | `ClipboardWrite` | `text` | Writes text clipboard content without echoing it. |
| `clipboard.get_image` | Read | `ClipboardRead` | Optional `includeImage` | Reads a PNG clipboard image when the runtime supports it. |
| `clipboard.set_image` | Effectful | `ClipboardWrite`, `FileRead` | Absolute PNG `imagePath` | Validates and writes a PNG image to the clipboard. |
| `window.query` | Read | `WindowRead` | `mode` | Reads active, listed, searched, or waited-for window state. |
| `window.control` | Effectful | `WindowControl` | `action` | Focuses, closes, moves, resizes, or changes supported workspace/window state. |
| `screen.read` | Read | `ScreenRead` | `mode`, `x`, `y` | Reads a pixel or performs bounded color wait/search operations. |
| `cursor.position` | Read | `ScreenRead` | None | Reads logical global cursor coordinates without moving the pointer. |
| `screen.find_image` | Read | `ScreenRead`, `FileRead` | Absolute PNG `imagePath` | Searches a bounded screen region for an image. |
| `image.read` | Read | `FileRead` | Absolute PNG `imagePath` | Validates a PNG and optionally returns MCP image content. |
| `screenshot.capture` | Effectful | `ScreenRead`; optional `FileWrite` or `ClipboardWrite` | At least one destination | Captures a full screen or bounded region inline, to a PNG path, or to the image clipboard. |

## Calling Rules And Results

Prefer dedicated tools over `command.execute`. Send only the arguments defined by the live schema and preserve returned identifiers exactly.

For effectful work:

1. Read current status with `status.get` when desktop availability matters.
2. Use a dedicated tool with the narrowest capability.
3. For play, run, or recording, retain the returned `operationId`.
4. Poll `automation.get` until the operation reaches a terminal state.
5. Use `automation.stop` only to request cancellation; it is safe to repeat.

CrossMacro application failures are structured results. Inspect the returned `outcome.success`, `outcome.exitCode`, `outcome.message`, warnings, and errors. Effectful failures can also set the MCP call result's `isError` flag. Do not assume that a successful JSON-RPC exchange means that the requested desktop action completed.

If a script step is denied during `play` or `run`, `automation.get` reports
`operation.state: "failed"`. Check `operation.outcome.errors[0].code` for
`capability_denied` (a required capability is disabled) or `path_not_allowed`
(the screenshot destination is not allowed). `schedule.run` and `shortcut.run`
report the same codes directly in `outcome.errors[0].code`, including through
`command.execute`. The denial does not include the script, path, or exception text.

## Limits And Data Handling

- Macro lists and window lists return at most 100 entries.
- Text clipboard reads and writes are capped at 65,536 characters.
- PNG files and clipboard images are capped at 48 MiB.
- Inline PNG image content is returned only when explicitly requested and is capped at 8 MiB.
- Screen regions are capped at 16,777,216 pixels.
- Window and screen waits default to 5 seconds and are capped at 30 seconds.
- Automation countdown, timeout, recording duration, and repeat delay are capped at one hour.
  Larger values are rejected, in `automation.start` and in the `--timeout` and
  `--duration` options of `command.execute`; a CLI `--timeout 0` (unlimited) runs
  with the one-hour limit.
- Inline run automation accepts at most 100 steps, 16,384 characters per step,
  and 262,144 characters in total. A `stepFilePath` uses the CLI file loader:
  the file is limited to 16 MiB, 100,000 lines/steps, and 256 KiB per line.
- `command.execute` accepts at most 128 arguments, 16,384 characters per argument, and 262,144 characters in total.
- One play, run, or record operation can be active per MCP process. At most 32 completed operation snapshots are retained.
- Automation snapshots do not retain original paths, run steps, recording paths, shell output, clipboard writes, image bytes, or backend exception details.

## Platform Behavior

Tool discovery only confirms that the server started. It does not prove that a desktop provider or permission is available.

| Area | Linux | Windows | macOS |
| --- | --- | --- | --- |
| Input automation | Depends on compositor, provider, daemon/direct device access, and permissions. | Depends on an active desktop session. | Uses the Accessibility approval flow. |
| Window tools | Depends on the active compositor/provider. | Depends on an active desktop session and target-window support. | Requires Accessibility for the window backend. |
| Screen tools | Depends on X11/Wayland provider, portal, PipeWire, and session. | Depends on capture/session permissions. | Requires Screen Recording permission. |
| PNG clipboard read | Currently unavailable in the MCP adapter. | Supports native PNG clipboard formats. | Supports native PNG clipboard formats. |

On Linux, portal capture, native X11 capture, Wayland capture, input injection, daemon IPC, `/dev/input`, and `/dev/uinput` are independent capabilities. Use the same desktop session to run:

```bash
crossmacro doctor --json --verbose
```

## Troubleshooting

- **No tools appear:** confirm that the host launches the absolute executable with `mcp` as a separate argument; inspect standard error for startup errors.
- **Protocol output is invalid:** remove wrappers or banners that write to standard output.
- **A tool returns `environment_error`:** inspect `status.get`, then diagnose the active desktop session, provider, permissions, and package channel.
- **A path is rejected:** use an absolute regular path with the expected file extension; review the configured MCP roots.
- **An effectful tool is denied:** check its capability setting and, for file access, the configured MCP path roots.
- **Automation will not start:** check whether another automation operation is active and whether input or recording preflight has failed.
