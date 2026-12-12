namespace WallstopStudios.DxCommandTerminal.Backend
{
    /// <summary>Preserves direct calls compiled against 1.0.2.</summary>
    public static class CommandExecutionContextsExtensions
    {
        // Only the generated helper can be an extension, or value.HasFlagNoAlloc becomes ambiguous.
        public static bool HasFlagNoAlloc(CommandExecutionContexts value, CommandExecutionContexts flag)
        {
            return value.HasFlagNoAlloc(flag);
        }
    }
}
