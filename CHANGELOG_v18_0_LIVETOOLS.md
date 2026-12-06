# MIYABI v18.0 - Live Tools

New tab **Live Tools** (needs the MiniGeckou v6 plugin, MiniGeckoUServer.wps v0.6.0):

1. **Breakpoint** - write / read / read+write breakpoint on a data address. Shows every instruction
   that touches it (instruction address, the code there, LR, data address, hit count, all 32 registers).
   "Keep catching" re-arms after each hit. Double-click a row = open it in the Code tab.
2. **Copy Every Frame** - copy 1-3 words from A to B about 200x per second, with float offsets.
   Pointers allowed (followed every frame). Example rows: Teleport-to-target, Magnet.
3. **Button Activators** - write only while GamePad buttons are held (Hold) or press to switch (Toggle).
   Kind "Add per second" adds a float while active (flying). Code addresses work too (MIYABI switches them).
   "Hold Buttons..." reads the buttons you hold on the GamePad.
4. **Positions** - X address (+4 Y, +8 Z), live X/Y/Z, 6 save/teleport slots, nudge buttons with a step.
5. **Memory Viewer** - Hex + Float / Float / Hex / Whole number, live (changes turn orange), double-click to write.

Saved in Documents\Mambo: LiveCopies.json, LiveActivators.json, Positions.json.
Button activators read the GamePad only (not the Pro Controller).

# MIYABI v18.1 - Big Dumps

New tab **Big Dumps** (works with MiniGeckou v5 and v6, no plugin change):

1. **Dump** - "Read Regions from Wii U" lists every module (game .rpx + system libraries, code and data)
   and every readable memory area. Tick buttons: Everything / Game Code / Game Code + Data / Heap Only /
   All Modules / None. Ready-made ranges (whole code area, whole heap, heap parts 1-4, first 16 MB,
   MEM1, system memory) and your own ranges. Works for every Wii U game.
   **Game presets**: save the ticked rows under a name for the game that's running (found by title ID);
   they only show up when that game runs. Saved in Documents\Mambo\Dumps\GamePresets.json.
   Dumps code first (it never changes), then data, in 16 MB pieces straight to files, with progress,
   MB/s, time left and Stop Dump. Unreadable bits are skipped (memory map) or filled with zeros and listed.
   Each dump gets its own folder in Documents\Mambo\Dumps with manifest.txt. Optional ZIP.
2. **Compare Dumps** - offline search on two dumps of the same range: changed / unchanged / bigger /
   smaller / equals value; 32-bit, float, 16-bit, 8-bit; several rounds ("only in the last results").
3. **Find Text in Dump** - ASCII and UTF-16, ignore case, shows the text around each hit.

# MIYABI v18.2 - Game recognition

- When you click Connect, MIYABI reads the running game's own name, title ID and product code
  (plugin MiniGeckou v6.1, command TITLEINFO, from the game's meta.xml through nn_acp).
  Works for every Wii U game: disc, eShop, any region, homebrew. No internet needed.
- Names are remembered in Documents\Mambo\TitleNames.json, so even an older plugin (TITLE only)
  shows the name of a game MIYABI has seen before. FTPiiU recognition also fills this list.
- "Set Game Name..." button next to the game label, for when nothing else works.
- Big Dumps: dump folders start with the game name, manifest.txt has the game name and product code,
  game presets show the game name.

# MIYABI v18.3
- Breakpoint status shows the plugin's checks: DABR=1/0 (did the Wii U accept it) and how often the catcher ran (plugin v6.4+).
- Memory Viewer selects the exact cell of the address you typed.
- Window title fixed (said v17.9). Big Dumps: a readable block that runs from code into the heap is labelled "Code + heap"; such dump files are named code+data_....

# MIYABI v18.4
- Finder: "Wait (s)" box. MIYABI counts down before reading, beeps when reading starts and when it's done,
  so you can drive / run / fall in the game while it reads.
- Values like -2 (minus, no dot) are read as the float -2.0 (Memory Viewer, Activators).
