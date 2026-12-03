namespace WallstopStudios.DxCommandTerminal.Attributes.Linker
{
    using System;
    using System.ComponentModel;

    /// <summary>Marks a declaration as a root for the Unity linker.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [AttributeUsage(AttributeTargets.Field | AttributeTargets.Method | AttributeTargets.Property, Inherited = false)]
    public abstract class PreserveAttribute : Attribute { }
}
