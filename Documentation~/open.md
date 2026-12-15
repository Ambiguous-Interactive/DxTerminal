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

### Record a shortcut

1. Select the terminal in your scene and expand **Input** in the **Terminal UI** inspector.
2. Choose **Record** beside the shortcut you want to change. Press a key, optionally with Ctrl, Shift or both. Press Escape to cancel.
3. Save the scene. Enter Play Mode and try the new shortcut.

**Record** does not accept Alt or Command as modifiers. If you press either one, the previous shortcut stays in place. Release the key and try again.

Recording a toggle for the supplied Input System map leaves the shared actions and gamepad chord intact. For a custom action map, edit the bindings on that map.

If Quick launch shows a settings asset, recording a shortcut updates everyone using that asset. A local recording stays on the component, even if you record Ctrl+Space. Choose
**Use project shortcut** to follow the [project default](settings.md) again.

### If typing stops after entering a character with IBus

After you enter a character such as `é` with IBus on Linux, Unity may still report Ctrl or Shift as pressed. If new letters stop appearing, try these steps.

1. Press and release the left Ctrl key.
2. Press and release the left Shift key.
3. Check the command line and retype any missing letters before you press Enter.

These steps restored typing in the terminal and in a plain UI Toolkit text field in a [Unity 6 Linux player on X11](https://github.com/Ambiguous-Interactive/DxTerminal/issues/245).

## Inspect a busy log

Type in **Filter log** or run `find timeout`. Both update the same search. Press `/` on a log row or a tab button to focus the filter. From **Actions** or **Watches**, the shortcut
opens **Log** and keeps your query. In the command line, `/` types a slash. Change `keyBindings.focusSearch` to rebind the shortcut. The tooltip shows the first assigned key. A
wide, empty field also shows short bindings at its right edge.

When the search finds a match, use **Prev** and **Next** or press Shift + Enter and Enter in the filter. The command draft stays intact. The search remains active when you close
and reopen the terminal.

Search ignores letter case and skips command echoes. A tint or underline shows each match in the message. Help cards keep their layout and underline matches. Use **Select text** on
a help card to copy its original text. The search marks stay out of the clipboard.

- Toggle **Errors**, **Warnings** or **Messages** to narrow the results. The counts describe the whole retained buffer. Errors include exceptions and assertions.
- Erasing the search text preserves your severity choices. **Clear** or `clear-filter` restores all groups.
- Choose **Collapse** to group consecutive repeats. The badge counts the originals.
- Scroll up to read older output. New messages leave the view where you put it. **Jump to latest** resumes following the tail.

On narrow screens, look for **Filter** and **Latest**. From left to right, the symbols beside the counts mark errors (■), warnings (▲) and messages (·).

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

## Keep track of visibility

Subscribe to `TerminalUI.Opened` and `TerminalUI.Closed` when you need to pause gameplay or change input maps. Each event receives the terminal that changed state. Resizing an open
terminal leaves both events silent. `CommandPaletteUI` offers equivalent events with the palette as the argument. Unsubscribe when your listener disables.

## Understand the search count

`2 of 3 (1/2)` means two matches among three searchable entries, with the first selected. Search ignores case, command echoes and the search's own replies. The header adds no log
entry. Use `find "two words"` for a phrase. If nothing matches, the filter stays active. `clear-console` removes entries but keeps the query.

Collapse groups adjacent entries with identical text, log type and stack trace. Hidden entries break a group. Counts include every original, so two matches may share one visible
row. F3 and Shift + F3 continue to move between them.

## Copy a selection or transcript

Select an error, assertion or exception to expand its stack trace. **Copy line** copies just the message. **Copy with trace** adds the trace on the next line. If no trace appears,
check [Stack traces](settings.md#defaults) before you reproduce the error.

Drag across a message to select text within one row. The timestamp and severity marker stay outside the selection. `copy-last` and `copy-log` read whole entries from the buffer.
They omit trailing command echoes and stack traces. To inspect a trace use `trace`. Empty output or an invalid count produces a message.

On WebGL and tvOS, the copy commands report `Could not copy`. On other platforms, the terminal reads back the clipboard immediately. A busy clipboard may still return the old
value. If the old value already matched, the terminal cannot tell whether a new write succeeded. See [copy, cut and paste](paste.md).

## Change a shortcut

In **Input > Editing and navigation**, add shortcuts to a route or empty the list to disable it. These bindings cover selection, clipboard operations, undo, log scrolling, search
and palette actions. The input controller owns the terminal toggles. Use separate bindings for the terminal and Quick launch.

```csharp
terminal.keyBindings.copy = new[]
{
    new ConsoleKeyBindings.Shortcut(KeyCode.Insert, EventModifiers.Control),
};
terminal.keyBindings.findNext = System.Array.Empty<ConsoleKeyBindings.Shortcut>();
```

With a text field focused, printable keys enter text. The terminal reserves its toggle bindings, so closing with the backtick clears the line. To type that character in a command,
move the toggle to a function key. Keep Close on a non-printing key such as Escape.
