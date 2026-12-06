# Mambo v17.8 - see every value in all forms

- New bar at the very bottom of the window: click a value in ANY list (Search, Read/Write, Pointers,
  Cheats, Address Tester...) or type/select one in ANY box, and it shows:
  Hex | Dec (and signed) | Float | Text (4 letters).
  For a typed whole number it also shows what that number is as a float (e.g. 127500 = hex 47F90600).
- Hover any cell in any list: same info in a tooltip.
- Right-click the bar: Copy Hex / Copy Whole Number / Copy Float.

Also in this zip (from before, in case you didn't copy them yet):
- CheatsTab.cs: Save button in the Cheats top bar + Ctrl+S.
- Program.cs: no "FAILED ... I/O operation aborted" message after a console restart.

Changed files: AllForms.cs (new), Comfort.cs (turns the bar on), Form1.cs (title v17.8), CheatsTab.cs, Program.cs.
