namespace DxTerminalProfileCheck
{
    using System;
    using System.IO;
    using UnityEngine;
    using WallstopStudios.DxCommandTerminal.Attributes;
    using WallstopStudios.DxCommandTerminal.Backend;
#if UNITY_WEBGL && !UNITY_EDITOR
    using System.Runtime.InteropServices;
#endif

    public static class Handlers
    {
        internal static int Calls;

        [RegisterCommand("probe-private", Tier = CommandTier.Player)]
        private static void ProfileTrialPrivateKept(CommandArg[] args)
        {
            ++Calls;
        }

        [RegisterCommand("probe-direct", Tier = CommandTier.Player)]
        public static void ProfileTrialPlayerKept(CommandArg[] args)
        {
            ++Calls;
        }

        [RegisterCommand("probe-dev")]
        public static void ProfileTrialDeveloperRemoved(CommandArg[] args)
        {
            ++Calls;
        }

        [RegisterCommand("probe-test", Tier = CommandTier.Tester)]
        private static void ProfileTrialTesterRemoved(CommandArg[] args)
        {
            ++Calls;
        }

        [RegisterCommand("probe-editor", Contexts = CommandExecutionContexts.EditorEditMode, Tier = CommandTier.Player)]
        private static void ProfileTrialEditorRemoved(CommandArg[] args)
        {
            ++Calls;
        }

        public static void ProfileTrialUnusedRemoved()
        {
            ++Calls;
        }
    }

    public static class Player
    {
#if UNITY_WEBGL && !UNITY_EDITOR
        [DllImport("__Internal")]
        private static extern void DxT13Report(string report);
#endif

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Start()
        {
            Evidence result = new Evidence();
            try
            {
                result.version = Application.unityVersion;
                result.platform = Application.platform.ToString();
#if ENABLE_IL2CPP
                result.aot = true;
#endif
#if DXTERMINAL_NO_UI && DXTERMINAL_STRIP_DEVELOPER && DXTERMINAL_STRIP_TESTER && !DXTERMINAL_STRIP_PLAYER
                result.symbols = true;
#endif
                CommandShell shell = new CommandShell(new CommandHistory(8));
                shell.InitializeAutoRegisteredCommands();
                result.catalog = typeof(Handlers).Assembly.GetType("WallstopStudios.DxCommandTerminal.Generated.CommandCatalog") != null;
                result.calls = shell.RunCommand("probe-private") && shell.RunCommand("probe-direct") && Handlers.Calls == 2;
                result.filtered = !shell.Commands.ContainsKey("probe-test") && !shell.Commands.ContainsKey("probe-dev") && !shell.Commands.ContainsKey("probe-editor");
                result.playerTier = shell.ActiveTier == CommandTier.Player;
                result.passed = result.catalog && result.calls && result.filtered && result.playerTier && result.symbols && result.aot && !Debug.isDebugBuild;
#if UNITY_WEBGL && !UNITY_EDITOR
                Terminal.Log("WebGL clipboard probe");
                shell.RunCommand("copy-last");
                if (Terminal.Buffer.TryGetLast(out LogItem last))
                {
                    result.clipboard = last.message;
                }
#endif
            }
            catch (Exception error)
            {
                result.passed = false;
                result.error = error.ToString();
            }

#if UNITY_WEBGL && !UNITY_EDITOR
            DxT13Report(JsonUtility.ToJson(result));
#else
            string[] args = Environment.GetCommandLineArgs();
            File.WriteAllText(args[Array.IndexOf(args, "-dxReport") + 1], JsonUtility.ToJson(result));
            Application.Quit(result.passed ? 0 : 2);
#endif
        }

        [Serializable]
        private sealed class Evidence
        {
            public string version;
            public string platform;
            public string error;
            public string clipboard = string.Empty;
            public bool aot = false;
            public bool symbols = false;
            public bool calls;
            public bool catalog;
            public bool filtered;
            public bool playerTier;
            public bool passed;
        }
    }
}
