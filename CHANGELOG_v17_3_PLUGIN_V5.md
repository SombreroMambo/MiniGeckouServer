# Mambo v17.3 - uses MiniGeckou Server v5

Not compiled in the generation environment (no .NET SDK there). Build with Restore_and_Build.bat.
New file: PluginV5.cs. Changed: SearchScan.cs, CodeTab.cs, Form1.cs (connect message).

Everything falls back to the old way automatically when the old v4 plugin is still installed.

- Code patches (Patch: NOP / Return / Word, Undo Patches) work without crashing: the v5 plugin writes
  code addresses (01000000-10000000) with kernel access when Mambo sends WRITE32.
- Faster memory reads everywhere (Search, Dump, Code tab load, Finder, Address Tester): DUMPBIN sends raw bytes
  instead of hex text.
- Quick search: First Scan with Exact / Greater / Less / Between (Float, Hex, Dec) runs on the Wii U itself and only
  the matches come back. With more than 1,000,000 matches it does the normal scan instead.
- Code tab: **Detect Code Area** asks the Wii U where the game's code is (MODULES, or MEMMAP as backup) and fills it in.
- The connect message shows the plugin version.

## v17.4
- Full scans (First Scan / Next Scan in big mode) skip memory that can't be read (e.g. 4E000000-50000000)
  instead of stopping with "Nothing was kept".
