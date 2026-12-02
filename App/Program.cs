namespace WiiUUnityTools;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        // Before any window exists: an error the pages don't expect is shown instead of ending the app without a word.
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => ShowError(e.Exception, ending: false);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => ShowError(e.ExceptionObject as Exception, ending: true);
        ApplicationConfiguration.Initialize();
        Theme.Apply(AppSettings.Load().Theme);
        _ = Task.Run(TempFolder.CleanUp);
        // Once, so that the Cafe SDK and what retail images need can be set before anything else.
        if (!AppSettings.Load().SetupSeen)
        {
            using var setup = new SetupForm();
            setup.ShowDialog();
        }
        // The main window needs a build to work on.
        using var start = new StartForm(AppSettings.Load());
        if (start.ShowDialog() != DialogResult.OK) return;
        Application.Run(new MainForm(start.Game!, start.Build!));
    }

    private static void ShowError(Exception? error, bool ending)
    {
        var what = error?.ToString() ?? "An unknown error.";
        var text = ending
            ? $"Something went wrong, and the app has to close.\n\n{what}"
            : $"Something went wrong. The app keeps running, but check that your last change was saved.\n\n{what}";
        try { MessageBox.Show(text, "WiiU-Unity-Tools", MessageBoxButtons.OK, MessageBoxIcon.Error); }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
    }
}
