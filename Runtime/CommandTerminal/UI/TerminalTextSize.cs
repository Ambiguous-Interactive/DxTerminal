namespace WallstopStudios.DxCommandTerminal.UI
{
    using System;

    [WallstopStudios.DxCommandTerminal.Attributes.EnumHelpers]
    public enum TerminalTextSize
    {
        [Obsolete("Use a valid value")]
        Unknown = 0,
        Small = 1,
        Medium = 2,
        Large = 3,
    }
}
