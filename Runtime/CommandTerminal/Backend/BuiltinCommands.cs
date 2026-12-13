namespace WallstopStudios.DxCommandTerminal.Backend
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Text;
    using Attributes;
    using Helper;
    using Themes;
    using UI;
    using UnityEngine;

    // ReSharper disable once UnusedType.Global
    public static partial class BuiltInCommands
    {
        /*
            The one refusal a failed clipboard copy reports, verbatim here so
            the fixtures can gate on the exact logged line (log-echo contract:
            a gate that matches the log matches the full string, never a
            prefix - a prefix never fires and the environment ignore it gates
            silently dies).
         */
        internal const string ClipboardRefusalMessage = "The platform did not keep the text. tvOS has no clipboard, and a browser clipboard may refuse without a user gesture.";

        private const string BulkSeparator = "    ";

        private const int AverageThemeNameCapacity = 24;

        private const int AverageFontNameCapacity = 32;

        /*
            What separates two copied lines. `Environment.NewLine` because that
            is what the log itself uses to join a stack trace, and a developer
            pasting a log is pasting a log.
         */
        private static readonly string LogCopySeparator = Environment.NewLine;

        private static readonly StringBuilder StringBuilder = new();

        /*
            The window `trace` and `copy-log` read, sized to the log buffer's
            capacity and reused. Per-thread: CommandShell.RunCommand is
            public, and the log buffer is reachable from a thread the caller
            chose, so two threads reading the log must not write into one
            array. A thread's first use allocates its own; with domain reload
            disabled it keeps it across Play Mode sessions, which is one array
            per thread that ever read the log.
         */
        [ThreadStatic]
        private static LogItem[] LogWindow;

        [RegisterCommand(isDefault: true, Name = "list-themes", Help = "Lists all currently available themes", Tier = CommandTier.Player)]
        public static void CommandListThemes()
        {
            TerminalUI terminal = TerminalUI.Instance;
            if (terminal == null)
            {
                Terminal.Log(TerminalLogType.Warning, "No Terminal UI found.");
                return;
            }

            if (terminal._themePack == null)
            {
                Terminal.Log(TerminalLogType.Warning, "No theme pack found.");
                return;
            }

            List<string> themeNames = terminal._themePack._themeNames;
            using CachedStringBuilder.Scope themes = new(themeNames.Count * AverageThemeNameCapacity);
            bool firstTheme = true;
            foreach (string themeName in themeNames)
            {
                if (!firstTheme)
                {
                    themes.Builder.Append(BulkSeparator);
                }

                themes.Builder.Append(ThemeNameHelper.GetFriendlyThemeName(themeName));
                firstTheme = false;
            }

            Terminal.Log(TerminalLogType.Message, themes.Builder.ToString());
        }

        [RegisterCommand(isDefault: true, Name = "list-fonts", Help = "Lists all currently available fonts", Tier = CommandTier.Player)]
        public static void CommandListFonts()
        {
            TerminalUI terminal = TerminalUI.Instance;
            if (terminal == null)
            {
                Terminal.Log(TerminalLogType.Warning, "No Terminal UI found.");
                return;
            }

            if (terminal._fontPack == null)
            {
                Terminal.Log(TerminalLogType.Warning, "No font pack found.");
                return;
            }

            List<Font> fonts = terminal._fontPack._fonts;
            using CachedStringBuilder.Scope fontNames = new(fonts.Count * AverageFontNameCapacity);
            bool firstFont = true;
            foreach (Font font in fonts)
            {
                if (font == null)
                {
                    continue;
                }

                if (!firstFont)
                {
                    fontNames.Builder.Append(BulkSeparator);
                }

                fontNames.Builder.Append(font.name);
                firstFont = false;
            }

            Terminal.Log(TerminalLogType.Message, fontNames.Builder.ToString());
        }

        [RegisterCommand(isDefault: true, Name = "set-theme", Help = "Sets the current Terminal UI theme", Tier = CommandTier.Player)]
        public static void CommandSetTheme(string theme)
        {
            TerminalUI terminal = TerminalUI.Instance;
            if (terminal == null)
            {
                Terminal.Log(TerminalLogType.Warning, "No Terminal UI found.");
                return;
            }

            string friendlyThemeName = ThemeNameHelper.GetFriendlyThemeName(theme);

            if (string.Equals(friendlyThemeName, terminal.CurrentFriendlyTheme, StringComparison.OrdinalIgnoreCase))
            {
                Terminal.Log(TerminalLogType.Message, $"Theme '{theme}' is already set.");
                return;
            }

            int newThemeIndex = -1;
            foreach (string themeName in ThemeNameHelper.GetPossibleThemeNames(theme))
            {
                newThemeIndex = terminal._themePack._themeNames.FindIndex(existingTheme =>
                {
                    return string.Equals(existingTheme, themeName, StringComparison.OrdinalIgnoreCase);
                });
                if (0 <= newThemeIndex)
                {
                    break;
                }
            }

            if (newThemeIndex < 0)
            {
                Terminal.Log(TerminalLogType.Warning, $"Theme '{theme}' not found.");
                return;
            }

            terminal.SetTheme(theme);
            Terminal.Log(TerminalLogType.Message, $"Theme '{theme}' set.");
        }

        [RegisterCommand(isDefault: true, Name = "get-theme", Help = "Gets the current Terminal UI theme", Tier = CommandTier.Player)]
        public static void CommandGetTheme()
        {
            TerminalUI terminal = TerminalUI.Instance;
            if (terminal == null)
            {
                Terminal.Log(TerminalLogType.Warning, "No Terminal UI found.");
                return;
            }

            Terminal.Log(TerminalLogType.Message, $"Current terminal theme is '{terminal.CurrentFriendlyTheme}'.");
        }

        [RegisterCommand(isDefault: true, Name = "get-font", Help = "Gets the current Terminal UI font", Tier = CommandTier.Player)]
        public static void CommandGetFont()
        {
            TerminalUI terminal = TerminalUI.Instance;
            if (terminal == null)
            {
                Terminal.Log(TerminalLogType.Warning, "No Terminal UI found.");
                return;
            }

            Font currentFont = terminal.CurrentFont;
            Terminal.Log(TerminalLogType.Message, $"Current terminal font is '{(currentFont == null ? "null" : currentFont.name)}'.");
        }

        [RegisterCommand(isDefault: true, Name = "set-random-theme", Help = "Sets the current Terminal UI theme to a randomly selected one")]
        public static void CommandSetRandomTheme()
        {
            TerminalUI terminal = TerminalUI.Instance;
            if (terminal == null)
            {
                Terminal.Log(TerminalLogType.Warning, "No Terminal UI found.");
                return;
            }

            string newTheme = terminal.SetRandomTheme();
            Terminal.Log(TerminalLogType.Message, $"Randomly selected and set theme to '{newTheme}'.");
        }

        [RegisterCommand(isDefault: true, Name = "set-font", Help = "Sets the current Terminal UI font", Tier = CommandTier.Player)]
        public static void CommandSetFont(string fontName)
        {
            TerminalUI terminal = TerminalUI.Instance;
            if (terminal == null)
            {
                Terminal.Log(TerminalLogType.Warning, "No Terminal UI found.");
                return;
            }

            if (terminal._fontPack == null)
            {
                Terminal.Log(TerminalLogType.Warning, "No font pack found.");
                return;
            }

            int newFontIndex = terminal._fontPack._fonts.FindIndex(font =>
            {
                return font != null && string.Equals(font.name, fontName, StringComparison.OrdinalIgnoreCase);
            });
            if (newFontIndex < 0)
            {
                Terminal.Log(TerminalLogType.Warning, $"Font '{fontName}' not found.");
                return;
            }

            Font font = terminal._fontPack._fonts[newFontIndex];

            terminal.SetFont(font);
            Terminal.Log(TerminalLogType.Message, $"Font '{font.name}' set.");
        }

        [RegisterCommand(isDefault: true, Name = "set-random-font", Help = "Sets the current Terminal UI font to a randomly selected one")]
        public static void CommandSetRandomFont()
        {
            TerminalUI terminal = TerminalUI.Instance;
            if (terminal == null)
            {
                Terminal.Log(TerminalLogType.Warning, "No Terminal UI found.");
                return;
            }

            Font font = terminal.SetRandomFont();
            if (font == null)
            {
                Terminal.Log(TerminalLogType.Warning, "No fonts available to select.");
                return;
            }

            Terminal.Log(TerminalLogType.Message, $"Randomly selected and set font to '{font.name}'.");
        }

        [RegisterCommand(isDefault: true, Name = "clear-console", Help = "Clear the command console", Tier = CommandTier.Player)]
        public static void CommandClearConsole()
        {
            Terminal.Buffer?.Clear();
        }

        [RegisterCommand(isDefault: true, Name = "clear-history", Help = "Clear the command console's history", AddToHistory = false)]
        public static void CommandClearHistory()
        {
            Terminal.History?.Clear();
        }

        [RegisterCommand(isDefault: true, Name = "copy-last", Help = "Copy the most recent log line to the clipboard", Tier = CommandTier.Player)]
        public static void CommandCopyLast()
        {
            CopyLogLines(1);
        }

        [RegisterCommand(isDefault: true, Name = "copy-log", Help = "Copy the last N log lines to the clipboard", Tier = CommandTier.Player)]
        public static void CommandCopyLog(string lineCount = null)
        {
            if (lineCount == null)
            {
                /* No count is every buffered line: the gesture a developer makes
                   when they want the log itself, not a slice of it. */
                CopyLogLines(int.MaxValue);
                return;
            }

            if (!new CommandArg(lineCount).TryGet(out int count))
            {
                Terminal.Log(TerminalLogType.Warning, $"Invalid line count {lineCount}.");
                return;
            }

            if (count < 1)
            {
                Terminal.Log(TerminalLogType.Warning, "Line count must be at least 1.");
                return;
            }

            CopyLogLines(count);
        }

        /*
            `find` is the answer to a log too long to read: it hides every line
            that does not hold the text, and takes the developer to the first
            one. The count it reports is the answer to "did my search hit",
            which a view showing some lines cannot give.

            The query is the arguments as one string, so a quoted argument
            reaches the search whole - the same rule `log` follows, and the
            reason `find "two words"` searches for two words.
         */
        [RegisterCommand(isDefault: true, Name = "find", Help = "Show only the log lines that contain the text, then the next match on a repeat", Tier = CommandTier.Player)]
        public static void CommandFind(params string[] query)
        {
            TerminalUI terminal = TerminalUI.Instance;
            if (terminal == null)
            {
                Terminal.Log(TerminalLogType.Warning, "No Terminal UI found.");
                return;
            }

            if (query.Length == 0)
            {
                terminal.StepLogFilter(forward: true);
                return;
            }

            terminal.SetLogFilter(JoinArguments(query));
        }

        [RegisterCommand(isDefault: true, Name = "clear-filter", Help = "Show every log line again, dropping a find", Tier = CommandTier.Player)]
        public static void CommandClearFilter()
        {
            TerminalUI terminal = TerminalUI.Instance;
            if (terminal == null)
            {
                Terminal.Log(TerminalLogType.Warning, "No Terminal UI found.");
                return;
            }

            terminal.ClearLogFilter();
        }

        [RegisterCommand(isDefault: true, Name = "help", Help = "Display help information about a command", Tier = CommandTier.Player)]
        public static void CommandHelp(string command = null)
        {
            CommandShell shell = Terminal.Shell;
            if (shell == null)
            {
                return;
            }

            if (command == null)
            {
                foreach (KeyValuePair<string, CommandInfo> entry in shell.Commands)
                {
                    Terminal.Log($"{entry.Key.ToUpperInvariant(), -16}: {entry.Value.help}");
                }
                return;
            }

            string normalized = CommandShell.NormalizeCommandName(command);
            shell.EnsureAutoCommandsRegistered();
            if (!shell.TryGetCommand(normalized, out CommandInfo info))
            {
                shell.IssueErrorMessage($"Command {command} could not be found.");
                return;
            }

            CommandHelpCard card = CommandHelpCard.Create(normalized, info, shell);
            Terminal.Buffer?.HandleHelpCard(card);
        }

        [RegisterCommand(isDefault: true, Name = "time", Help = "Time the execution of a command", MinArgCount = 1)]
        public static void CommandTime(CommandArg[] args)
        {
            CommandShell shell = Terminal.Shell;
            if (shell == null)
            {
                return;
            }

            /*
                The parsed arguments, not a flattened string re-tokenized. A
                join of `contents` with single spaces drops `startQuote` and
                `endQuote`, so `time set-variable greet "two words"` re-entered
                the shell as three arguments and was rejected before the timed
                command ran at all. The shell already accepts pre-parsed
                arguments, so nothing has to round-trip through text here.

                Two behaviours follow from that, and both are measured rather
                than assumed. `$name` is still substituted, and the timed
                command's line still reaches history through the same funnel,
                because substitution happens when the outer line is parsed and
                `RunCommandCore` pushes in both paths. What does change is that
                a stored value which is itself `$name` is no longer expanded a
                second time: the old path re-tokenized, and this dispatches the
                arguments the outer line already produced - which is what
                "time X" means.

                `args[0]` is the command being timed and the rest are its
                arguments, so the tail is what runs. The tail is a fresh array
                because slicing one out of a `CommandArg[]` is a copy, and
                because the shell hands that array to the timed handler
                directly. One small array per `time` is the right trade - this
                is a command a developer types, not a keystroke or a frame.
             */
            CommandArg[] timed = new CommandArg[args.Length - 1];
            Array.Copy(args, 1, timed, 0, timed.Length);

            Stopwatch sw = Stopwatch.StartNew();
            shell.RunCommand(args[0].contents, timed);
            sw.Stop();
            Terminal.Log($"Time: {sw.ElapsedMilliseconds}ms");
        }

        [RegisterCommand(isDefault: true, Name = "time-scale", Help = "Sets Time.timeScale")]
        public static void CommandTimeScale(float timeScale)
        {
            Time.timeScale = timeScale;
        }

        [RegisterCommand(isDefault: true, Name = "log-terminal", Help = "Output message via Terminal.Log")]
        public static void CommandLogTerminal(params string[] message)
        {
            Terminal.Log(JoinArguments(message));
        }

        [RegisterCommand(isDefault: true, Name = "log", Help = "Output message via Debug.Log")]
        public static void CommandLog(params string[] message)
        {
            UnityEngine.Debug.Log(LogTextSanitizer.Sanitize(JoinArguments(message)));
        }

        [RegisterCommand(isDefault: true, Name = "trace", Help = "Output the stack trace of the previous message")]
        public static void CommandTrace()
        {
            CommandLog buffer = Terminal.Buffer;
            if (buffer == null)
            {
                return;
            }

            /*
                One consistent read of the window, and the newest entry that is
                not the echo of this command. `OutputLength` is what makes that
                second part true: the console echoed `trace` itself before this
                handler ran, so the newest entry is always the command, and
                reading a fixed one back - the second-newest - also handed back a
                command echo whenever the command above this one said nothing.
             */
            int logCount = ReadLogWindow(buffer, out LogItem[] window);
            int previous = OutputLength(window, logCount) - 1;

            if (previous < 0)
            {
                Terminal.Log(TerminalLogType.Warning, "Nothing to trace.");
                return;
            }

            LogItem logItem = window[previous];

            if (string.IsNullOrWhiteSpace(logItem.stackTrace))
            {
                Terminal.Log(logItem.message.EndsWith(" (no trace)", StringComparison.OrdinalIgnoreCase) ? logItem.message : $"{logItem.message} (no trace)");
            }
            else
            {
                Terminal.Log(logItem.stackTrace);
            }
        }

        [RegisterCommand(isDefault: true, Name = "clear-variable", Help = "Clears a variable value")]
        public static void CommandClearVariable(string variableName)
        {
            CommandShell shell = Terminal.Shell;
            if (shell == null)
            {
                return;
            }

            bool cleared = shell.ClearVariable(variableName);
            if (cleared)
            {
                Terminal.Log($"Variable '{variableName}' cleared successfully.");
            }
            else
            {
                Terminal.Log(TerminalLogType.Warning, $"Warning: Variable '{variableName}' not found.");
            }
        }

        [RegisterCommand(isDefault: true, Name = "clear-all-variables", Help = "Clears all variable values")]
        public static void CommandClearAllVariable()
        {
            CommandShell shell = Terminal.Shell;
            if (shell == null)
            {
                return;
            }

            int variableCount = shell.ClearVariables();

            Terminal.Log(variableCount == 0 ? "No variables found - nothing to clear." : $"Cleared {variableCount} variables.");
        }

        [RegisterCommand(isDefault: true, Name = "set-variable", Help = "Sets a variable value")]
        public static void CommandSetVariable(string variableName, string variableValue)
        {
            CommandShell shell = Terminal.Shell;
            if (shell == null)
            {
                return;
            }

            if (string.IsNullOrWhiteSpace(variableName) || variableName.StartsWith('$'))
            {
                Terminal.Log(TerminalLogType.Warning, $"Warning: Possibly invalid variable name '{variableName}'.");
            }

            bool set = shell.SetVariable(variableName, variableValue);
            if (set)
            {
                Terminal.Log($"Variable '{variableName}' set to '{variableValue}' successfully.");
            }
            else if (shell.Variables.TryGetValue(variableName, out CommandArg existingVariable))
            {
                Terminal.Log(TerminalLogType.Warning, $"Variable '{variableName}' failed to set. Existing value: {existingVariable}.");
            }
            else
            {
                Terminal.Log(TerminalLogType.Warning, $"Variable '{variableName}' failed to set. No existing value found.");
            }
        }

        [RegisterCommand(isDefault: true, Name = "get-variable", Help = "Gets a variable value")]
        public static void CommandGetVariable(string variableName)
        {
            CommandShell shell = Terminal.Shell;
            if (shell == null)
            {
                return;
            }

            if (shell.Variables.TryGetValue(variableName, out CommandArg variable))
            {
                Terminal.Log($"Variable '{variableName}' is set to '{variable}'.");
            }
            else
            {
                Terminal.Log(TerminalLogType.Warning, $"Variable '{variableName}' not found.");
            }
        }

        [RegisterCommand(isDefault: true, Name = "list-variables", Help = "Gets all variables and their associated values")]
        public static void CommandGetAllVariables()
        {
            CommandShell shell = Terminal.Shell;
            if (shell == null)
            {
                return;
            }

            if (shell.Variables.Count == 0)
            {
                Terminal.Log(TerminalLogType.Warning, "No variables found.");
                return;
            }

            foreach (KeyValuePair<string, CommandArg> entry in shell.Variables)
            {
                Terminal.Log($"Variable '{entry.Key}' is set to '{entry.Value}'.");
            }
        }

        [RegisterCommand(isDefault: true, Name = "watch", Help = "Pins a watch to the HUD", Tier = CommandTier.Player)]
        public static void CommandWatch(string name)
        {
            CommandWatchRegistry watches = Terminal.Watches;
            if (watches == null)
            {
                Terminal.Log(TerminalLogType.Warning, "No watch registry is ready.");
                return;
            }

            if (watches.SetPinned(name, true))
            {
                Terminal.Log(TerminalLogType.Message, $"Watch '{name}' pinned.");
                return;
            }

            Terminal.Log(TerminalLogType.Error, $"No watch named '{name}'. Run 'watches' to list the registered watches.");
        }

        [RegisterCommand(isDefault: true, Name = "unwatch", Help = "Unpins a watch from the HUD", Tier = CommandTier.Player)]
        public static void CommandUnwatch(string name)
        {
            CommandWatchRegistry watches = Terminal.Watches;
            if (watches == null)
            {
                Terminal.Log(TerminalLogType.Warning, "No watch registry is ready.");
                return;
            }

            if (watches.SetPinned(name, false))
            {
                Terminal.Log(TerminalLogType.Message, $"Watch '{name}' unpinned.");
                return;
            }

            Terminal.Log(TerminalLogType.Error, $"No watch named '{name}'. Run 'watches' to list the registered watches.");
        }

        [RegisterCommand(isDefault: true, Name = "watches", Help = "Lists the registered watches and their last sampled values", Tier = CommandTier.Player)]
        public static void CommandListWatches()
        {
            CommandWatchRegistry watches = Terminal.Watches;
            if (watches == null)
            {
                Terminal.Log(TerminalLogType.Warning, "No watch registry is ready.");
                return;
            }

            CommandShell shell = Terminal.Shell;
            CommandTier activeTier = shell != null ? shell.ActiveTier : CommandTier.Developer;
            watches.Sample(activeTier);
            List<CommandWatchRegistry.WatchEntry> entries = new(watches.Count);
            watches.CollectVisibleEntries(activeTier, entries);
            int entryCount = entries.Count;
            for (int index = 0; index < entryCount; ++index)
            {
                Terminal.Log(TerminalLogType.Message, TerminalWatchesModel.FormatListLine(entries[index]));
            }
        }

        [RegisterCommand(isDefault: true, Name = "no-op", Help = "No operation")]
        public static void CommandNoOperation()
        {
            // No-op
        }

        [RegisterCommand(isDefault: true, Name = "quit", Help = "Quit running application", Tier = CommandTier.Player)]
        public static void CommandQuit()
        {
#if UNITY_EDITOR
            UnityEditor.EditorApplication.isPlaying = false;
#else
            UnityEngine.Application.Quit();
#endif
        }

        /*
            How much of the window is output, with the command echoes at its
            newest end left off.

            Both surfaces that run a command echo the typed line into the log
            as `Input` before the handler is reached, so the newest entries
            are the commands that produced them and not anything said. A
            built-in that reads "the newest line" without this returns the
            word the developer just typed - `copy-last` returned "copy-last".
            The palette already applies the same rule when it collects output
            to show.

            Only the newest end is walked. A command echo further back is a
            command the developer ran, and a transcript of a session wants
            those as much as the output; what it does not want is the
            keystroke that is producing the transcript.

            Returns the count of entries that are not trailing echoes, so the
            caller's output is `window[0..usable)` and the entries past it are
            the echoes.
         */
        private static int OutputLength(LogItem[] window, int logCount)
        {
            int usable = logCount;
            while (0 < usable && window[usable - 1].type == TerminalLogType.Input)
            {
                --usable;
            }

            return usable;
        }

        /*
            One consistent read of the buffer's visible window into a reused
            array, returning how many entries it holds. Reading a count and
            then indexing it separately is two moments: a background log
            landing between them makes the second read a different line than
            the first described, and a resize or a clear between them throws.

            The capacity is read outside the buffer's lock, so a resize from
            another thread in that window can leave the destination shorter
            than the window and `CopyTo` truncates to the oldest entries. The
            array is grown to the largest capacity seen so that a resize to a
            *smaller* size cannot be what a later read trips over, and a
            caller that has to be exact about the newest entries reads the
            window at the capacity it just saw. `trace` shares the same
            exposure; neither widens it.
         */
        private static int ReadLogWindow(CommandLog buffer, out LogItem[] window)
        {
            int capacity = buffer.Capacity;
            LogItem[] rented = LogWindow;
            if (rented == null || rented.Length < capacity)
            {
                /* Two is the floor `trace` needs, and it is above zero. */
                rented = new LogItem[Math.Max(capacity, 2)];
                LogWindow = rented;
            }

            window = rented;
            return buffer.CopyTo(rented);
        }

        /*
            Copies the newest `lineCount` entries of the log to the clipboard
            and answers in the console, which is where a developer running a
            command in a device build is looking.

            The messages are what the log view renders, so a copied line is the
            line that was on screen. The stack trace is deliberately not
            included: a copy of 256 lines would carry 256 traces, and `trace`
            is already the way to read one.
         */
        private static void CopyLogLines(int lineCount)
        {
            CommandLog buffer = Terminal.Buffer;
            if (buffer == null)
            {
                return;
            }

            int logCount = ReadLogWindow(buffer, out LogItem[] window);
            int usable = OutputLength(window, logCount);
            if (usable == 0)
            {
                Terminal.Log(TerminalLogType.Warning, logCount == 0 ? "Nothing to copy: the log is empty." : "Nothing to copy: the log holds no output, only commands.");
                return;
            }

            int first = Math.Max(0, usable - Math.Min(lineCount, usable));
            int copied = usable - first;

            using CachedStringBuilder.Scope scope = CachedStringBuilder.Rent(MeasureCopyLength(window, first, usable));
            StringBuilder builder = scope.Builder;
            bool hasText = false;
            for (int i = first; i < usable; ++i)
            {
                if (first != i)
                {
                    builder.Append(LogCopySeparator);
                }

                string message = window[i].message;
                hasText |= 0 < message.Length;
                builder.Append(message);
            }

            /*
                Whether the lines held text, not whether the joined string did.
                The separators are written whatever the lines say, so two empty
                lines still join to one newline, and asking about the string
                would report a successful copy of a single character.
             */
            if (!hasText)
            {
                /*
                    A log with nothing in it to copy, which is a different
                    thing from a platform declining a copy. Telling a developer
                    their platform refused when the text was never written is
                    the one answer this command must not give wrongly.
                 */
                Terminal.Log(TerminalLogType.Warning, "Nothing to copy: the log holds no text.");
                return;
            }

            if (!TerminalClipboard.TryWrite(builder.ToString()))
            {
                Terminal.Log(TerminalLogType.Warning, ClipboardRefusalMessage);
                return;
            }

            Terminal.Log(copied == 1 ? "Copied the most recent log line to the clipboard." : $"Copied {copied} log lines to the clipboard.");
        }

        /*
            What `CopyLogLines` is about to build, so the pooled builder is
            rented once at the right size instead of growing into it. A log of
            256 lines is a few kilobytes, well under the retention ceiling, so
            the pooled buffer survives the next copy.
         */
        private static int MeasureCopyLength(LogItem[] window, int first, int logCount)
        {
            int length = (logCount - first - 1) * LogCopySeparator.Length;
            for (int i = first; i < logCount; ++i)
            {
                length += window[i].message?.Length ?? 0;
            }

            return length;
        }

        private static string JoinArguments(string[] tokens)
        {
            StringBuilder.Clear();
            bool first = true;
            for (int i = 0; i < tokens.Length; i++)
            {
                if (!first)
                {
                    StringBuilder.Append(' ');
                }

                first = false;
                StringBuilder.Append(tokens[i]);
            }

            return StringBuilder.ToString();
        }
    }
}
