# Mambo v17 - Address tools rounds 2-5

New files: TesterLive.cs, CodeTabExtras.cs, FinderTab.cs, MyCodes.cs, Comfort.cs
Changed: Form1.cs (2 new tabs + one wiring line), AddressTester.cs, CodeTab.cs, TesterSafety.cs, TesterQueue.cs
Every feature can be switched off in Address Tester > Settings.

## Round 2 - live values (Address Tester)
- **Watch tab:** live values, min/max, changes per second and last change time. Freeze checkbox with its own value, Alert checkbox (sound + log + history).
- **Live graph:** up to 3 selected rows at once.
- **Nearby Memory "Live":** changing values light up orange. "Selected To Watch" adds rows to the Watch tab.
- **Recent addresses:** address boxes suggest recent addresses.
- **Drag and drop:** drag a row from any table onto an address box.

## Round 3 - Code tab
- **Names:** "Name It..." for values and functions. Names show in the disassembly, Who Uses It, Values In Function, Nearby Memory, Watch, Finder and notes.
- **Function view:** shows the text a function uses ("uses text Adjuster200cc") and a summary (values read, multiplied, writes, calls, callers).
- **Calls tab:** what the function calls and who calls it. There is also a "Who Calls This" button.
- **Navigation:** Bookmarks tab, Back / Forward.
- **Patching:** Patch NOP / Return / Word, plus Undo Patches. The plugin may refuse to change game code; the log tells you.
- **Searches:** instruction text search (wildcard *) and object-offset search (+0x1A4).
- **Disassembly display:** colours per instruction type, plus a Jumps column (loop back / skip / target of) and early returns marked.

## Round 4 - Finder tab (new)
- **Search:** exact float, float range, hex/whole number, on-screen number (whole, float, half-words, first byte), or unknown value.
  Narrow down with Changed / Unchanged / Increased / Decreased / Equal Again. "Show" filter for floats, whole numbers, pointers, text and other.
- **Compare:** A read twice to ignore self-changing values, then B. For example 150cc vs 200cc, or Mario vs Bowser.
- **Tables:** rows of 3+ related floats (limit blocks are skipped).
- **Text:** every readable word in an area.
- **Value Names:** e.g. 3 = Peach, shown in Watch and Nearby Memory.

## Round 5 - notes, codes, comfort
- **My Notes:** tags, search box, code function filled in automatically, attachments (double-click to open), editable Note and Tags.
- **Nearby Memory:** "Tested" column, and how many values in the area are already tested.
- **Game profiles:** separate notes, names, codes, queue, watch list and originals per game.
- **My Codes tab (new):** Keep or Once, conditions ("106ADA98 == 3"), random ranges with re-roll, delay, groups as one-click profiles,
  auto-start after connecting, export/import, overlay window. Restore All / F12 stops the codes.
- **Shortcuts:** F1 help, F5 Read, F6 Write Once, F7 Blink, F8 Stop + Restore, F9 Run Value, F10 Works, F11 Nothing.
- **Comfort:** remembers window size and the last tab, hover info on hex values, right-click a tab to pop it out into its own window.

Not compiled in the generation environment.
