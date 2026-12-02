# Links in manuals

What a button in a Wii U manual can open besides the manual's own pages.

**In short:** an XHTML manual can open websites with a plain `http` or `https` link. A manual can't open another app (eShop, Miiverse, System Settings or a game). A normal manual can only jump to places in itself.

## Adding a web link

In an XHTML manual, a plain link is enough. The editor's **Web link…** button adds one for you:

```html
<a href="https://example.com/">Open website</a>
```

Retail manuals use the same kind of link, styled with their own CSS and icons. Super Mario Maker's European manual, for example, has an "Open Nintendo website" button on its amiibo page.

Keep in mind that the console's browser is old: many websites now need newer encryption than it supports, so link to pages you have opened on a Wii U.

## What the manual viewer does with a link

XHTML manuals are shown by the Internet Browser, in a manual mode.

| Link | What happens |
|---|---|
| Another page of the manual, or `#part` | Opens in the manual |
| `http:`, `https:` | Opens the website in the browser |
| `http:`, `https:` in an `<iframe>` | Loads inside the page |
| `file:`, `about:`, `data:` | Opens like a page of the manual |
| Anything else (`mailto:`, `tel:`, an app's own scheme) | Shows an error message; nothing opens |

Before it opens a website, the viewer checks for:

- **An internet connection.** Without one it shows "An internet connection is required to access websites. Please set up a connection in System Settings."
- **Parental Controls.** If they restrict the browser, it shows "The internet browser cannot access the website due to a Parental Controls restriction."

## Opening another app

A manual can't open another app: no address or script function leads to one. The viewer only leaves the manual through its own buttons and messages:

| Goes to | When |
|---|---|
| The game | The viewer's Close button, or after an error |
| System Settings, Data Management | From the viewer's "not enough free space" message |
| HOME Menu | After an error |

The other way round does work: a game can open its own manual at a given page.

## Normal manuals

Their links are areas in `Page_NNN_middle_link.bflyt`. Each is one of three kinds and holds only a number, so there's no place for an address:

| Name | Jumps to |
|---|---|
| `_JumpToPage…` | Another page |
| `_JumpIndex…` | A section listed at the top of the page |
| `_JumpInPage…` | Another place on the same page |

Web addresses in a normal manual can only be shown as text, such as `www.nintendo.com/amiibo`.

## What a page's script can read

| Name | What it is |
|---|---|
| `wiiuEpub.platform` | `"WUP"` |
| `wiiuEpub.region`, `wiiuEpub.language` | The manual's region and language |
| `wiiuEpub.filteringEnabled` | Whether content filtering is on (`true` or `false`) |
