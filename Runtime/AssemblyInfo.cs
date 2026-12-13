using System.Runtime.CompilerServices;
using WallstopStudios.DxCommandTerminal.Attributes;
using WallstopStudios.DxCommandTerminal.Backend;

[assembly: EnumHelpersFor(typeof(TerminalLogType))]

[assembly: InternalsVisibleTo("WallstopStudios.DxCommandTerminal.Editor")]
// Package updates leave the 1.0.2 sample in Assets. Its Register method calls LogTextSanitizer.
[assembly: InternalsVisibleTo("WallstopStudios.DxCommandTerminal.Samples.TerminalCommands")]
[assembly: InternalsVisibleTo("WallstopStudios.DxCommandTerminal.Tests.Runtime")]
[assembly: InternalsVisibleTo("WallstopStudios.DxCommandTerminal.Tests.Editor")]
