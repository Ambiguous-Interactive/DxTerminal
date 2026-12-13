# Watches

A watch samples a value without writing a new log entry every frame. Open **Watches** to see the latest readings. Pin the ones you want to keep on screen while playing.

## Try the two built-ins

| Command       | Result                                                  |
| ------------- | ------------------------------------------------------- |
| `watches`     | List visible watches and their last readings.           |
| `watch fps`   | Pin the frame rate calculated from unscaled delta time. |
| `watch frame` | Pin Unity's frame counter.                              |
| `unwatch fps` | Remove the frame rate from the HUD.                     |

The table leaves room for pinned values beside it on wide screens and above or below it on narrow screens. With **Watches** open, the HUD shows only the rows that fit. Scroll the
table to see every value. Closing the terminal restores the configured HUD row limit.

If the HUD stays hidden after you close the terminal, check **Watches HUD Enabled**, the corner and the row limit in [Settings](settings.md).

## Expose a game value

Save this as `ScoreWatch.cs`, attach it to an active GameObject and change **Score** in the Inspector during Play Mode. Run `watch score` to pin it.

```csharp
using UnityEngine;
using WallstopStudios.DxCommandTerminal.Backend;

public sealed class ScoreWatch : MonoBehaviour
{
    [SerializeField]
    private int score = 0;

    private WatchHandle _watch;

    private void OnEnable()
    {
        _watch = Terminal.Watch("score", ReadScore, source: "Game", format: "N0");
    }

    private int ReadScore()
    {
        return score;
    }

    private void OnDisable()
    {
        _watch?.Dispose();
        _watch = null;
    }
}
```

Choose a unique name and release the handle when its owner goes away. Custom watches default to the Developer tier. Pass `tier: CommandTier.Player` only for values you intend
players to see.

Getters run on the main thread. Read a field or an already computed value. A scene search or a file read here can interrupt gameplay. The default sampling rate is four times per
second. You can set it between 0.5 and 30 Hz.
