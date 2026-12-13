# Open the terminal

Enter Play Mode with a [configured terminal](install.md) in the scene. On the default keyboard controller, press the backtick key to open a small terminal. Type `help` and press
Enter. Press the same key again to close it.

## Keyboard controls

| Key                        | Result                                                            |
| -------------------------- | ----------------------------------------------------------------- |
| Backtick, Shift + backtick | Toggle the small or full terminal.                                |
| Escape                     | Close the terminal from the command line.                         |
| Up, Down                   | Recall the previous or next command.                              |
| Tab, Shift + Tab           | Cycle [completions](completion.md) forward or backward.           |
| Page Up, Page Down         | Move the log by one viewport.                                     |
| Ctrl + Home, Ctrl + End    | Jump to the oldest or latest retained line. Use Command on macOS. |
| F3, Shift + F3             | Step through matches for the active search.                       |

Plain Home and End move the caret. While typing, printable keys go to the focused field. The toggle keys keep working. Configure a shifted keyboard shortcut with a `#` prefix, such
as `#tab`. For chords and a gamepad, use [PlayerInput](touch-and-gamepad.md).

## Inspect a busy log

Type text into **Filter log** or run `find timeout`. Both update the same search. **Prev** and **Next** move the current match marker. In the filter field use Enter or Shift +
Enter. The command draft stays intact. The search remains active when you close and reopen the terminal.

- Toggle **Errors**, **Warnings** or **Messages** to narrow the results. The counts describe the whole retained buffer. Errors include exceptions and assertions.
- Erasing the search text preserves your severity choices. **Clear** or `clear-filter` restores all groups.
- Choose **Collapse** to group consecutive repeats. The badge counts the originals.
- Scroll up to read older output. New messages leave the view where you put it. **Jump to latest** resumes following the tail.

On narrow screens, look for **Filter** and **Latest**. The three severity buttons show counts alone, in order from left to right for errors, warnings and messages.

The timestamp shows UTC. Select text in a row and copy it with Ctrl + C or Command + C. For a whole transcript run `copy-log`. Use `copy-log 10` for the last ten lines. See
[Built-in commands](builtins.md), [Paste](paste.md) and [Undo](undo.md).

## Open from a button

Save this as `OpenConsole.cs`, add the component to a GameObject, and drag your terminal into the **Terminal** field. Connect a button's click handler to `OpenConsole.Toggle`. You
can also call `ToggleSmall()`, `ToggleFull()` or `Close()` directly on the terminal.

```csharp
using UnityEngine;
using WallstopStudios.DxCommandTerminal.UI;

public sealed class OpenConsole : MonoBehaviour
{
    [SerializeField]
    private TerminalUI terminal = null;

    public void Toggle()
    {
        if (terminal != null)
        {
            terminal.ToggleSmall();
        }
    }
}
```

To open a specific tab in code, call `terminal.SetState(TerminalState.OpenFull)` and then `terminal.SelectTab(TerminalTab.Actions)`. For a separate command bar, see
[Quick launch](palette.md).
