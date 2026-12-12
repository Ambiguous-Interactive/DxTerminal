namespace WallstopStudios.DxCommandTerminal.Attributes
{
    using System;

    /// <summary>
    /// Generates a static helper class for the attributed enum at compile time. The
    /// generated <c>&lt;Enum&gt;Helpers</c> class (a sibling of the enum's namespace; a
    /// nested enum flattens its owner into the name) carries compile-time
    /// <c>SlotCount</c>, <c>Slots</c>, and <c>FlagSpan</c> constants, literal
    /// <c>Values</c>/<c>Names</c> tables, dense <c>ToIndex</c>/<c>FromIndex</c>
    /// conversion, cached <c>GetName</c>/<c>GetDisplayName</c> lookups, literal
    /// <c>TryParseName</c>, <c>IsDefined</c>, allocation-free <c>HasFlagNoAlloc</c>,
    /// span <c>TryFormatName</c>, and <c>TryConvertToUInt64</c>/<c>TryConvertToInt64</c>.
    /// Tables derive from the enum declaration, so a member added at any value - not
    /// only contiguous ones - updates the generated code at the next compile instead
    /// of drifting from a hand-written copy. Members that alias an earlier value are
    /// kept in the dense tables once and left out of the keyed lookups, which keep
    /// answering the runtime's own <c>ToString</c> for them.
    /// </summary>
    [AttributeUsage(AttributeTargets.Enum, AllowMultiple = false, Inherited = false)]
    public sealed class EnumHelpersAttribute : Attribute
    {
        /// <summary>
        /// Set this to false if the enum already has a HasFlagNoAlloc extension.
        /// The generated helper remains callable as a static method.
        /// </summary>
        public bool GenerateFlagExtension { get; set; } = true;
    }
}
