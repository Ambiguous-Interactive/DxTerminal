namespace WallstopStudios.DxCommandTerminal.Backend
{
    using System;

    /// <summary>Whether to remove off-tier command references or report an error at dispatch.</summary>
    public enum OffTierMode
    {
        [Obsolete("Choose Strip or Disable.")]
        Unknown = 0,
        Strip = 1,
        Disable = 2,
    }
}
