# Mambo v17 - Address Tester round 1

New files: `TesterSafety.cs` (settings, safety, history), `TesterQueue.cs` (Test Queue).
Changed: `AddressTester.cs` (hooks, Shared? column, new tabs), `CodeTab.cs` (scanner + usage index).

## New in the Address Tester
- **Settings tab:** an on/off switch for every feature below. Saved in Documents\Mambo\AddressTesterSettings.json.
- **Stop + Restore All / F12:** stops any test and puts back every value changed this session.
- **Auto-restore:** Write Once can put the original back by itself after X seconds (off by default).
- **Originals remembered:** Restore Original keeps working after closing Mambo (Documents\Mambo\AddressTesterOriginals.json).
  Use Settings > Forget Saved Originals after a game update.
- **Risky-change warnings:** asks first when an address is in the code area, looks like text, or is read by the code in at least 20 places.
- **Restore prompt:** if Mambo closes or the connection drops with values still changed, it offers to restore them on the next connect.
- **Readback check:** after Write Once, tells you when the game puts its own value back.
- **History tab + daily poke log:** every change with its time (Documents\Mambo\PokeLog_<date>.txt). Handy for matching phone videos.
- **Shared? column:** after Load Code in the Code tab, Nearby Memory, Values In Function and the line next to Read show how often the game code reads a value, and how (multiplied, compared...). A value read 20+ times is marked SHARED.
- **Test Queue tab:** add rows with suggested test values (half and triple) from Nearby Memory (select rows, then Selected To Test Queue),
  from Values In Function (Send All To Test Queue) or the current address.
  Limit markers, text, pointers, math constants and shared values are skipped automatically. Common 0/1/-1/0.5 are only added when the code uses them 3 times or less.
  Load a row, press **Run Value** (Blink or Write Once; press again for the next value), then **Works ✓ / Nothing ✗ / Skip**.
  The original comes back, the result goes into My Notes, and the next row loads.
  Addresses marked No effect are not added again.
- **Last test value per address:** filled in again when you Read the address.

Not compiled in the generation environment.
