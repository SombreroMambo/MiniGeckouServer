# Mambo GUI v16 - FTPiiU File Extraction

Mambo v16 keeps the existing memory tools on the Mambo/TCPGecko connection and replaces the unsupported custom file-system protocol with a direct FTPiiU connection.

## Connections

- **Mambo memory connection:** Wii U IP + port `7333` at the top of the window.
- **FTPiiU file connection:** the same Wii U IP + port `21` in the **Current Game Files** tab.

The file browser never sends `TITLE_INFO`, `FS_LIST`, or `FS_READ` to the Mambo plugin.

## Current Game Files

The tab browses only the current title content exposed by FTPiiU at:

```text
/fs/vol/content
```

The GUI displays that location as:

```text
/vol/content
```

Available actions:

- Test FTPiiU and load the current title content folder.
- Browse folders by double-clicking them.
- Extract selected files or folders.
- Extract the open folder recursively.
- Preserve the remote folder structure locally.
- Cancel an active extraction.
- Use `.part` files so cancelled or failed transfers are not mistaken for completed files.
- Validate the number of bytes transferred when FTPiiU reports a file size.

Extracted files are saved under:

```text
Chosen destination/
└── Current Title Files/
    └── vol/
        └── content/
```

## Wii U setup

1. Put `ftpiiu.wps` in `sd:/wiiu/environments/aroma/plugins/`.
2. Restart the Wii U into Aroma.
3. Open the Aroma plugin menu with `L + D-Pad Down + Minus`.
4. Confirm FTPiiU is enabled.
5. Use the IP and port shown by FTPiiU. This project defaults to `192.168.0.173:21` because that is the console used during setup.
6. Start the title whose `/vol/content` files you want to extract.
7. In Mambo, open **Current Game Files** and click **Test FTP**.

System-file access does not need to be enabled because the tool is restricted to the current title's content mount.

## Build

Open `Mambo.sln` in Visual Studio 2022 with the .NET 8 desktop development workload, then build the project for Windows.

This v16 package is source-only. The .NET SDK was unavailable in the generation environment, so the modified source could not be compiled or runtime-tested. Existing v14 build artifacts were intentionally removed to prevent an outdated executable from being mistaken for v16.


## v16 Projects and Mods
Mambo now creates per-game workspaces under Documents\Mambo\Projects and includes a local SDCafiine mod manager.

## v17 SD card deployment

In the Mods tab, select the SD card root, enter the running game's 16-digit Title ID, select or create a mod, add edited files, and deploy the mod. Mambo creates:

`SD:/sdcafiine/<TITLEID>/<MODNAME>/content/...`

Files extracted through Mambo retain enough folder structure for the Add Edited File action to infer their path below `/vol/content`. For files edited elsewhere, Mambo asks for that relative game path.
