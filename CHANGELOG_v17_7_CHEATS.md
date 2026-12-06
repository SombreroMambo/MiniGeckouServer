# Mambo v17.7 - Cheats tab (multi-line codes)

New tab **Cheats** (next to My Codes):

- One cheat = a name + many lines `ADDRESS VALUE` that switch on and off **together**.
- Values: 8 hex digits (`48074435`), `1.5f` for a float (with a dot), `#123` for a whole number.
- Addresses can be pointers like `[10B8CA20]+58`.
- Lines starting with `#` or `//` are ignored (notes).
- **Normal (OFF)** lines are written back (bottom line first) when you untick a cheat while "Cheats active" is on.
  Leave them empty and Mambo reads the real values just before its first write.
- Keep = rewritten twice a second while on. Once = written one time (enough for code patches).
- If a pointer in a cheat is not valid right now, nothing of that cheat is written (half a cheat can crash).
- Buttons: New Cheat, Duplicate, Remove, Up/Down, Import, Export, All Off (write normal),
  Read normal values now, Write ON once, Write OFF once.
- Import also takes a **My Codes** JSON: codes with the same Group whose names contain "/" (like "1/3") become one cheat.
- All cheats start unticked when Mambo opens.
- Restore All (F12) also stops the Cheats engine.

Changed files: CheatsTab.cs (new), Form1.cs (tab + title v17.7), TesterSafety.cs (F12 stops Cheats).
