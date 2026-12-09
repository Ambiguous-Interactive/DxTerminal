namespace WallstopStudios.DxCommandTerminal.SourceGenerators
{
    /*
        One declared enum member as the plan sees it: the value as the unsigned
        key every table indexes by (signed enums rank through their own ordering,
        which the plan carries), plus the first-declared member's field name and
        InspectorName display text.
    */
    internal readonly struct EnumHelpersEntry
    {
        public readonly ulong Key;

        public readonly string Name;

        public readonly string DisplayName;

        public EnumHelpersEntry(ulong key, string name, string displayName)
        {
            Key = key;
            Name = name;
            DisplayName = displayName;
        }
    }
}
