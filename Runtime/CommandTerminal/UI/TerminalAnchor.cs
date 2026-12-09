namespace WallstopStudios.DxCommandTerminal.UI
{
    using System;

    [WallstopStudios.DxCommandTerminal.Attributes.EnumHelpers]
    public enum TerminalAnchor
    {
        [Obsolete("Use a valid value")]
        Unknown = 0,
        Top = 1,
        Bottom = 2,
        Auto = 3,
    }
}
