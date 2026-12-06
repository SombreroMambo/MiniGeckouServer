# Mambo v17.5 - Pointers

## New "Pointers" tab
1. **Pointer Scanner** - for things that move every game start (like Watch Dogs money).
   - Target address + max offset + where to look (button "Use Game Data" fills in the game's fixed data area).
   - Levels 1 or 2 (2 = pointer to a pointer).
   - "Save Candidates" keeps the list (also after closing Mambo).
   - After a restart: type the thing's NEW address, "Re-check Saved" keeps only pointers that still lead to it.
   - "Refresh Values", "Add Selected to My Codes", "To Calculator".
2. **Pointer Calculator**
   - Type a pointer like `[10B8CA20]+58` (2 levels: `[[10B8CA20]+10]+58`), click Follow: every step is shown,
     plus the final address and its value (hex / whole number / float).
   - "Write Once", "To Read/Write", "Add to My Codes".
   - "Work out an offset": fixed address + target address -> offset and the pointer text.
3. **Number Converter / Hex Calculator**: hex <-> whole number <-> float, MK8 minutes:seconds word, A + B / A - B in hex.

## My Codes
- The Address column now also takes a pointer (`[10B8CA20]+58`). Mambo follows it every time, so the code works in every session.
- New "Add Empty Code" button.
- Status shows pointers that are not valid right now (for example still on the title screen).

## Fixes
- Search: Next Scan now redraws the values (the list used to keep showing old values).
- Search: clicking First/Next Scan while not connected now says "NOT CONNECTED" instead of quietly finding nothing.
- My Codes: fixed 'Index was out of range (startIndex)' when the Random column is empty (every normal code).
- Fixed 'No room is available to display rows' (My Codes stopped when a write was logged in a grid on a hidden tab).
- Root fix for "No room is available to display rows": every tab is opened once at startup (in a blink) so every list has its real size,
  lists have a minimum size, and the history list / queue can never stop a write, a code or a scan.
- Window title now says "Mambo v17.5" so you can see the new build is running.
- Pointer scan: level 2 searches in 32 MB pieces, retries when the plugin is busy, and pauses My Codes during a scan.
- Pointer scan rewritten: the fixed data is read once and matched on the PC; level 2 no longer stops after 300 blocks (that cap missed the real chain); results are saved automatically; a re-check with 0 survivors keeps the saved list.
- Pointer scan: Levels 3 (fixed -> block -> block -> target) and a Stop button (keeps and saves what was found).
- Re-check is now much faster: all pointers are followed together and read 1000 at a time (READMANY). No more 'ERR BAD_ADDRESS' spam.
