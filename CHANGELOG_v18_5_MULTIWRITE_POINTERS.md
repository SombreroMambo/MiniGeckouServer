# MIYABI v18.5 - Multi-write pointers

- Multi-write now accepts pointers as the address, for example:
    [[10C6C320]+0]+20 00000000
    [[[10B8C28C]+40]+21C]+20 48F995A0
  Write no spaces inside the pointer.
- The pointer is followed at the moment you click Write (so it works after restarts).
- Status shows the real address it wrote to, e.g. "OK (2493EFE0)".
- Restore follows the pointer too.
- Normal 8-digit addresses work exactly like before.
