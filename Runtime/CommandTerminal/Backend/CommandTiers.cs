namespace WallstopStudios.DxCommandTerminal.Backend
{
    using System;

    /// <summary>Independent switches for the three command audiences. CommandTier itself is ordered.</summary>
    [Flags]
    [WallstopStudios.DxCommandTerminal.Attributes.EnumHelpers]
    public enum CommandTiers
    {
        [Obsolete("Use default for an empty audience.")]
        None = 0,
        Player = 1,
        Tester = 2,
        Developer = 4,
    }
}
