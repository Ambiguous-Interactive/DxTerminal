namespace WallstopStudios.DxCommandTerminal.Backend
{
    using System;
    using System.ComponentModel;

    /// <summary>Binding emitted by the watch source generator.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public readonly struct WatchCatalogEntry
    {
        internal readonly string ReflectionTypeName;
        internal readonly Type DeclaringType;
        internal readonly string MemberName;
        internal readonly string Name;
        internal readonly string Format;
        internal readonly CommandTier Tier;
        internal readonly Func<object> Getter;

        /// <summary>Creates a watch binding for a directly accessible member.</summary>
        public WatchCatalogEntry(Type declaringType, string memberName, string name, string format, CommandTier tier, Func<object> getter)
        {
            ReflectionTypeName = null;
            DeclaringType = declaringType ?? throw new ArgumentNullException(nameof(declaringType));
            MemberName = memberName ?? throw new ArgumentNullException(nameof(memberName));
            Name = name;
            Format = format;
            Tier = tier;
            Getter = getter ?? throw new ArgumentNullException(nameof(getter));
        }

        /// <summary>Identifies a type that requires attribute discovery through reflection.</summary>
        public WatchCatalogEntry(string reflectionTypeName)
        {
            ReflectionTypeName = reflectionTypeName ?? throw new ArgumentNullException(nameof(reflectionTypeName));
            DeclaringType = null;
            MemberName = null;
            Name = null;
            Format = null;
            Tier = default;
            Getter = null;
        }
    }
}
