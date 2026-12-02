#include <cstring>

#include <cafe/os.h>
#include <cafe/fs.h>
#include <cafe/mem.h>

/*
SdCardPlugin: SD card access for Unity titles on Wii U. C# side: Assets/WiiU/Runtime/SdCard.cs and SdFileStream.cs.

This file: mounting the card, and reading files that stay safe when the card is pulled.
video.cpp: the H.264 hardware decoder (SdVideo_*, used by SdVideoPlayer).
audio.cpp: the AAC decoder (SdAudio_*, used by SdVideoPlayer and M4aLoader).

Mount
  int  SdCard_Mount()                     mounts the card. FSStatus: 0 = OK. Already mounted = 0.
                                          After a card pull it unmounts the old mount first (see "Card pulled").
  int  SdCard_IsMounted()                 1 if mounted and not known to be pulled.
  int  SdCard_Check()                     1 if mounted and the card answers. 0 = not mounted or pulled.
  int  SdCard_GetMountPath(buf, size)     copies the mount point (normally "/vol/external01"). Length, or -1.
  void SdCard_Unmount()                   unmounts and releases the FS client.

Once mounted, Mono's System.IO works on the mount path too.

Files
  void* SdFile_Open(path, &size, &status) opens a file for reading. NULL + status on failure.
  int   SdFile_Read(file, dst, bytes, pos) reads `bytes` at `pos` into dst (any alignment). Bytes read, or < 0.
  void  SdFile_Close(file)

Use SdFile_* for files read while the game runs. Mono's FileStream crashes (a segfault in MonoIO.Read) when the
card is pulled during a read. These calls return the error instead (FS_RET_ALL_ERROR). After its first error a file
gives no more reads, so there is no retry storm while the card is out.

Card pulled
  SdCard_Check notices that the card is gone and marks it as lost. It does NOT unmount: unmounting invalidates every
  handle still open on the card, and using an invalid handle (even closing it) is a system fatal. Open files only
  return errors until the game has closed them. The next SdCard_Mount then unmounts the old mount and mounts again.
  Each unmount raises a generation counter, and SdFile_Close only frees (never closes) a handle from before it.

cos.xml
  The title needs SD access in FS permission group 11 (Assets/WiiU/Editor/WiiUSdCardCosPatch.cs sets it).
  Without it, FSGetMountSource returns FS_STATUS_END (-2) and FSMount can return FS_STATUS_PERMISSION_ERROR (-10).
*/

extern "C" {

int rpl_entry(void* handle, int reason)
{
    OSReport("PLUGIN: SdCard. handle:%p, reason:%d\n", handle, reason);
    return 0;
}

// ------------------------------------------------------------------ mount

// The mount stays valid only while the client is registered, so the client is kept for the process lifetime.
static FSClient     s_client __attribute__((aligned(64)));
static FSCmdBlock   s_block  __attribute__((aligned(64)));
static char         s_mountPath[FS_MAX_MOUNTPATH_SIZE];
static int          s_clientAdded = 0;
static int          s_mounted = 0;
static int          s_lost = 0;          // mounted, but the card was pulled: unmounted by the next SdCard_Mount
static volatile u32 s_mountGen = 1;      // raised by every unmount: handles opened before it must not be touched

static void UnmountNow()
{
    if (!s_mounted) return;
    FSStatus st = FSUnmount(&s_client, &s_block, s_mountPath, FS_RET_ALL_ERROR);
    OSReport("PLUGIN: SdCard unmounted %s (%d)\n", s_mountPath, st);
    s_mounted = 0;
    s_lost = 0;
    s_mountGen++;
}

int SdCard_Mount()
{
    if (s_mounted && !s_lost)
        return FS_STATUS_OK;

    // The card was pulled. The game has closed its files by now (it asks to mount again only after that).
    UnmountNow();

    FSInit();
    if (!s_clientAdded)
    {
        FSStatus st = FSAddClient(&s_client, FS_RET_NO_ERROR);
        if (st != FS_STATUS_OK)
        {
            OSReport("PLUGIN: SdCard FSAddClient failed %d\n", st);
            return st;
        }
        s_clientAdded = 1;
    }
    FSInitCmdBlock(&s_block);

    FSMountSource source;
    std::memset(&source, 0, sizeof(source));
    FSStatus st = FSGetMountSource(&s_client, &s_block, FS_SOURCETYPE_EXTERNAL, &source, FS_RET_ALL_ERROR);
    if (st != FS_STATUS_OK)
    {
        // FS_STATUS_END: no SD card, or no SD permission in cos.xml.
        OSReport("PLUGIN: SdCard FSGetMountSource failed %d\n", st);
        return st;
    }

    std::memset(s_mountPath, 0, sizeof(s_mountPath));
    // FS_RET_ALL_ERROR: a card pulled mid-mount is an error here, not a system halt.
    st = FSMount(&s_client, &s_block, &source, s_mountPath, sizeof(s_mountPath), FS_RET_ALL_ERROR);
    if (st != FS_STATUS_OK && st != FS_STATUS_EXISTS)
    {
        OSReport("PLUGIN: SdCard FSMount failed %d\n", st);
        return st;
    }
    // Already mounted by someone else (FS_STATUS_EXISTS): the conventional path still applies.
    if (s_mountPath[0] == '\0')
        std::strcpy(s_mountPath, "/vol/external01");

    OSReport("PLUGIN: SdCard mounted at %s (status %d)\n", s_mountPath, st);
    s_mounted = 1;
    s_lost = 0;
    return FS_STATUS_OK;
}

int SdCard_IsMounted()
{
    return s_mounted && !s_lost;
}

int SdCard_Check()
{
    if (!s_mounted || s_lost) return 0;
    FSDirHandle dir;
    FSStatus st = FSOpenDir(&s_client, &s_block, s_mountPath, &dir, FS_RET_ALL_ERROR);
    if (st == FS_STATUS_OK)
    {
        FSCloseDir(&s_client, &s_block, dir, FS_RET_ALL_ERROR);
        return 1;
    }
    // Not unmounted here (see "Card pulled" above).
    OSReport("PLUGIN: SdCard %s doesn't answer (%d): card pulled, unmounted on the next mount\n", s_mountPath, st);
    s_lost = 1;
    return 0;
}

int SdCard_GetMountPath(char* buf, int size)
{
    if (!s_mounted || buf == NULL || size <= 0)
        return -1;
    int len = (int)std::strlen(s_mountPath);
    if (len >= size)
        return -1;
    std::memcpy(buf, s_mountPath, len + 1);
    return len;
}

void SdCard_Unmount()
{
    UnmountNow();
    if (s_clientAdded)
    {
        FSDelClient(&s_client, FS_RET_NO_ERROR);
        s_clientAdded = 0;
    }
}

// ------------------------------------------------------------------ files

#define SDFILE_IO 65536   // bytes per FS read

struct SdFile
{
    FSCmdBlock   block;   // one per file: a file is used by one thread at a time (Mp4Demuxer locks per file)
    FSFileHandle handle;
    u32          gen;     // s_mountGen when opened
    int          failed;  // set by the first read error
    u8*          io;      // FS wants 64-byte aligned buffers
};

static void FreeFile(SdFile* f)
{
    if (f == NULL) return;
    if (f->io != NULL) MEMFreeToDefaultHeap(f->io);
    MEMFreeToDefaultHeap(f);
}

void* SdFile_Open(const char* path, u32* size, int* status)
{
    if (size == NULL || status == NULL) return NULL;
    *size = 0;
    *status = FS_STATUS_OK;
    if (path == NULL) { *status = FS_STATUS_FATAL_ERROR; return NULL; }
    if (!s_mounted || s_lost) { *status = FS_STATUS_MEDIA_NOT_READY; return NULL; }

    SdFile* f = (SdFile*)MEMAllocFromDefaultHeapEx(sizeof(SdFile), 64);
    if (f == NULL) { *status = FS_STATUS_FATAL_ERROR; return NULL; }
    std::memset(f, 0, sizeof(SdFile));
    f->io = (u8*)MEMAllocFromDefaultHeapEx(SDFILE_IO, 64);
    if (f->io == NULL) { FreeFile(f); *status = FS_STATUS_FATAL_ERROR; return NULL; }
    f->gen = s_mountGen;
    FSInitCmdBlock(&f->block);

    FSStatus st = FSOpenFile(&s_client, &f->block, path, "r", &f->handle, FS_RET_ALL_ERROR);
    if (st != FS_STATUS_OK) { FreeFile(f); *status = st; return NULL; }

    FSStat stat;
    st = FSGetStatFile(&s_client, &f->block, f->handle, &stat, FS_RET_ALL_ERROR);
    if (st != FS_STATUS_OK)
    {
        FSCloseFile(&s_client, &f->block, f->handle, FS_RET_ALL_ERROR);
        FreeFile(f);
        *status = st;
        return NULL;
    }
    *size = stat.size;
    return f;
}

int SdFile_Read(void* file, u8* dst, u32 bytes, u32 pos)
{
    SdFile* f = (SdFile*)file;
    if (f == NULL || (dst == NULL && bytes > 0)) return FS_STATUS_FATAL_ERROR;
    if (bytes > 0x7FFFFFFF) bytes = 0x7FFFFFFF;   // the result is an int
    if (f->failed || f->gen != s_mountGen || s_lost) return FS_STATUS_MEDIA_NOT_READY;

    u32 done = 0;
    while (done < bytes)
    {
        u32 n = bytes - done;
        if (n > SDFILE_IO) n = SDFILE_IO;
        FSStatus r = FSReadFileWithPos(&s_client, &f->block, f->io, 1, n, pos + done, f->handle, 0, FS_RET_ALL_ERROR);
        if (r < 0)
        {
            f->failed = 1;
            OSReport("PLUGIN: SdFile read failed %d, no more reads from this file\n", (int)r);
            return done > 0 ? (int)done : (int)r;
        }
        if (r == 0) break;                      // end of file
        std::memcpy(dst + done, f->io, (u32)r);
        done += (u32)r;
        if ((u32)r < n) break;                  // end of file
    }
    return (int)done;
}

void SdFile_Close(void* file)
{
    SdFile* f = (SdFile*)file;
    if (f == NULL) return;
    // A handle from before an unmount is invalid, and closing it is a system fatal: it's only freed.
    if (f->gen == s_mountGen) FSCloseFile(&s_client, &f->block, f->handle, FS_RET_ALL_ERROR);
    FreeFile(f);
}

}
