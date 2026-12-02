# Build Settings

Changes the open build's `code/app.xml`, `meta/meta.xml` and `code/cos.xml`. Nothing is written until you press **Save**, and then only the values you changed; the rest of each file stays byte for byte. The previous files are kept in the build's `_XmlBackup` folder. Make a new image afterwards.

| Section | Contains |
|---|---|
| Title | Title ID (and which kind of [manual](manual.md) works with it), group ID, product code, company code, OS version |
| Names | Long name, short name and publisher, for all 12 languages at once or one at a time |
| Region, Save data, Age ratings | Save sizes as `4 MB` or `512 KB`; a rating is an age, *Not rated* or *Not used* |
| Console | `drc_use`, `e_manual`, `network_use`, `online_account_use` |
| Memory and SD card (`cos.xml`) | `max_codesize` (224 MB at most), file system permissions, `overlay_arena` |

Hover over a field to see what it means.

**Title ID:** a new title ID also sets the group ID to the title's unique ID (`000500001F6FF000` gives `000F6FF0`), unless you typed one yourself. Don't keep Unity's default `0005000011000000`: every Unity game has it, so one replaces another on the console.

**Also in the Unity project** (on by default) writes the title ID, group ID and save sizes into `ProjectSettings.asset` too, so new builds get them. Unity must be closed for this. When the project's values differ from the build's, the page says so.

**SD card:** the permission only lets the title open the card. Using it from Unity also needs an SD card plugin in `code`, such as [SdCardPlugin](../Unity/RPL/README.md); the page tells you when there isn't one.

**`overlay_arena`:** Unity doesn't use that memory, so the game doesn't get more RAM from it; only your own code can use it (see [OverlayArenaPlugin](../Unity/RPL/OverlayArenaPlugin/OVERLAY_ARENA.md)). Disable the HOME Menu while it's in use: the Wii U takes the memory back when the HOME Menu opens.
