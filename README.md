# Sky-To-Ro
Skylanders Portal to Roblox software.

Players plug a USB Skylanders portal into their Windows PC, run the bridge app, and use their figures in a Roblox game.

## Layout

| Folder | What it is |
| --- | --- |
| `bridge/PortalLister` | Prototype console app: lists every portal (USB HID 0x1430:0x0150) and prints figures as they are added or removed. Tested on a SWAP Force and a Giants Wii portal. |

Planned next: a cloud relay with player pairing, and the Roblox server script that polls it.
