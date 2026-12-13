namespace WallstopStudios.DxCommandTerminal.Samples
{
    using Backend;

    /*
        TerminalCommandBehaviour repeats RegisterCommands if startup replaces
        the shell. Keep the handle here to show how to release a single
        registration. For ordinary scene commands, use Register as in
        SimpleCommands and let the base class manage all the handles.
     */
    public sealed class LifecycleCommands : TerminalCommandBehaviour
    {
        private CommandRegistrationHandle _pingHandle;

        protected override void RegisterCommands()
        {
            ReleasePing();
            CommandShell shell = Terminal.Shell;
            if (shell == null)
            {
                return;
            }

            /*
                A failed add (duplicate name) leaves the handle null; the
                disable path null-guards it.
             */
            if (
                !shell.AddCommand(
                    CommandBuilder
                        .Create("ping", "Replies with pong")
                        .Handler(
                            (context, arguments) =>
                            {
                                Terminal.Log("pong");
                            }
                        ),
                    out _pingHandle
                )
            )
            {
                Terminal.Log("ping was not registered (duplicate name).");
                return;
            }

            Terminal.Log("ping registered (handle disposed: {0})", _pingHandle.IsDisposed);
        }

        protected override void OnDisable()
        {
            base.OnDisable();
            ReleasePing();
        }

        private void ReleasePing()
        {
            if (_pingHandle != null && !_pingHandle.IsDisposed)
            {
                _pingHandle.Dispose();
                Terminal.Log("ping unregistered");
            }

            _pingHandle = null;
        }
    }
}
