namespace WallstopStudios.DxCommandTerminal.Backend
{
    using CommandSyntaxRole = CommandSyntaxClassifier.CommandSyntaxRole;

    internal static class CommandSyntaxRoleExtensions
    {
        /*
            Temporary positive-control drill for #480: this stale site must
            fail the Unity compile with DxCmd0006; removed on the next commit.
        */
        internal const int DrillSlotCount = (int)CommandSyntaxRole.Command + 1;

        internal const int RoleSlotCount = (int)CommandSyntaxRole.PendingCommand + 1;

        internal static int ToIndex(this CommandSyntaxRole role)
        {
            return (int)role;
        }
    }
}
