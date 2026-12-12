namespace WallstopStudios.DxCommandTerminal.Attributes
{
    using System;

    /// <summary>
    /// Generates enum helpers in this assembly without changing the enum declaration.
    /// Use one assembly attribute per enum, such as
    /// <c>[assembly: EnumHelpersFor(typeof(System.DayOfWeek))]</c>.
    /// </summary>
    [AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true, Inherited = false)]
    public sealed class EnumHelpersForAttribute : Attribute
    {
        public Type EnumType { get; }

        public EnumHelpersForAttribute(Type enumType)
        {
            if (enumType == null)
            {
                throw new ArgumentNullException(nameof(enumType));
            }

            if (!enumType.IsEnum || enumType.ContainsGenericParameters)
            {
                throw new ArgumentException("Specify a closed enum type.", nameof(enumType));
            }

            EnumType = enumType;
        }
    }
}
