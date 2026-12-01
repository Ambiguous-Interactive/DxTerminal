namespace WallstopStudios.DxCommandTerminal.Attributes
{
    using System;

    /// <summary>
    ///     Per-argument rules for a typed
    ///     <see cref="RegisterCommandAttribute"/> method. The source
    ///     generator reads this attribute at compile time and emits the
    ///     builder's matching argument specification: <see cref="Min"/> and
    ///     <see cref="Max"/> become a range, <see cref="Choices"/> becomes
    ///     static choices parsed with the parameter's own parser,
    ///     <see cref="ChoicesFrom"/> names a member whose list becomes
    ///     dynamic choices, and <see cref="Help"/> becomes the argument's
    ///     description. A <c>bool</c> parameter completes both boolean
    ///     values and an enum parameter completes every enum name without an
    ///     explicit <c>[Arg]</c>.
    /// </summary>
    /// <remarks>
    ///     <see cref="Min"/> and <see cref="Max"/> are typed as
    ///     <see cref="object"/> so numeric constants of every
    ///     attribute-legal type (<c>byte</c> through <c>double</c>) are
    ///     accepted; <c>decimal</c> is not a legal attribute argument type
    ///     in C#, and a bound that does not match its parameter's own
    ///     numeric type is a generator diagnostic.
    ///     <see cref="UnityEngine.RangeAttribute"/> cannot target
    ///     parameters, which is why this attribute exists.
    /// </remarks>
    [AttributeUsage(AttributeTargets.Parameter, AllowMultiple = false, Inherited = false)]
    public sealed class ArgAttribute : Attribute
    {
        /// <summary>Inclusive lower bound of the argument's range.</summary>
        public object Min { get; set; }

        /// <summary>Inclusive upper bound of the argument's range.</summary>
        public object Max { get; set; }

        /// <summary>
        ///     Static values the argument accepts and completes. Each entry
        ///     parses with the parameter's parser, so a parameter typed
        ///     <c>int</c> can list <c>"1"</c>, <c>"2"</c>, <c>"3"</c>.
        /// </summary>
        public string[] Choices { get; set; }

        /// <summary>
        ///     Name of a static property, field, or parameterless method on
        ///     the declaring type (spelled with <c>nameof</c>) whose
        ///     <c>T[]</c>, <c>List&lt;T&gt;</c>, or
        ///     <c>IReadOnlyList&lt;T&gt;</c> value supplies dynamic choices
        ///     on every completion request.
        /// </summary>
        public string ChoicesFrom { get; set; }

        /// <summary>Description shown with the argument's completions.</summary>
        public string Help { get; set; }
    }
}
