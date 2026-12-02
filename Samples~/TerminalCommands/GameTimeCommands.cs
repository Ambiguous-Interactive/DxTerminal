namespace WallstopStudios.DxCommandTerminal.Samples
{
    using Backend;
    using UnityEngine;

    /*
        Subcommands nested to any depth: `game` routes `time`, which routes
        `set`/`scale`, while `pause` stays a direct leaf. Run
        `game time set 9`, `game time scale 0.5`, or `game pause on`.
     */
    public sealed class GameTimeCommands : TerminalCommandSample
    {
        protected override void RegisterCommands()
        {
            Register(
                CommandBuilder
                    .Create("game", "Game-world debug controls")
                    .Handler(
                        (context, arguments) =>
                        {
                            Terminal.Log("Try: game time set <hour>, game time scale <multiplier>, game pause <on>");
                        }
                    )
                    .Subcommand("time", time =>
                    {
                        return time.Subcommand("set", set =>
                            {
                                return set.Arg<int>("hour", spec =>
                                    {
                                        return spec.Required().Range(0, 23);
                                    })
                                    .Handler(
                                        (context, arguments) =>
                                        {
                                            Terminal.Log("In-game hour set to {0}:00.", arguments.Get<int>("hour"));
                                        }
                                    );
                            })
                            .Subcommand("scale", scale =>
                            {
                                return scale
                                    .Arg<float>("multiplier", spec =>
                                    {
                                        return spec.Required().Range(0f, 10f);
                                    })
                                    .Handler(
                                        (context, arguments) =>
                                        {
                                            Terminal.Log("Time scale set to {0}.", arguments.Get<float>("multiplier"));
                                        }
                                    );
                            });
                    })
                    .Subcommand("pause", pause =>
                    {
                        return pause
                            .Arg<bool>("on", spec =>
                            {
                                return spec.BoolChoices();
                            })
                            .Handler(
                                (context, arguments) =>
                                {
                                    Terminal.Log("Game paused: {0}.", arguments.Get<bool>("on"));
                                }
                            );
                    })
            );
        }
    }
}
