# Mambo v17.1 - Search fix

Not compiled or tested in the generation environment (no .NET SDK there). Build it with Restore_and_Build.bat.

## Fixed: "System.OutOfMemoryException" on Next Scan
- Old: the snapshot was a Dictionary with one entry per address (67 million entries for 10000000-20000000,
  well over 1 GB), and Next Scan built a second one next to it.
- New: while there are more than 1,000,000 candidates, RAM only holds 1 bit per address (8 MB for 256 MB)
  and the old values are kept in a temp file (%TEMP%\Mambo_search_<id>.bin). The file is deleted on
  Reset Scan, on a new First Scan and when Mambo closes.
- At 1,000,000 or fewer candidates Mambo switches to the normal result list. Next Scan then only reads
  the memory around those addresses.
- Big-mode Next Scans skip 16 MB parts that have no candidates left.

## Fixed: slow DUMP reading (affects Search, Dump, Finder, Code tab, Address Tester)
- Old: after every network read, the whole reply text so far was copied and searched again.
  A 16 MB chunk is about 32 MB of hex text, so each chunk got slower and slower.
- New: the hex is parsed as it arrives, straight into a byte array.

## Changed: Next Scan always filters the current results
- Old: Next Scan with Exact / Greater / Less / Between started a brand new scan, and Decreased after a
  Between scan failed ("no snapshot").
- New: every search type works on Next Scan and filters the current results, so you can mix
  Between -> Decreased -> Unchanged -> ...
- First Scan always starts a new search. First Scan with Changed/Unchanged/Increased/Decreased
  saves everything (same as Unknown Initial Value).
- Next Scan with Unknown Initial Value keeps all results and only refreshes their values.
- Stop Scan or a read error during Next Scan: the part that was not checked yet is kept unchanged.
- Starting a scan while another one runs is blocked.

## Not changed
- Chunk MB maximum stays 16 (MaxDumpChunkLength, the plugin limit).
