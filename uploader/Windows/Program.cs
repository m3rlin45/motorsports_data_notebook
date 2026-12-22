namespace Inferno.Uploader;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        Run(args.Contains("--background", StringComparer.Ordinal));
    }

    private static void Run(bool background)
    {
        string dataPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Inferno", UploaderEnvironment.DataFolder);
        FileStream instanceLock;
        try
        {
            Directory.CreateDirectory(dataPath);
            // Exclusive access to the local queue even if the same user has several Windows sessions.
            instanceLock = File.Open(Path.Combine(dataPath, "instance.lock"), FileMode.OpenOrCreate,
                FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException)
        {
            if (!background)
                MessageBox.Show("The uploader is already running or cannot access its local data. " +
                    "Check the notification area and your local storage.", UploaderEnvironment.Title,
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        catch (UnauthorizedAccessException)
        {
            MessageBox.Show("The uploader cannot access its local data folder.", UploaderEnvironment.Title,
                MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        using (instanceLock)
        using (var window = new UploaderWindow(dataPath, background))
            Application.Run(window);
    }
}
