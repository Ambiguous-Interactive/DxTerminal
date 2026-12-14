namespace WallstopStudios.DxCommandTerminal.Backend
{
    using System;
    using System.Collections.Generic;
    using Attributes;

    /// <summary>Terminal behavior for a single build kind.</summary>
    [Serializable]
    public struct TerminalBuildOptions
    {
        public const CommandTiers AllTiers = CommandTiers.Player | CommandTiers.Tester | CommandTiers.Developer;
        public const OpenGestures AllGestures = OpenGestures.Keys | OpenGestures.Touch | OpenGestures.Gamepad | OpenGestures.CornerButton | OpenGestures.ThreeFingerTap;

        public static TerminalBuildOptions Unrestricted
        {
            get
            {
                return new TerminalBuildOptions
                {
                    EnabledTiers = AllTiers,
                    IncludeTerminalUI = true,
                    OffTierMode = OffTierMode.Disable,
                    OpenGestures = OpenGestures.Keys | OpenGestures.Touch | OpenGestures.Gamepad,
                };
            }
        }

        internal CommandTier HighestTier
        {
            get
            {
                if (Allows(CommandTier.Developer))
                {
                    return CommandTier.Developer;
                }
                return Allows(CommandTier.Tester) ? CommandTier.Tester : CommandTier.Player;
            }
        }

        public CommandTiers EnabledTiers;
        public bool IncludeTerminalUI;
        public OffTierMode OffTierMode;
        public OpenGestures OpenGestures;

        public bool Allows(CommandTier tier)
        {
            CommandTiers flag = tier switch
            {
                CommandTier.Player => CommandTiers.Player,
                CommandTier.Tester => CommandTiers.Tester,
                _ => CommandTiers.Developer,
            };
            return EnabledTiers.HasFlagNoAlloc(flag);
        }

        internal bool KeepsHandler(CommandTier tier)
        {
            return OffTierMode == OffTierMode.Disable || Allows(tier);
        }

        internal bool KeepsPlayerHandler(RegisterCommandAttribute attribute)
        {
#pragma warning disable CS0618 // Match the legacy flags in the generated catalog and reflection fallback.
            return !attribute.EditorOnly
                && attribute.Contexts.HasFlagNoAlloc(CommandExecutionContexts.Player)
                && KeepsHandler(attribute.DevelopmentOnly ? CommandTier.Developer : attribute.Tier);
#pragma warning restore CS0618
        }

#if UNITY_EDITOR || !UNITY_5_3_OR_NEWER
        internal static string[] RestoreDefines(string[] original, string[] current)
        {
            List<string> result = WithoutOwned(current);
            foreach (string symbol in original)
            {
                if (Owned(symbol))
                {
                    result.Add(symbol);
                }
            }
            return result.ToArray();
        }

        private static bool Owned(string symbol)
        {
            return symbol
                is "DXTERMINAL_STRIP_PLAYER"
                    or "DXTERMINAL_STRIP_TESTER"
                    or "DXTERMINAL_STRIP_DEVELOPER"
                    or "DXTERMINAL_DISABLE_PLAYER"
                    or "DXTERMINAL_DISABLE_TESTER"
                    or "DXTERMINAL_DISABLE_DEVELOPER"
                    or "DXTERMINAL_NO_UI"
                    or "DXTERMINAL_NO_KEYS"
                    or "DXTERMINAL_NO_TOUCH"
                    or "DXTERMINAL_THREE_FINGER_TAP"
                    or "DXTERMINAL_CORNER_BUTTON"
                    or "DXTERMINAL_NO_PAD";
        }

        private static List<string> WithoutOwned(string[] previous)
        {
            List<string> result = new();
            foreach (string symbol in previous ?? Array.Empty<string>())
            {
                if (Owned(symbol))
                {
                    continue;
                }
                result.Add(symbol);
            }
            return result;
        }

        internal string[] WithDefines(string[] previous)
        {
            List<string> result = WithoutOwned(previous);
            string prefix = OffTierMode == OffTierMode.Disable ? "DXTERMINAL_DISABLE_" : "DXTERMINAL_STRIP_";
            if (!Allows(CommandTier.Player))
            {
                result.Add(prefix + "PLAYER");
            }
            if (!Allows(CommandTier.Tester))
            {
                result.Add(prefix + "TESTER");
            }
            if (!Allows(CommandTier.Developer))
            {
                result.Add(prefix + "DEVELOPER");
            }
            if (!IncludeTerminalUI)
            {
                result.Add("DXTERMINAL_NO_UI");
            }
            if (!OpenGestures.HasFlagNoAlloc(OpenGestures.Keys))
            {
                result.Add("DXTERMINAL_NO_KEYS");
            }
            if (!OpenGestures.HasFlagNoAlloc(OpenGestures.Touch))
            {
                result.Add("DXTERMINAL_NO_TOUCH");
            }
            if (OpenGestures.HasFlagNoAlloc(OpenGestures.ThreeFingerTap))
            {
                result.Add("DXTERMINAL_THREE_FINGER_TAP");
            }
            if (OpenGestures.HasFlagNoAlloc(OpenGestures.CornerButton))
            {
                result.Add("DXTERMINAL_CORNER_BUTTON");
            }
            if (!OpenGestures.HasFlagNoAlloc(OpenGestures.Gamepad))
            {
                result.Add("DXTERMINAL_NO_PAD");
            }
            return result.ToArray();
        }
#endif
    }
}
