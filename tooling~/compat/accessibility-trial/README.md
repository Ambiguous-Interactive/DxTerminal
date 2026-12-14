# Screen reader trial for Unity 6

This is the two-day [T9 trial](https://github.com/Ambiguous-Interactive/DxTerminal/issues/339). Use disposable projects and synthetic commands. A reader can say the error message
and the contents of the input field out loud.

## Check the tree in CI

The trial sets `DX_READER_TRIAL=true` for the Unity 6 graphics job. It stages the accessibility module and the two files in this folder in the temporary test project. Check the
Play Mode result for `ScreenReaderTrialMapsVisibleControls` and save `reader.json` with the run ID, revision, runner, Editor and resolution.

The test checks the tree without setting it as the active hierarchy. After eight warmups, divide the 1,000 raw times by the clock frequency. Report median, p95 and maximum in
microseconds. Measure allocations in a separate 1,000 updates. A negative control value means the byte counter was unavailable. These measurements cover a stable log view. They
exclude speech, the device loop, the initial snapshot and the cost of changing tabs.

## Check speech on devices

1. Use a clean Unity 6 project with the terminal, a way to open it by touch, and two harmless commands in the same Actions group. Include a command with a required argument. Enable
   the built-in Accessibility module (`com.unity.modules.accessibility`).
2. Copy only [TerminalReaderTrial.cs](TerminalReaderTrial.cs) into Assets. Add the component to the object with TerminalUI and UIDocument. Make a development build. Keep this trial
   out of release builds.
3. Use TalkBack on Android and VoiceOver on iOS. Record the device, OS, reader version, build, language, orientation and text size. Start once with speech on, then turn it off and
   back on while the terminal is open.
4. Open Log. Write an error, an exception with a different message and a stack trace, then a normal log line. Navigate to **Newest error**. Record the spoken text. Check for the
   exception message, an absent trace, and removal of the node after Clear.
5. Move to **Command input**. Activate it, type `help`, and check focus, keyboard access and the spoken value.
6. Open Actions. Check that each visible **Run** includes its command name. Try a disabled button, provide the required argument, then run once. Scroll the card off screen and
   switch tabs. Check for stale controls or duplicate runs. Repeat after rotation.
7. Close the terminal. Check that its nodes disappear. Reopen it with another hierarchy already active. Confirm that the other tree stays active and still responds.

## Decision record

For each device, record the exact phrases, missing or repeated announcements, focus order, activation counts and observed latency. Take a device profile with the reader on and off.
Keep those timings separate from the CI values.

The component polls at most five times a second. It rebuilds the tree when the visible controls change, which can move focus. It cannot merge a host tree, announce arbitrary log
history or expose every text editing operation. The error uses the visible error counter as its target. Earlier Unity 6 versions expose the input as a button that requests focus.

Defer product integration until both speech checks and a cost review pass. Keep missing device results marked pending. A passing tree test cannot confirm what a person heard.
