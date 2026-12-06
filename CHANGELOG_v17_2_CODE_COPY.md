# Mambo v17.2 - Copy from the Code tab

Not compiled in the generation environment (no .NET SDK there). Build with Restore_and_Build.bat.

New file: CodeCopy.cs. Changed: CodeTab.cs, CodeTabExtras.cs (one line per table + hint text).

Works in every Code tab table: Who Uses It, Disassembly, Values In Function, Calls, Bookmarks.

- Right-click a cell:
  - **Copy <column>: value** (bold) copies exactly the cell you clicked (address, hex, instruction, note...).
  - **Copy <column> of all N selected rows** when several rows are selected (one value per line).
  - **Copy from this row >** lists every column of that row, so you can grab any value directly.
  - **Copy whole row(s)** (tab-separated, pastes into Excel/Sheets as columns), with or without headers.
  - **Select all rows**.
- Right-clicking a row that's already part of a multi-selection keeps the selection.
- **Ctrl+C** copies the clicked cell (for every selected row). **Ctrl+Shift+C** copies whole rows with headers.
- Every copy is confirmed in the log ("Copied: ...").
- Double-click still works as before.

## Code area limit raised
- The Code tab can now load up to 224 MB at once (was 64 MB), so the whole game code area
  02000000 - 10000000 fits in one go. The first download of the full area takes long over Wi-Fi;
  after that the saved copy in Documents\Mambo loads instantly.
