# FTPiiU connection used by Mambo

Mambo's file browser connects directly to FTPiiU with standard FTP commands:

- `USER` / `PASS`
- `PWD`
- `TYPE I`
- `PASV`
- `MLSD`
- `RETR`
- `QUIT`

The GUI maps its safe visible root `/vol/content` to FTPiiU's actual path `/fs/vol/content`.

## Default values

```text
Wii U IP:   192.168.0.173
Mambo port: 7333
FTPiiU port: 21
```

The Mambo port remains for memory operations. The FTPiiU port is used only by the Current Game Files tab.

## Troubleshooting

- **Connection refused:** FTPiiU is disabled, the Wii U IP changed, or the console and PC are not on the same network.
- **550 / permission error:** launch a Wii U title and keep FTPiiU's default access enabled. The tab only requests `/fs/vol/content`.
- **Empty listing:** the running title may not have mounted content yet; enter the game fully, then refresh.
- **Transfer interrupted:** the incomplete `.part` file is removed automatically. Start the extraction again.
