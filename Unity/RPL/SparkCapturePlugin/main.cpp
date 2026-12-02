#include <cafe/os.h>
#include <cafe/gx2.h>
#include <cafe/vpad.h>

/*
SparkCapturePlugin: SPARK frame capture for Unity titles on the CAT-R (development builds only).
C# side: Assets/WiiU/Debug/SparkCapture.cs.

Unity's release player libraries (the ones a Development build links) contain gx2spark and call GX2DebugCaptureInit at
startup, so the capture library is already registered, provided gx2.rpl accepts it (on a CAT-R that
needs a patched gx2.rpl: see README.md). All that's missing is something that asks for a capture. This plugin does that:

- The GamePad's TV button. Apps never see that button's bit: the system takes it and opens the TV Remote Menu.
  VPADGetTVMenuStatus(0) reports the menu, so its opening (0 -> 1) is the trigger. Press TV to capture, press TV again
  to close the menu. The menu is drawn by the system, so it isn't in the capture.
- SparkCapture_Request() from C#, for any other trigger.

The capture itself starts on Unity's render thread (GX2 isn't thread safe): C# issues SparkCapture_GetEvent() through
GL.IssuePluginEvent every frame, and the render thread calls GX2DebugCaptureFrame when a request is pending.
GX2 then captures from the next GX2SwapScanBuffers to the one after it, and gx2spark writes the .4mp through
/vol/spark (PCFS) to <pcfs-root>\data\save\spark\<prefix>_NNN.4mp. That folder must already exist.

Plugin functions:

int   SparkCapture_Poll()                ~ once per frame on the main thread. Checks the TV menu. Returns 1 when that
                                           started a new request.
void  SparkCapture_Request()             ~ asks for a capture of the next frame.
void *SparkCapture_GetEvent()            ~ the function for GL.IssuePluginEvent. Its argument is ignored.
void  SparkCapture_SetPrefix(prefix)     ~ file name prefix, letters/digits/_/- only, max 31 chars (default "unity").
int   SparkCapture_Count()               ~ captures started so far (this run).
int   SparkCapture_Pending()             ~ 1 while a request waits for the render thread.
*/

extern "C" {

#define PREFIX_MAX 31
#define PATH_HEAD  "/cygdrive/%SAVE_EMU_DIR/spark/"

static volatile u32 s_requested = 0; // written on the main thread
static volatile u32 s_started   = 0; // written on the render thread
static u8   s_menuWasOpen = 0;
static char s_prefix[PREFIX_MAX + 1] = "unity";
static char s_path[96];

static void Append(char *&p, const char *end, const char *s)
{
    while (*s && p < end) *p++ = *s++;
}

// PATH_HEAD + prefix + "_" + three or more digits + ".4mp". No stdio: the player's stdio goes to MULTI host I/O.
static const char *MakePath(u32 n)
{
    char *p = s_path;
    const char *end = s_path + sizeof(s_path) - 1;
    Append(p, end, PATH_HEAD);
    Append(p, end, s_prefix);
    Append(p, end, "_");
    char digits[12];
    int count = 0;
    do { digits[count++] = (char)('0' + n % 10); n /= 10; } while (n != 0 || count < 3);
    while (count > 0 && p < end) *p++ = digits[--count];
    Append(p, end, ".4mp");
    *p = 0;
    return s_path;
}

static void OnEvent(int)
{
    if (s_started == s_requested)
        return;
    s_started = s_requested; // several requests in one frame give one capture
    const char *path = MakePath(s_started);
    OSReport("PLUGIN: SparkCapture %u at %llu us -> %s (core %d)\n",
             s_started, (unsigned long long)OSTicksToMicroseconds(OSGetTime()), path, OSGetCoreId());
    GX2DebugCaptureFrame(path);
}

int rpl_entry(void *handle, int reason)
{
    OSReport("PLUGIN: SparkCapture. handle:%p, reason:%d\n", handle, reason);
    return 0;
}

int SparkCapture_Poll()
{
    u8 open = VPADGetTVMenuStatus(0) == 1;
    int fired = 0;
    if (open && !s_menuWasOpen)
    {
        s_requested++;
        fired = 1;
        OSReport("PLUGIN: SparkCapture TV menu opened, request %u\n", s_requested);
    }
    s_menuWasOpen = open;
    return fired;
}

void SparkCapture_Request()
{
    s_requested++;
    OSReport("PLUGIN: SparkCapture request %u\n", s_requested);
}

void *SparkCapture_GetEvent()
{
    return (void *)OnEvent;
}

void SparkCapture_SetPrefix(const char *prefix)
{
    int n = 0;
    if (prefix)
    {
        for (; prefix[n] && n < PREFIX_MAX; n++)
        {
            char c = prefix[n];
            bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '_' || c == '-';
            s_prefix[n] = ok ? c : '_';
        }
    }
    if (n == 0)
    {
        s_prefix[0] = 'u'; s_prefix[1] = 'n'; s_prefix[2] = 'i'; s_prefix[3] = 't'; s_prefix[4] = 'y';
        n = 5;
    }
    s_prefix[n] = 0;
}

int SparkCapture_Count()
{
    return (int)s_started;
}

int SparkCapture_Pending()
{
    return s_started != s_requested;
}

}
