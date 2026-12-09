namespace WallstopStudios.DxCommandTerminal.Backend
{
    using CommandSyntaxRole = CommandSyntaxClassifier.CommandSyntaxRole;

    internal static class CommandSyntaxRoleExtensions
    {
        internal const int RoleSlotCount = CommandSyntaxClassifier.CommandSyntaxRoleTableSizes.Slots;

        internal static int ToIndex(this CommandSyntaxRole role)
        {
            return (int)role;
        }
    }
}
