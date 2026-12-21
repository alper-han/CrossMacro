namespace CrossMacro.Cli;

/// <summary>Per-topic help text; every usage line comes from <see cref="CliUsage"/>.</summary>
internal static class CliHelpCatalog
{
    private const string TextExpansionNote = "\nThe --profile option edits that profile's storage without switching the active profile. Use --macro with an existing .macro file instead of replacement text. test only resolves an expansion; it never sends input or runs a macro.\n";

    public static string GetUsage(string? topic)
    {
        return string.IsNullOrWhiteSpace(topic)
            ? CliCommandCatalog.TopLevelUsageText
            : GetTopicUsage(topic);
    }

    private static string SupportedKeys() =>
        string.Join('\n', SettingsCommandService.SupportedKeys.Select(static key => $"  - {key}"));

    private static readonly IReadOnlyDictionary<string, Func<string>> TopicUsage = new Dictionary<string, Func<string>>(StringComparer.OrdinalIgnoreCase)
    {
        ["macro"] = static () =>
            CliUsage.Block(CliUsage.MacroValidate, CliUsage.MacroInfo) +
            "\nSubcommands:\n" +
            "  validate  Validate macro syntax and playback compatibility.\n" +
            "  info      Show macro metadata and event breakdown.\n\n" +
            "Try:\n" +
            "  crossmacro macro validate --help\n" +
            "  crossmacro macro info --help\n",
        ["macro.validate"] = static () =>
            CliUsage.Block(CliUsage.MacroValidate) +
            "\nDescription:\n" +
            "  Loads the macro file and runs validation checks without playback.\n\n" +
            "Examples:\n" +
            "  crossmacro macro validate ./demo.macro\n" +
            "  crossmacro macro validate ./demo.macro --json\n",
        ["macro.info"] = static () =>
            CliUsage.Block(CliUsage.MacroInfo) +
            "\nDescription:\n" +
            "  Loads the macro file and prints metadata (event count, duration, breakdown).\n\n" +
            "Examples:\n" +
            "  crossmacro macro info ./demo.macro\n" +
            "  crossmacro macro info ./demo.macro --json\n",
        ["play"] = static () =>
            CliUsage.Block(CliUsage.Play) +
            "\nOptions:\n" +
            "  --speed <value>         Playback speed (0.1..10.0)\n" +
            "  --motion-mode <mode>    Motion fidelity: precision (default) or strict-speed\n" +
            "  --motion-rate <rate>    Strict-speed cap in reports/second (60..10000)\n" +
            "  --precision-motion-rate <rate>  Precision quality cap in reports/second (60..10000)\n" +
            "  --motion-error-px <px>  Strict-speed pixel-error budget (0.25..500, default 2)\n" +
            "  --loop                  Enable loop mode (infinite if --repeat is omitted)\n" +
            "  --repeat <n>            Repeat count (> 0 implies loop mode; 0 requires --loop)\n" +
            "  --repeat-delay-ms <ms>  Delay between repeats in milliseconds (>= 0)\n" +
            "  --countdown <sec>       Countdown before start (>= 0)\n" +
            "  --timeout <sec>         Command timeout (>= 0)\n" +
            "  --dry-run               Validate only; do not send input events\n\n" +
            "Examples:\n" +
            "  crossmacro play ./demo.macro\n" +
            "  crossmacro play ./demo.macro --repeat 3 --speed 1.25\n" +
            "  crossmacro play ./demo.macro --dry-run --json\n",
        ["doctor"] = static () =>
            CliUsage.Block(CliUsage.Doctor) +
            "\nDescription:\n" +
            "  Runs environment and backend readiness checks (session, daemon, uinput, providers).\n\n" +
            "Options:\n" +
            "  --verbose  Include diagnostic details in output data.\n\n" +
            "Examples:\n" +
            "  crossmacro doctor\n" +
            "  crossmacro doctor --verbose --json\n",
        ["setup"] = static () =>
            CliUsage.Block(CliUsage.Setup) +
            "\nDescription:\n" +
            "  Grants direct input access to your user account for Flatpak or AppImage on Wayland.\n" +
            "  The command uses the same host authorization flow as the GUI Quick Setup.\n" +
            "  The grant applies to your whole user account, not only CrossMacro: every program you run can read\n" +
            "  all input devices and write to /dev/uinput until reboot; a reconnected device comes back without it.\n" +
            "  On shared or multi-user machines, prefer a daemon-backed native package.\n\n" +
            "Examples:\n" +
            "  crossmacro setup\n" +
            "  crossmacro setup --json\n",
        ["settings"] = static () =>
            CliUsage.Block(CliUsage.SettingsLines) +
            "\nSubcommands:\n" +
            "  get        Read one key or all supported keys.\n" +
            "  set        Update a single key.\n" +
            "  list-keys  List supported public keys.\n" +
            "  reset      Reset one key to its default value.\n\n" +
            "Supported Keys:\n" +
            $"{SupportedKeys()}\n\n" +
            "Try:\n" +
            "  crossmacro settings get --help\n" +
            "  crossmacro settings set --help\n",
        ["settings.get"] = static () =>
            CliUsage.Block(CliUsage.SettingsGet) +
            "\nDescription:\n" +
            "  Without <key>, prints all supported key/value pairs.\n" +
            "  With --all, explicitly prints all supported key/value pairs.\n" +
            "  With <key>, prints only that key.\n\n" +
            "Supported Keys:\n" +
            $"{SupportedKeys()}\n\n" +
            "Examples:\n" +
            "  crossmacro settings get\n" +
            "  crossmacro settings get --all --json\n" +
            "  crossmacro settings get playback.speed\n" +
            "  crossmacro settings get logging.level --json\n",
        ["settings.set"] = static () =>
            CliUsage.Block(CliUsage.SettingsSet) +
            "\nSupported Keys:\n" +
            $"{SupportedKeys()}\n\n" +
            "Value Notes:\n" +
            "  playback.speed             double\n" +
            "  playback.loop              bool (true/false/1/0/yes/no/on/off)\n" +
            "  playback.loopCount         integer >= 0\n" +
            "  playback.loopDelayMs       integer >= 0\n" +
            "  playback.countdownSeconds  integer >= 0\n" +
            "  logging.level              Debug|Information|Warning|Error\n" +
            "  recording.mouse            bool\n" +
            "  recording.keyboard         bool\n" +
            "  recording.forceRelative    bool\n" +
            "  recording.logicalRelative  bool\n" +
            "  recording.skipInitialZeroZero bool\n" +
            "  textExpansion.enabled      bool\n\n" +
            "  ui.theme                  string\n" +
            "  ui.language               string\n" +
            "  ui.trayIcon               bool\n" +
            "  ui.startMinimized         bool\n" +
            "  updates.checkForUpdates   bool\n\n" +
            "Examples:\n" +
            "  crossmacro settings set playback.speed 1.25\n" +
            "  crossmacro settings set playback.loop true\n" +
            "  crossmacro settings set logging.level Warning\n",
        ["settings.list-keys"] = static () => CliUsage.Block(CliUsage.SettingsListKeys),
        ["settings.reset"] = static () => CliUsage.Block(CliUsage.SettingsReset),
        ["profile"] = static () => CliUsage.Block(CliUsage.ProfileLines),
        ["text-expansion"] = static () => CliUsage.Block(CliUsage.TextExpansionLines) + TextExpansionNote,
        ["schedule"] = static () =>
            CliUsage.Block(CliUsage.ScheduleLines) +
            "\nSubcommands:\n" +
            "  list     List known schedule tasks.\n" +
            "  run      Trigger a schedule task by task id.\n" +
            "  add      Create an interval, one-time, or weekly schedule task.\n" +
            "  edit     Update schedule task fields.\n" +
            "  remove   Delete a schedule task.\n" +
            "  enable   Enable a schedule task.\n" +
            "  disable  Disable a schedule task.\n" +
            "  next     Show the next run time for a schedule task.\n",
        ["schedule.list"] = static () =>
            CliUsage.Block(CliUsage.ScheduleList) +
            "\nExamples:\n" +
            "  crossmacro schedule list\n" +
            "  crossmacro schedule list --json\n",
        ["schedule.run"] = static () =>
            CliUsage.Block(CliUsage.ScheduleRun) +
            "\nDescription:\n" +
            "  Executes one schedule task immediately using its id from schedule list output.\n\n" +
            "Examples:\n" +
            "  crossmacro schedule run 11111111-1111-1111-1111-111111111111\n" +
            "  crossmacro schedule run 11111111-1111-1111-1111-111111111111 --json\n",
        ["shortcut"] = static () =>
            CliUsage.Block(CliUsage.ShortcutLines) +
            "\nSubcommands:\n" +
            "  list     List known shortcut tasks.\n" +
            "  run      Trigger a shortcut task by task id.\n" +
            "  add      Create a shortcut-bound macro task.\n" +
            "  edit     Update shortcut task fields.\n" +
            "  remove   Delete a shortcut task.\n" +
            "  enable   Enable a shortcut task.\n" +
            "  disable  Disable a shortcut task.\n" +
            "  bind     Replace a shortcut task's hotkey aliases.\n\n" +
            "Modes: --on-release runs --macro once on release, with no action on press.\n" +
            "--press-release requires --release-macro on add; on edit the stored release path may be reused.\n" +
            "--release-macro alone only updates an existing press/release task. Both macro files must exist.\n" +
            "Choose one release mode, without held/loop/repeat options. --normal resets the mode.\n" +
            "Switching away from press/release clears its separate release path.\n",
        ["shortcut.list"] = static () =>
            CliUsage.Block(CliUsage.ShortcutList) +
            "\nExamples:\n" +
            "  crossmacro shortcut list\n" +
            "  crossmacro shortcut list --json\n",
        ["shortcut.run"] = static () =>
            CliUsage.Block(CliUsage.ShortcutRun) +
            "\nDescription:\n" +
            "  Executes one shortcut task immediately using its id from shortcut list output.\n\n" +
            "Examples:\n" +
            "  crossmacro shortcut run 22222222-2222-2222-2222-222222222222\n" +
            "  crossmacro shortcut run 22222222-2222-2222-2222-222222222222 --json\n",
        ["trigger"] = static () =>
            CliUsage.Block(CliUsage.TriggerLines) +
            "\nSubcommands:\n" +
            "  list     List known trigger tasks.\n" +
            "  add      Create a window-match trigger task.\n" +
            "  edit     Update trigger task fields.\n" +
            "  remove   Delete a trigger task.\n" +
            "  enable   Enable a trigger task.\n" +
            "  disable  Disable a trigger task.\n",
        ["record"] = static () =>
            CliUsage.Block(CliUsage.Record) +
            "\nOptions:\n" +
            "  --output, -o <macro-file>  Output file path (required)\n" +
            "  --mouse <bool>             Capture mouse events\n" +
            "  --keyboard <bool>          Capture keyboard events\n" +
            "  --mode <auto|absolute|relative>\n" +
            "                             Coordinate recording mode\n" +
            "  --skip-initial-zero        Do not insert initial 0,0 move for relative mode\n" +
            "  --duration <sec>           Auto-stop duration in seconds (>= 0)\n\n" +
            "Examples:\n" +
            "  crossmacro record -o ./new.macro\n" +
            "  crossmacro record -o ./new.macro --mode relative --duration 10\n",
        ["run"] = static () =>
            CliUsage.Block(CliUsage.RunLines) +
            "\nRun Steps:\n" +
            "  move abs <integer|$variable> <integer|$variable>\n" +
            "  move rel <integer|$variable> <integer|$variable>\n" +
            "  move rel-logical <integer|$variable> <integer|$variable>\n" +
            "  move rel-raw <integer|$variable> <integer|$variable>\n" +
            "  down <button> | up <button> | click <button>\n" +
            "  down current <button> | up current <button> | click current <button>\n" +
            "  scroll <up|down|left|right> [count]\n" +
            "  key down <key> | key up <key>\n" +
            "  tap <combo>\n" +
            "  delay <duration>  (for example: 20, 2.375ms, 250us)\n" +
            "  delay random <min> <max> | delay random <min>..<max>\n" +
            "  shell \"<command>\" [retries] [backoff_ms] [timeout_ms]\n" +
            "  shell capture \"<command>\" exit_var stdout_var stderr_var [retries] [backoff_ms] [timeout_ms]\n" +
            "  shell input \"<stdin text>\" \"<command>\" [retries] [backoff_ms] [timeout_ms]\n" +
            "  shell capture-input \"<stdin text>\" \"<command>\" exit_var stdout_var stderr_var [retries] [backoff_ms] [timeout_ms]\n" +
            "  set <name> <value> | set <name>=<value>\n" +
            "  inc <name> [amount] | dec <name> [amount] | mul <name> [amount] | div <name> [amount]\n" +
            "  repeat <count> { ... }\n" +
            "  if <left> <op> <right> { ... } else { ... }\n" +
            "  while <left> <op> <right> { ... }\n" +
            "  for <var> from <start> to <end> [step <n>] { ... }\n" +
            "  break | continue\n" +
            "  type <text>\n" +
            "  pixelcolor <x> <y> [var]\n" +
            "  pixelcolor rel <dx> <dy> [var]\n" +
            "  waitcolor <x> <y> <RRGGBB|$var> [timeout_ms] [result_var]\n" +
            "  pixelsearch <x1> <y1> <x2> <y2> <RRGGBB|$var> [found_var var_x var_y|var_x var_y] [timeout <ms>] [tolerance <0..255>]\n\n" +
            "  imagesearch [<x1> <y1> <x2> <y2>] <ImageName> [found_var x_var y_var] [similarity <0..1>] [matchmode auto|first|best]\n" +
            "  imageclick [<x1> <y1> <x2> <y2>] <ImageName> [found_var x_var y_var] [button left|right|middle] [timeout <ms>] [similarity <0..1>] [matchmode auto|first|best]\n" +
            "  waitimage [<x1> <y1> <x2> <y2>] <ImageName> [found_var x_var y_var] [timeout <ms>] [similarity <0..1>] [matchmode auto|first|best]\n" +
            "  window ... | clipboard ... | screenshot ...\n\n" +
            "  --asset <name> <png-path>  Load a named PNG asset for image script steps; repeatable.\n\n" +
            "Shell capture modes store exit/stdout/stderr variables; use _ to ignore a value. Capture modes do not fail on non-zero exits.\n" +
            "Shell output captured into variables is capped at 65536 characters per stream.\n" +
            "Shell steps execute arbitrary commands; only run trusted macros. Flatpak builds run them in a restricted nested sandbox without host permissions. Use $$NAME to pass $NAME to the shell.\n\n" +
            "Examples:\n" +
            "  crossmacro run --step \"move abs 500 300\" --step \"click left\" --dry-run\n" +
            "  crossmacro run move rel 100 0 delay 40 click left\n" +
            "  crossmacro run --step \"set x=640\" --step \"set y=360\" --step \"move abs $x $y\"\n" +
            "  crossmacro run --step \"repeat 3 {\" --step \"click left\" --step \"delay random 40 90\" --step \"}\"\n" +
            "  crossmacro run --step \"set i=0\" --step \"while $i < 3 {\" --step \"click left\" --step \"inc i\" --step \"}\"\n" +
            "  crossmacro run --step \"delay random 40..90\" --step \"click left\"\n" +
            "  crossmacro run --step 'shell \"notify-send done\" 1 250 5000'\n" +
            "  crossmacro run --step 'shell capture \"printf ok\" code out err'\n" +
            "  crossmacro run --step 'shell capture-input \"hello\" \"cat\" code out err'\n" +
            "  crossmacro run --step \"pixelcolor 500 300 sampled\"\n" +
            "  crossmacro run --step \"waitcolor 500 300 00FF00 5000\"\n" +
            "  crossmacro run --step 'pixelcolor 500 300 sampled' --step 'waitcolor 500 300 $sampled 5000'\n" +
            "  crossmacro run --step \"pixelsearch 0 0 1920 1080 FF0000 found_x found_y timeout 5000 tolerance 26\"\n" +
            "  crossmacro run --asset button ./button.png --step \"waitimage button found found_x found_y timeout 5000\"\n" +
            "  crossmacro run --file ./steps.txt --json\n",
        ["input"] = static () =>
            CliUsage.Block(CliUsage.InputLines) +
            "\nDescription:\n" +
            "  Executes one input primitive using the same script compiler and coordinate handling as run.\n" +
            "  Use run for variables, conditions, loops, screen reads, window operations, or multiple steps.\n\n" +
            "Examples:\n" +
            "  crossmacro move abs 500 300\n" +
            "  crossmacro click left\n" +
            "  crossmacro key down Ctrl\n" +
            "  crossmacro tap Ctrl+C\n" +
            "  crossmacro type \"hello world\"\n" +
            "  crossmacro scroll down 3\n" +
            "  crossmacro move abs 500 300 --dry-run --json\n",
        ["headless"] = static () =>
            CliUsage.Block(CliUsage.Headless, CliUsage.HeadlessFlag) +
            "\nDescription:\n" +
            "  Starts background runtime services without opening GUI.\n" +
            "  Active services: global hotkeys, scheduler, shortcuts, text expansion.\n\n" +
            "Hotkey Behavior:\n" +
            "  Recording hotkey: start/stop recording in current headless session.\n" +
            "  Playback hotkey: play/stop the last macro recorded in current headless session.\n" +
            "  Pause hotkey: pause/resume active playback.\n\n" +
            "Notes:\n" +
            "  Playback hotkey requires a macro recorded in the same headless session.\n" +
            "  Stops on Ctrl+C (exit code 130).\n",
        ["mcp"] = static () =>
            CliUsage.Block(CliUsage.Mcp) +
            "\nDescription:\n" +
            "  Starts the local stdio Model Context Protocol server.\n" +
            "  Standard output is reserved for MCP JSON-RPC messages; diagnostics use standard error.\n\n" +
            "Notes:\n" +
            "  MCP is persistent and does not acquire the GUI/headless runtime lock; multiple MCP sessions can run alongside GUI or headless.\n" +
            "  The session ends when the MCP client closes standard input or sends cancellation.\n",
        ["clipboard"] = static () =>
            CliUsage.Block(CliUsage.ClipboardLines) +
            "\nSubcommands:\n" +
            "  get   Print current clipboard text.\n" +
            "  set   Replace clipboard text from an argument or file.\n" +
            "  clear Clear clipboard text.\n",
        ["clipboard.get"] = static () => CliUsage.Block(CliUsage.ClipboardGet),
        ["clipboard.set"] = static () => CliUsage.Block(CliUsage.ClipboardSetText, CliUsage.ClipboardSetFile),
        ["clipboard.clear"] = static () => CliUsage.Block(CliUsage.ClipboardClear),
        ["window"] = static () =>
            CliUsage.Block(CliUsage.WindowLines) +
            "\nMatches for --title and --class use case-insensitive substring matching.\n",
        ["screen"] = static () =>
            CliUsage.Block(CliUsage.ScreenLines) +
            "\nColors are 6-character RGB hex values. search-color bounds are end-exclusive. Wait commands use a five-second timeout unless overridden; image commands read 8-bit PNG templates.\n",
        ["screenshot"] = static () =>
            CliUsage.Block(CliUsage.ScreenshotLines) +
            "\nCaptures a PNG image using the active screen frame provider.\n",
    };

    private static readonly string[] InputTopics = ["move", "click", "down", "up", "scroll", "key", "tap", "type", "delay"];

    private static string GetTopicUsage(string topic)
    {
        var root = topic.Split('.')[0];
        if (InputTopics.Contains(root, StringComparer.OrdinalIgnoreCase))
        {
            root = "input";
        }
        else if (string.Equals(root, "text", StringComparison.OrdinalIgnoreCase))
        {
            root = "text-expansion";
        }

        if (TopicUsage.TryGetValue(topic, out var usage) || TopicUsage.TryGetValue(root, out usage))
        {
            return usage();
        }

        return "Usage:\n  crossmacro --help\n";
    }
}
