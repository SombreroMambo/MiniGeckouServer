# Mambo v17 - Address Tester tab

New tab **Address Tester** (second tab, next to Read / Write). Code is in `AddressTester.cs`.
Only two lines changed in `Form1.cs`: `Form1` is now `partial`, and the new tab is added in `BuildUi`.

- **Blink:** switches the address between your test value and the original, so whatever flickers in-game is linked to it.
- **Sweep:** walks through float values (for example 0.5 to 5 and back) to show what grows or shrinks.
- **Freeze / Write Once:** keeps writing the test value, or writes it a single time.
- **Hold:** rewrites the value about 10 times a second, for values the game resets every frame.
- **Stop + Restore Original / Stop + Keep Value:** closing Mambo while a test runs also restores the original.
- **Short hex values:** filled with zeros on the right (3F8 = 3F800000 = 1.0, 42 = 42000000 = 32.0).
- **Nearby Memory:** dumps 32 words around the address and guesses what they are (X/Y/Z, colors, text, pointers).
- **What Else Changed:** takes 2 snapshots before (so values that change by themselves are ignored), writes the test value, takes a 3rd snapshot, then restores. Lists every value that changed because of yours. Range is 64 KB to 64 MB around the address.
- **Who Points Here:** searches memory for pointers to the address, or to the start of the object it is in (look-back is adjustable). Shows which bigger structure owns the value.
- **Files Loaded:** needs the separate `MamboFileLog.wps` plugin (port 7334). "Freeze Value + Record Files" freezes the test value, records every file the game opens meanwhile, then restores. "Record Only" records without changing anything, for comparison. Live view, filter, and hide repeats are included.
- **My Notes:** saved in Documents\Mambo\AddressTesterNotes.json.
- **Original values:** shared with Read / Write, so Restore Original works in both tabs.

Uses the existing plugin commands only (READ32, WRITE32, DUMP). Not compiled in the generation environment.
