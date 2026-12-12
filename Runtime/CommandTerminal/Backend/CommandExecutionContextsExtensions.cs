namespace WallstopStudios.DxCommandTerminal.Backend
{
    /// <summary>Preserves direct calls compiled against 1.0.2.</summary>
    public static class CommandExecutionContextsExtensions
    {
        // Keep the original extension owner for compiled callers and static imports.
        public static bool HasFlagNoAlloc(this CommandExecutionContexts value, CommandExecutionContexts flag)
        {
            return CommandExecutionContextsHelpers.HasFlagNoAlloc(value, flag);
        }
    }
}
