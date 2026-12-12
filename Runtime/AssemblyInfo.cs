using System.Runtime.CompilerServices;
using WallstopStudios.DxCommandTerminal.Attributes;
using WallstopStudios.DxCommandTerminal.Backend;

[assembly: EnumHelpersFor(typeof(TerminalLogType))]

[assembly: InternalsVisibleTo("WallstopStudios.DxCommandTerminal.Editor")]
[assembly: InternalsVisibleTo("WallstopStudios.DxCommandTerminal.Tests.Runtime")]
[assembly: InternalsVisibleTo("WallstopStudios.DxCommandTerminal.Tests.Editor")]
