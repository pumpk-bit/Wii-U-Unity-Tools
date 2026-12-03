# Icon, Boot Sound, Boot Logo and Boot Movie

The files in the build's `meta` folder that the Wii U Menu shows. Each page shows the build's current file, makes a new one from a picture, sound or video (with ffmpeg), and **Put in build** saves it. The previous file is kept in the build's `_MetaBackup` folder. Make a new image afterwards.

You can choose a file, click the empty area, or drop a file on the page. Conversions happen in a temporary folder that is deleted when you leave the page.

## Icon

The game's icon on the Wii U Menu, `meta/iconTex.tga` (128 × 128). The page says when it's still the SDK's DUMMY icon. Any picture ffmpeg can read works, and `.ico` files (their 128 × 128 image, or the next larger one).

- Choose **Fill and crop**, **Whole picture** or **Stretch**. Drag to move the picture, zoom with the mouse wheel or the slider. A background color fills transparent areas.
- **Result** shows the icon at its real size.
- **Save as…** writes a TGA or PNG.

## Boot Sound

`meta/bootSound.btsnd`, played while the title starts. Made from any sound or video file, or a `.btsnd` from another build: 48 kHz stereo, at most 20 s.

- Set the start, length, fade-out, volume and loop point. In the waveform:
  - drag the edges of the blue area to trim, drag inside it to move it, or click outside it to move it there;
  - double-click inside it, or drag the loop line, to set the loop point;
  - right-click for **Play from here**, **Start here**, **End here** and **Loop from here**.
- A loop point stored in a WAV or `.btsnd` is used as the starting value.
- **Play** plays it, followed by the looped part once more.
- **Save as…** writes a `.btsnd` or WAV.

## Boot Logo and Boot Movie

While the title starts, the logo is shown at the top of the GamePad and the movie plays on the TV. The Boot Logo page works like the Icon page; the Boot Movie page plays the current and the new movie (click one to play or pause it, or its bar to seek).

- **Boot Logo** (`meta/bootLogoTex.tga`): made into a 170 × 42, 32-bit uncompressed TGA.
- **Boot Movie** (`meta/bootMovie.h264`): set the start and length (5 s by default). It's made into a 256 × 128, 29.97 fps H.264 movie under 78,000 bytes, so longer movies look rougher.

The Wii U Menu accepts:

| | Works | Fails |
|---|---|---|
| Movie size | at most 80,696 bytes (the size of the SDK's movie) | larger: error 157-9999 |
| Movie resolution | 256 × 128 | 512 × 256 and 1280 × 720 crash the Wii U Menu |
| Movie length | up to 60 s, at 29.97 or 59.94 fps | the game only starts once the movie is over |
| Logo | uncompressed TGA of at most 28,604 bytes; 24-bit, smaller, and either row order also work | larger: error 157-9999; RLE-compressed crashes the Wii U Menu |

The Overview warns about a logo or movie the Wii U Menu wouldn't accept.

On a console, an installed update's `meta` folder is used when there is one. A file copied there over FTP is lost if the console crashes before saving it, so restart the console normally once after copying.

## Also for new builds

If the Unity project has the editor script `Assets/Editor/WiiUMetaFiles.cs` (copy it from this repository's [`Unity/Assets/Editor`](../Unity/Assets/Editor/WiiUMetaFiles.cs), together with `Unity/Assets/WiiU/Runtime/WavLoader.cs`, which it uses), it keeps one set of meta files for the project: it copies what is in the project's `WiiUMeta` folder into every new build. The Icon, Boot Sound and Wii U Manual pages then show **Also for new builds**, which puts the file in that folder too. A title ID in `WiiUMeta/TitleID.txt` is used for new builds instead of Unity's own setting. The Boot Logo and Boot Movie pages don't offer this.
