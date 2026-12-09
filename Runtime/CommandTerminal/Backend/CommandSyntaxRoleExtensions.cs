namespace WallstopStudios.DxCommandTerminal.Backend
{
    using CommandSyntaxRole = CommandSyntaxClassifier.CommandSyntaxRole;

    internal static class CommandSyntaxRoleExtensions
    {
        internal const int RoleSlotCount = (int)CommandSyntaxRole.PendingCommand + 1;

        internal static int ToIndex(this CommandSyntaxRole role)
        {
            return (int)role;
        }
    }
}
