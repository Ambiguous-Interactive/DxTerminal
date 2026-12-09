namespace WallstopStudios.DxCommandTerminal.Attributes
{
    using System;

    /// <summary>
    /// Generates compile-time table sizes for the attributed enum: <c>Slots</c> is the
    /// highest member value plus one (the table sized by <c>(int)member + 1</c>), and
    /// <c>FlagSpan</c> is the highest single-bit flag doubled (the flags table sized by
    /// <c>(int)member &lt;&lt; 1</c>). Sizes derive from the enum declaration, so a member
    /// added past the sized one updates the generated value at the next compile instead of
    /// silently shrinking a hand-written table. A nested enum lands in a nested sizes class
    /// inside its containing type, which must be declared <c>partial</c>.
    /// </summary>
    [AttributeUsage(AttributeTargets.Enum, AllowMultiple = false, Inherited = false)]
    public sealed class GenerateTableSizesAttribute : Attribute { }
}
