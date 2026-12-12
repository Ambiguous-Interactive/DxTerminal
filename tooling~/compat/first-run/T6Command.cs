namespace FirstRun
{
    using WallstopStudios.DxCommandTerminal.Attributes;
    using WallstopStudios.DxCommandTerminal.Backend;

    public static class T6Command
    {
        [RegisterCommand("t6-check", Help = "Check terminal setup")]
        public static void Run(CommandArg[] args)
        {
            Terminal.Log("T6 command ran");
        }
    }
}
