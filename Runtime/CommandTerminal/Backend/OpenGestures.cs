namespace WallstopStudios.DxCommandTerminal.Backend
{
    using System;

    /// <summary>Devices that can open the terminal or Quick launch.</summary>
    [Flags]
    [WallstopStudios.DxCommandTerminal.Attributes.EnumHelpers]
    public enum OpenGestures
    {
        [Obsolete("Use default for programmatic opening only.")]
        None = 0,
        Keys = 1,
        Touch = 2,
        Gamepad = 4,
        CornerButton = 8,
        ThreeFingerTap = 16,
    }
}
