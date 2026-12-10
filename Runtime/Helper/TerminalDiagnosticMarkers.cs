namespace WallstopStudios.DxCommandTerminal.Helper
{
    using Unity.Profiling;

    /*
        Temporary #390 attribution markers. The T11 allocation trace shows
        the edit-14 spike as eight unmarked managed allocation groups, so
        these scopes bracket every managed segment of the edit path (the
        field-change cascade and the refresh pass) to name the owning
        method from the profiler ancestry. Each scope allocates nothing
        while the profiler is disabled, and the editor pins measure the
        same bytes with or without an attached profiler. Remove with the
        #390 fix.
     */
    internal static class TerminalDiagnosticMarkers
    {
        internal static readonly ProfilerMarker SyncCommandInput = new(ProfilerCategory.Scripts, "Dx390.RefreshUI.SyncCommandInput");
        internal static readonly ProfilerMarker RefreshLogs = new(ProfilerCategory.Scripts, "Dx390.RefreshUI.RefreshLogs");
        internal static readonly ProfilerMarker ApplyPendingCaret = new(ProfilerCategory.Scripts, "Dx390.RefreshUI.ApplyPendingCaret");
        internal static readonly ProfilerMarker RefreshCompletion = new(ProfilerCategory.Scripts, "Dx390.RefreshUI.RefreshCompletion");
        internal static readonly ProfilerMarker RefreshValidation = new(ProfilerCategory.Scripts, "Dx390.RefreshUI.RefreshValidation");
        internal static readonly ProfilerMarker RefreshHighlight = new(ProfilerCategory.Scripts, "Dx390.RefreshUI.Highlight");
        internal static readonly ProfilerMarker RefreshCaret = new(ProfilerCategory.Scripts, "Dx390.RefreshUI.Caret");
        internal static readonly ProfilerMarker RefreshInputHints = new(ProfilerCategory.Scripts, "Dx390.RefreshUI.InputHints");
        internal static readonly ProfilerMarker RefreshHeaderState = new(ProfilerCategory.Scripts, "Dx390.RefreshUI.HeaderState");
        internal static readonly ProfilerMarker FieldUndoObserve = new(ProfilerCategory.Scripts, "Dx390.Field.UndoObserve");
        internal static readonly ProfilerMarker FieldResetAutoComplete = new(ProfilerCategory.Scripts, "Dx390.Field.ResetAutoComplete");
        internal static readonly ProfilerMarker RebuildSignature = new(ProfilerCategory.Scripts, "Dx390.Rebuild.Signature");
        internal static readonly ProfilerMarker RebuildSuggestions = new(ProfilerCategory.Scripts, "Dx390.Rebuild.Suggestions");
        internal static readonly ProfilerMarker RebuildNames = new(ProfilerCategory.Scripts, "Dx390.Rebuild.Names");
        internal static readonly ProfilerMarker RebuildSelection = new(ProfilerCategory.Scripts, "Dx390.Rebuild.Selection");
    }
}
