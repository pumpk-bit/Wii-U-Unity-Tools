# Make Image

Makes an installable image of the open build with the Cafe SDK (found through `CAFE_ROOT` or set on the Settings page). Neither the SDK's path nor the build's may contain a space.

## Kinds of image

| | Contains | Goes to |
|---|---|---|
| **Download Image** | the whole game | the build's `copyToSDCard` folder, as with Unity's `createMaster.cmd` |
| **Update Image** | the changes since a released build | the new build's `patchToSDCard` folder |

For an update, choose the **Base** (the released build) and the **New build** (a full build). The update is made against the base's `Unity-master.wumad`, which is created first if it's missing. Keep that file after a release.

Each can be made for:

- **Devkit**: a CAT-R or CAT-DEV. This is the Cafe SDK's image, unchanged.
- **Retail**: a retail Wii U with signature patches (custom firmware). The devkit image is made first, then repacked into `RetailBuilds\<build>` next to the builds (`RetailBuilds\<build>-patch` for an update), following [CafeSDKDeluxe](https://github.com/RetroAndDev/WiiUCafeSDKDeluxe). This needs CafeSDKDeluxe's `cdecrypt.exe` and `cnuspacker.exe` and the Wii U common key (see [Settings](getting-started.md#settings)).
  - Unlike CafeSDKDeluxe, the app keeps the title version and other settings from `app.xml`.
  - Only games (title IDs starting `00050000`) can be packed.
  - Install a retail update over the retail image of its base.
  - The finished image is checked against the devkit one. Keys are never written to the log.

To install, copy the image's folder to `sd:/install/` and use a title installer (System Config Tool on a devkit, WUP Installer GX2 on a retail console).

## What changes in the build

The title version is written into `code/app.xml` and `meta/meta.xml`. An update also takes its title ID, OS version, `app_type` and `reserved_flag6` from the base, and its `group_id` too if the title ID was different. The previous files are kept in `_XmlBackup`, which is outside `code` and `meta` so the backups don't end up in the image.

**In the image** lists what goes into the image, with the same warnings as the Overview. **Build Settings…** opens the page that changes them.

An earlier image is only replaced once the new one is complete and has the right title ID and version. The tools' output is saved in the build's `temp/make-image.log`.
