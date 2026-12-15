# Capture documentation and store images

The publication fixture uses a fixed clock, the typed command samples and three text sizes. Its ten scenes cover the log, Actions, Watches, Quick launch, touch, gamepad, the
Terminal UI Inspector, Setup, build profiles and a theme asset.

## Use a licensed CI run

Reuse a **Unity Tests** run with **capture_graphics** checked. The Unity 6 graphics leg collects the raw frames in the artifact's `media/` directory. To import images from a run on
your current commit, download that artifact and select its folder. Replace the run ID and use the actual Editor version and attempt number.

```sh
gh run download RUN_ID -n unity-6000.5.2f1-1 -D .artifacts/unity
npm run unity:mcp:capture -- --set all --source .artifacts/unity/media
```

This path starts no Editor. If the checkout differs, pass `--revision` with the full SHA from the run and `--output .artifacts/review` to preview the images outside the tracked
directories. Check the run's exact commit before replacing any reference files.

## Use a linked Editor

Open a Unity project with this checkout linked under Packages. Import **Typed Command Builder Examples** and connect the Unity MCP bridge. Use a graphics device. From the
repository root, run one command.

```sh
npm run unity:mcp:capture -- --set all
```

The test filter is `TerminalMediaCaptureTests`. The command requests new frames for the current revision under `.artifacts/media/`. A second command stops if another capture owns
the request. The command checks the revision and requires the complete set of distinct, correctly sized 24-bit RGB frames with valid PNG checksums. If a replacement fails, it
restores earlier files from the same operation.

Only one publication can use an output folder at a time. If a restore fails or a process stops, first confirm the other command has stopped. Check
`.artifacts/capture-publish/.prior/` under the output folder for the previous files. Restore the affected paths and move the recovery folder `.artifacts/capture-publish/` out of
the way before retrying.

| Set      | Destination                           | Output for each of s, m and l                                           |
| -------- | ------------------------------------- | ----------------------------------------------------------------------- |
| baseline | `Tests/Runtime/Capture/Publication~/` | S1 to S6 and E1 to E4 at 397 × 489 and 640 × 360                        |
| docs     | `Documentation~/images/captures/`     | The ten views and a filtered log at 1600 × 900                          |
| store    | `Media~/store/`                       | Six 2400 × 1300 frames under `raw/` plus six captioned 2400 × 1600 PNGs |
| all      | All three destinations                | 111 source frames and 18 captioned copies                               |

In each text size, `S1.png` shows a command, its output, an expanded stack trace and a draft with argument hints. `Search.png` shows the same log tools with an active filter,
grouped repeats and a match marker. Store frame 03 uses this search view.

## Caption assets

The six 2400 × 300 RGB strips in this directory use the caption and icon from the
[Store Media board](https://github.com/Ambiguous-Interactive/DxTerminal/blob/ad2541d953273698ea4f1c5889e5c9fcb67df9b5/handoff/DxTerminal%20Store%20Media.dc.html). Each strip uses
the first screenshot template, its numbered caption, the package's JetBrains Mono Regular and the site's Space Grotesk Bold. The templates are exported at 1× without an alpha
channel. The headings are Typed commands, Actions, Log triage, Watches, Touch and gamepad, and Build profiles.

`tooling~/scripts/compose_store_shots.py` joins each strip to its frame. It resets the PNG filter on the first row after the join, keeping all UI pixels at the captured resolution.
Review the five game views and the build profile panel before uploading any listing.
