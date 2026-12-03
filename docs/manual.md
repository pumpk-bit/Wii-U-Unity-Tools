# Wii U Manual

Shows the build's e-manual (`meta/Manual.bfma`) and makes new ones.

## Two kinds

| | Normal | XHTML |
|---|---|---|
| Opened by | the e-Manual app | the console's browser |
| Title ID | any outside the XHTML range | `000500001F600000` to `000500001F6FFF00`, plus the retail ones below; otherwise the console shows error 150-1021 |
| Pages | text, headings, bullets, pictures, button symbols | the same plus colors, video, music, web links, or any XHTML and CSS |
| Limits | 50 pages and 50 categories per language | |

When an XHTML manual needs a different title ID, the app asks for one: the Unity project's, a new one, or one you pick. It's written into `code/app.xml`, `meta/meta.xml` and, if you choose, the Unity project (Unity must be closed). A new ID makes the game a different title on the console, with its own save data.

These retail games have XHTML manuals (IDs from [WiiUBrew's title database](https://wiiubrew.org/wiki/Title_database)). Don't reuse their IDs: the app warns when you enter one and never generates one.

| | Japan | Americas | Europe |
|---|---|---|---|
| Super Mario Maker | `000500001018DB00` | `000500001018DC00` | `000500001018DD00` |
| Super Mario Maker (Media) | `000500001F600600` | `000500001F600700` | `000500001F600800` |
| Paper Mario: Color Splash | `000500001F600900` | `000500001F600A00` | `000500001F600B00` |

## Making a manual

Manuals are saved as you type, in `%APPDATA%\WiiU-Unity-Tools\Manuals` (or the folder set on the Settings page). Each is a folder with `manual.json`, a text file per language (such as `USA_en.txt`) or a folder of XHTML files, and a `pictures` folder.

- **New…** starts a manual with a few pages.
- **Import…** takes a `.bfma` of either kind, an `.epub`, web pages (`.html`) or text files in the `wiiumeta.py` format.
- **Demo ▾** opens one of four demo manuals, where each page explains a feature: Demo (normal), a normal e-manual; Demo (MD), an XHTML manual written as text; and Demo (HTML) and Demo (XHTML), XHTML manuals made of pages, with a page of touch and scripts. It's a copy in your `Manuals` folder that you can change and put in a build.
- **Manual ▾** adds, imports and removes languages, changes the look and the kind, and can turn a language of an XHTML manual into XHTML files to edit freely.

The editor shows categories and pages on the left, the text in the middle and a preview on the right. In the text:

| Write | For |
|---|---|
| `## Heading` | a heading |
| `- item` | a bullet |
| `{A}` | a button symbol |
| `[img: pictures/x.png 300]` | a picture, with its width |
| `[video: videos/x.mp4 640]` | a video (XHTML) |
| `[video: videos/x.mp4 640 full]` | a video with a button to show it on the whole screen (XHTML) |
| `[link: https://example.com Text]` | a button that opens a website (XHTML) |

The preview is approximate: the console has its own font and an older browser. The XHTML preview runs Edge or Chrome without a window, so scripts and animations work; the mouse acts as a finger. It only loads the manual's own files unless **Internet** is on. In the preview, Esc leaves a video's full screen and F5 loads the page again.

## XHTML extras

- **Video…** adds a video. An MP4 with H.264 (at most High 4.2, 854 × 480, 60 fps, 3 Mbit/s) and AAC-LC stereo or no sound is used as-is; anything else is converted with ffmpeg. **Put in build** lists videos that don't meet these limits.
  - Videos are stored next to the manual as `meta/manual_video_<hash>.mp4`, because the console can't play them from inside `Manual.bfma`. Pages refer to them by their path on the console, which depends on the title ID: after changing the title ID, put the manual in the build again (Make Image reminds you).
  - Make Image includes these videos; Unity's `createMaster.cmd` leaves them out.
  - The console's browser crashes on a `<video>` tag without attributes: in your own pages give it at least one, such as a class.
- **Music…** makes the background music (`bgm.sqsa`) from any sound file: 32 kHz stereo, at most 140 s (longer music is silent on the console). The **Music** check box plays it while you edit.
- **Web link…** adds a link that opens a website in the console's browser. See [Links in manuals](MANUAL_LINKS.md) for what links can open.

## Putting it in the build

**Put in build** makes `meta/Manual.bfma`. It asks first when a normal manual is over the 50-page limit, or the file is over 112 MiB (the most Nintendo's Master Editor accepts). It also asks when the manual has no language for a region, whatever regions the build is for, since a region-free console runs any game. A console opens the manual of its own region: an XHTML manual without one crashes the console's browser, and a normal one shows error 150-1021. **Add copies** adds a copy of an existing language for each such region. **Don't show this again** turns the warning off; the Settings page turns it back on. Within a region, a missing language is fine: the console picks another one of that region. The previous manual is kept in `_MetaBackup`. Make a new image afterwards.

A normal manual is built from the SDK's default manual, so the Cafe SDK must be found. Pictures, music and videos need ffmpeg.

An imported normal manual keeps its original layout: unchanged pages are kept byte for byte, and changed words are fitted into the original layout where possible. A page that no longer fits gets the app's own layout; **Manual ▾ > Put this page back as it was imported** undoes that.

Limits: 50,000 characters per page, 500 pages per manual, 1,000,000 characters per XHTML file edited here. Longer imported text is cut, and the complete text is kept as `<language> (before).txt`.
