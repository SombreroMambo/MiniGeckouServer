# Mambo v17 Debug Menu Update

- Added a **Debug** menu to the main window.
- Added a separate **Mambo Debug Console** with complete exception details and stack traces.
- Added Copy, Save As, Open Log Folder, and Clear actions for the debug log.
- Debug information is saved persistently to `%LOCALAPPDATA%\Mambo\Logs\Mambo-debug.log`.
- Added global handlers for unhandled Windows Forms, AppDomain, and unobserved task exceptions.
- Normal user-facing logging remains concise, while the debug log retains full diagnostic information.
- Retry exceptions from Mambo TCP commands are recorded in the debug log.
