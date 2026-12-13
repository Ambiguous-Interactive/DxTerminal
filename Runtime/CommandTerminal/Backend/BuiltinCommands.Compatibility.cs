namespace WallstopStudios.DxCommandTerminal.Backend
{
    using System;

    /*
        Keep the public 1.0.2 delegates callable. Only the typed overloads
        register with the shell so Actions and help keep the parameter specs.
    */
    public static partial class BuiltInCommands
    {
        public static void CommandListThemes(CommandArg[] args)
        {
            CommandListThemes();
        }

        public static void CommandListFonts(CommandArg[] args)
        {
            CommandListFonts();
        }

        public static void CommandSetTheme(CommandArg[] args)
        {
            if (args == null)
            {
                throw new ArgumentNullException(nameof(args));
            }

            CommandSetTheme(RequiredFirst(args).contents);
        }

        public static void CommandGetTheme(CommandArg[] args)
        {
            CommandGetTheme();
        }

        public static void CommandGetFont(CommandArg[] args)
        {
            CommandGetFont();
        }

        public static void CommandSetRandomTheme(CommandArg[] args)
        {
            CommandSetRandomTheme();
        }

        public static void CommandSetFont(CommandArg[] args)
        {
            if (args == null)
            {
                throw new ArgumentNullException(nameof(args));
            }

            CommandSetFont(RequiredFirst(args).contents);
        }

        public static void CommandSetRandomFont(CommandArg[] args)
        {
            CommandSetRandomFont();
        }

        public static void CommandClearConsole(CommandArg[] args)
        {
            CommandClearConsole();
        }

        public static void CommandClearHistory(CommandArg[] args)
        {
            CommandClearHistory();
        }

        public static void CommandCopyLast(CommandArg[] args)
        {
            CommandCopyLast();
        }

        public static void CommandCopyLog(CommandArg[] args)
        {
            if (args == null)
            {
                throw new ArgumentNullException(nameof(args));
            }

            CommandCopyLog(args.Length == 0 ? null : args[0].contents ?? string.Empty);
        }

        public static void CommandFind(CommandArg[] args)
        {
            if (args == null)
            {
                throw new ArgumentNullException(nameof(args));
            }

            CommandFind(ArgumentStrings(args));
        }

        public static void CommandClearFilter(CommandArg[] args)
        {
            CommandClearFilter();
        }

        public static void CommandHelp(CommandArg[] args)
        {
            if (args == null)
            {
                throw new ArgumentNullException(nameof(args));
            }

            CommandHelp(args.Length == 0 ? null : args[0].contents ?? string.Empty);
        }

        public static void CommandTimeScale(CommandArg[] args)
        {
            if (args == null)
            {
                throw new ArgumentNullException(nameof(args));
            }

            if (Terminal.Shell == null)
            {
                return;
            }

            CommandArg arg = RequiredFirst(args);
            if (!arg.TryGet(out float timeScale))
            {
                Terminal.Log(TerminalLogType.Warning, $"Invalid time scale {arg}.");
                return;
            }

            CommandTimeScale(timeScale);
        }

        public static void CommandLogTerminal(CommandArg[] args)
        {
            if (args == null)
            {
                throw new ArgumentNullException(nameof(args));
            }

            CommandLogTerminal(ArgumentStrings(args));
        }

        public static void CommandLog(CommandArg[] args)
        {
            if (args == null)
            {
                throw new ArgumentNullException(nameof(args));
            }

            CommandLog(ArgumentStrings(args));
        }

        public static void CommandTrace(CommandArg[] args)
        {
            CommandTrace();
        }

        public static void CommandClearVariable(CommandArg[] args)
        {
            if (args == null)
            {
                throw new ArgumentNullException(nameof(args));
            }

            CommandClearVariable(RequiredFirst(args).contents);
        }

        public static void CommandClearAllVariable(CommandArg[] args)
        {
            CommandClearAllVariable();
        }

        public static void CommandSetVariable(CommandArg[] args)
        {
            if (args == null)
            {
                throw new ArgumentNullException(nameof(args));
            }

            if (args.Length < 2)
            {
                throw new ArgumentException("Expected at least 2 arguments.", nameof(args));
            }

            CommandSetVariable(args[0].contents, JoinArguments(ArgumentStrings(args, 1)));
        }

        public static void CommandGetVariable(CommandArg[] args)
        {
            if (args == null)
            {
                throw new ArgumentNullException(nameof(args));
            }

            CommandGetVariable(RequiredFirst(args).contents);
        }

        public static void CommandGetAllVariables(CommandArg[] args)
        {
            CommandGetAllVariables();
        }

        public static void CommandNoOperation(CommandArg[] args)
        {
            CommandNoOperation();
        }

        public static void CommandQuit(CommandArg[] args)
        {
            CommandQuit();
        }

        private static CommandArg RequiredFirst(CommandArg[] args)
        {
            if (args.Length < 1)
            {
                throw new ArgumentException("Expected at least 1 argument.", nameof(args));
            }

            return args[0];
        }

        private static string[] ArgumentStrings(CommandArg[] args, int start = 0)
        {
            if (args.Length == start)
            {
                return Array.Empty<string>();
            }

            string[] tokens = new string[args.Length - start];
            for (int i = start; i < args.Length; ++i)
            {
                tokens[i - start] = args[i].contents;
            }
            return tokens;
        }
    }
}
