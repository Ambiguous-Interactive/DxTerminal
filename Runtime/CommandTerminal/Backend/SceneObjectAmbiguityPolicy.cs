namespace WallstopStudios.DxCommandTerminal.Backend
{
    using System;

    [WallstopStudios.DxCommandTerminal.Attributes.EnumHelpers]
    public enum SceneObjectAmbiguityPolicy
    {
        [Obsolete("Use a valid value")]
        Unknown = 0,
        FirstMatch = 1,
        RequireUnique = 2,
    }
}
