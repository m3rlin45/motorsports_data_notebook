using Inferno.Client;

namespace Inferno.Uploader;

internal sealed class UploaderWindow : Form
{
    private readonly string dataPath;
    private readonly TokenStore store;
    private readonly SocketsHttpHandler handler = ServiceClient.CreateHandler();
    private readonly ServiceClient client;
    private Linked? link;
    private LinkedSender? sender;
    private string? statePath;
    private string? teamName;
    private readonly bool background;
    private readonly CancellationTokenSource lifetime = new();
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 30_000 };
    private readonly NotifyIcon tray;
    private readonly Label team = new() { AutoSize = true, MaximumSize = new(570, 0), UseMnemonic = false };
    private readonly Button pair = new() { Text = "Link…", AutoSize = true };
    private readonly Button forget = new() { Text = "Unlink…", AutoSize = true };
    private readonly Label status = new() { AutoSize = true, MaximumSize = new(570, 0) };
    private readonly Label counts = new() { AutoSize = true };
    private readonly TextBox folder = new() { ReadOnly = true, Dock = DockStyle.Fill };
    private readonly Button choose = new() { Text = "Choose folder…", AutoSize = true };
    private readonly Button retry = new() { Text = "Retry now", AutoSize = true };
#if !UPLOADER_PRODUCTION
    private readonly Button resetHistory = new() { Text = "Reset upload history…", AutoSize = true };
#endif
    private readonly CheckBox startup = new() { Text = "Start at Windows login", AutoSize = true };
    private UploadQueue? queue;
    private QueueStatus? lastStatus;
    private string? previewFolder;
    private bool hasSavedQueue;
    private bool offeredPreviousQueue;
    private bool revoked;
    private bool busy;
    private bool closing;
    private bool settingStartup;

    public UploaderWindow(string dataPath, bool background)
    {
        this.dataPath = dataPath;
        store = new TokenStore(dataPath, Hosts.Built);
        client = new ServiceClient(Hosts.Built, handler);
        this.background = background;

        Text = $"{UploaderEnvironment.Title} v{Application.ProductVersion}";
        Icon = SystemIcons.Application;
        AutoScaleMode = AutoScaleMode.Font;
        StartPosition = FormStartPosition.CenterScreen;
#if UPLOADER_PRODUCTION
        ClientSize = new(630, 365);
#else
        ClientSize = new(630, 425);
#endif
        MinimumSize = new(600, 340);

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            AutoScroll = true,
            Padding = new(18),
        };
        layout.ColumnStyles.Add(new(SizeType.Percent, 100));
        Controls.Add(layout);

#if !UPLOADER_PRODUCTION
        AddRow(layout, new Label
        {
            AutoSize = true,
            MaximumSize = new(570, 0),
            Text = "Staging is for testing. Uploaded files can be wiped at any time.",
        });
#endif
        AddRow(layout, team);
        var deviceRow = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill };
        deviceRow.Controls.Add(pair);
        deviceRow.Controls.Add(forget);
        AddRow(layout, deviceRow);
        AddRow(layout, new Label
        {
            Text = "Team-specific RaceStudio folder",
            AutoSize = true,
        });
        var folderRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, AutoSize = true };
        folderRow.ColumnStyles.Add(new(SizeType.Percent, 100));
        folderRow.ColumnStyles.Add(new(SizeType.AutoSize));
        folderRow.Controls.Add(folder, 0, 0);
        folderRow.Controls.Add(choose, 1, 0);
        AddRow(layout, folderRow);
        AddRow(layout, counts);
        AddRow(layout, status);
        AddRow(layout, retry);
#if !UPLOADER_PRODUCTION
        AddRow(layout, resetHistory);
        resetHistory.Click += async (_, _) => await ResetHistoryAsync();
#endif
        AddRow(layout, startup);

        var menu = new ContextMenuStrip();
        menu.Items.Add($"Open {UploaderEnvironment.Title}", null, (_, _) => RestoreWindow());
        menu.Items.Add("Exit", null, (_, _) => Close());
        tray = new NotifyIcon
        {
            Icon = SystemIcons.Application,
            ContextMenuStrip = menu,
            Text = UploaderEnvironment.Title,
            Visible = true,
        };
        tray.DoubleClick += (_, _) => RestoreWindow();

        pair.Click += async (_, _) => await PairAsync();
        forget.Click += async (_, _) => await UnlinkAsync();
        choose.Click += async (_, _) => await ChooseFolderAsync();
        retry.Click += async (_, _) =>
        {
            if (link is null)
                await PreviewAsync();
            else
                await PumpAsync(retryNow: true);
        };
        timer.Tick += async (_, _) => await PumpAsync(retryNow: false);
        startup.CheckedChanged += (_, _) => ChangeStartup();

        folder.PlaceholderText = "No folder selected";
        try
        {
            SetLink(store.Load());
        }
        catch (Exception)
        {
            SetLink(null);
            status.Text = "The saved link cannot be read. Link again.";
        }
        ReadStartup();
        UpdateControls();
    }

    private void SetLink(Linked? value)
    {
        sender = value is null ? null : new LinkedSender(client, value);
        link = value;
        queue = null;
        lastStatus = null;
        previewFolder = null;
        revoked = false;
        offeredPreviousQueue = false;
        folder.Clear();
        teamName = $"team {value?.TeamName ?? $"{value?.Team}"}";
        statePath = value is null ? null : QueueFile.Of(dataPath, value);
        hasSavedQueue = statePath is not null && File.Exists(statePath);
        team.Text = value is null ? $"No {UploaderEnvironment.TeamDescription} linked" : $"Linked {UploaderEnvironment.TeamDescription}: {value.TeamName ?? $"{value.Team}"}";
        tray.Text = UploaderEnvironment.Title;
        counts.Text = value is null ? "Local preview only" : "No upload status yet";
        status.Text = value is null
            ? "Link the uploader to a team or preview a local folder. No data will be sent until a team and folder are confirmed."
            : "Linked.";
        UpdateControls();
    }

    private async Task PairAsync()
    {
        if (link is not null || busy || closing)
            return;

        try
        {
            using var dialog = new LinkDialog(client);
            if (dialog.ShowDialog(this) != DialogResult.OK || dialog.Linked is not { } linked || closing)
            {
                status.Text = "Linking cancelled.";
                return;
            }

            SetLink(linked);
            store.Save(linked);
        }
        catch (Exception)
        {
            SetLink(null);
            status.Text = "Could not save the link. Check local storage, then link again. End the unused link on your account page.";
            return;
        }

        await OfferPreviousQueueAsync();
        if (!closing)
            timer.Start();
        await PumpAsync(retryNow: false);
    }

    private async Task UnlinkAsync()
    {
        if (link is not { } linked || busy || closing)
            return;
        timer.Stop();
        if (MessageBox.Show(this, "End this computer's link?\n\nYou can resume the folder and queue if you link to the same team again.",
                "Unlink", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
        {
            if (!revoked && !closing)
                timer.Start();
            return;
        }

        await RunOperationAsync("Unlinking…", async () =>
        {
            var ended = true;
            try
            {
                await client.UnlinkAsync(linked, lifetime.Token);
            }
            catch (CallFailed)
            {
                ended = false;
            }

            try
            {
                store.Forget();
            }
            catch (Exception)
            {
                Pause("Could not remove the saved link. Uploads are paused for this session. Select Unlink again.");
                return;
            }

            SetLink(null);
            if (!ended)
                status.Text = "Unlinked here, but the service could not be reached. End the link on your account page too.";
        });
    }

    private static void AddRow(TableLayoutPanel layout, Control control)
    {
        int row = layout.RowCount++;
        layout.RowStyles.Add(new(SizeType.AutoSize));
        control.Margin = new(0, 0, 0, 8);
        layout.Controls.Add(control, 0, row);
    }

    protected override async void OnShown(EventArgs e)
    {
        base.OnShown(e);
        if (background)
            Hide();
        timer.Start();
        await PumpAsync(retryNow: false);
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (WindowState == FormWindowState.Minimized)
            Hide();
    }

    private void RestoreWindow()
    {
        WindowState = FormWindowState.Normal;
        Show();
        Activate();
    }

    private async Task ChooseFolderAsync()
    {
        timer.Stop();
        try
        {
            await SelectFolderAsync();
        }
        finally
        {
            if (!closing && !revoked)
                timer.Start();
        }
    }

    private async Task OfferPreviousQueueAsync()
    {
        var activeLink = link;
        if (activeLink is null || hasSavedQueue || revoked || offeredPreviousQueue)
            return;
        await RunOperationAsync("Checking for a previous queue…", async () =>
        {
            string? previousPath = await Task.Run(() => QueueFile.Previous(dataPath, activeLink));
            if (previousPath is null)
            {
                offeredPreviousQueue = true;
                status.Text = "Choose a dedicated folder used only for this team to enable automatic uploads.";
                return;
            }
            var previousQueue = await Task.Run(() => UploadQueue.Open(previousPath, activeLink.Team!.Value));
            if (closing)
                return;
            if (MessageBox.Show(this, $"Resume uploading to {teamName} from the previous folder?\n\n{previousQueue.Folder}\n\n" +
                    "This restores queued files, exclusions and the history of already stored files. " +
                    "Choose No to select a new folder and backlog.", "Resume previous uploads?",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            {
                offeredPreviousQueue = true;
                status.Text = "Choose a dedicated folder used only for this team to enable automatic uploads.";
                return;
            }
            queue = await Task.Run(() =>
            {
                Directory.CreateDirectory(Path.GetDirectoryName(statePath!)!);
                return previousQueue.Resume(statePath!);
            });
            hasSavedQueue = true;
            folder.Text = queue.Folder;
            status.Text = "Previous queue restored. Automatic scanning is enabled.";
        });
    }

    private async Task SelectFolderAsync()
    {
        if (link is not null && !hasSavedQueue && !revoked)
        {
            await OfferPreviousQueueAsync();
            if (closing)
                return;
            if (hasSavedQueue)
            {
                await PumpAsync(retryNow: false);
                return;
            }
        }
        using var dialog = new FolderBrowserDialog
        {
            Description = "Select a RaceStudio folder used only for one team.",
            UseDescriptionForTitle = true,
        };
        if (dialog.ShowDialog(this) != DialogResult.OK)
            return;
        string selected = Path.GetFullPath(dialog.SelectedPath);
        if (string.Equals(Path.TrimEndingDirectorySeparator(selected),
                Path.TrimEndingDirectorySeparator(Path.GetPathRoot(selected)!), StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show(this, "Choose a dedicated folder within the drive or share.", Text,
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        var activeLink = link;
        if (activeLink is null)
        {
            previewFolder = selected;
            folder.Text = selected;
            counts.Text = "Local preview only";
            await PreviewAsync();
            return;
        }

        if (hasSavedQueue || revoked)
            return;
        if (MessageBox.Show(this, $"Use this folder only for {teamName}?\n\n{selected}\n\n" +
                "New AiM files in the folder will be sent to this team. Keep other teams' files in separate folders.",
                "Confirm dedicated folder", MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            return;

        var backlog = MessageBox.Show(this, "Upload the AiM files already present in the folder?\n\n" +
            "Choose No (default) to monitor future files only. The existing files must be readable and unchanged " +
            "while exclusions are saved. Choose Cancel to go back.", "Include existing files?",
            MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
        if (backlog == DialogResult.Cancel)
            return;

        await RunOperationAsync("Saving folder selection…", async () =>
        {
            queue = await Task.Run(() =>
            {
                Directory.CreateDirectory(Path.GetDirectoryName(statePath!)!);
                return UploadQueue.Create(statePath!, activeLink.Team!.Value, selected, backlog == DialogResult.Yes);
            });
            hasSavedQueue = true;
            folder.Text = queue.Folder;
            status.Text = "Folder selected. Automatic scanning is enabled.";
        });

        if (queue is not null)
            await PumpAsync(retryNow: false);
    }

    private async Task PreviewAsync()
    {
        string? selected = previewFolder;
        if (selected is null)
            return;
        await RunOperationAsync("Scanning local folder…", async () =>
        {
            counts.Text = "Counting AiM files…";
            int found = await Task.Run(() => UploadQueue.CountCandidates(selected, lifetime.Token));
            counts.Text = $"{found} AiM files found";
            status.Text = "Local preview only. No folder selection or backlog has been saved. No data has been sent.";
        });
    }

    private async Task PumpAsync(bool retryNow)
    {
        if (link is not { } activeLink || sender is not { } activeSender || busy || closing || revoked)
            return;
        if (!hasSavedQueue)
        {
            status.Text = "Choose a dedicated folder used only for this team to enable automatic uploads.";
            return;
        }

        await RunOperationAsync("Scanning folder and sending queued files…", async () =>
        {
            var activeQueue = await OpenQueueAsync(activeLink);
            lastStatus = await Task.Run(() => activeQueue.RunOnceAsync(activeSender, retryNow, lifetime.Token));
            ShowCounts();
            if (lastStatus.Revoked)
            {
                Pause("The link has ended or may not upload. Automatic uploads are paused. Unlink and link again.");
            }
            else
            {
                string failures = lastStatus.Failed > 0
                    ? "Some uploads failed. Check the connection, then select Retry now. Temporary failures are retried automatically."
                    : "";
                if (lastStatus.QuotaBlocked > 0)
                    status.Text = $"Team storage quota reached. {lastStatus.QuotaBlocked} files waiting for space. " +
                        "These files retry automatically every 30 minutes or when you select Retry now. " + failures;
                else
                    status.Text = lastStatus.Failed > 0
                        ? failures
                        : $"Last scan {DateTime.Now:t}. Scanning automatically every 30 seconds.";
            }
        });
    }

#if !UPLOADER_PRODUCTION
    private async Task ResetHistoryAsync()
    {
        var activeLink = link;
        if (activeLink is null || !hasSavedQueue || busy || closing || revoked)
            return;
        timer.Stop();
        try
        {
            await RunOperationAsync("Checking upload history…", async () =>
            {
                var activeQueue = await OpenQueueAsync(activeLink);
                if (closing || MessageBox.Show(this,
                    $"Recheck previously uploaded or skipped files for {teamName} after a staging wipe?\n\n{activeQueue.Folder}\n\n" +
                    "Files still in this dedicated folder will be checked again. Files excluded when you chose the folder will stay excluded.",
                    "Reset upload history", MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                    MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                    return;
                lastStatus = await Task.Run(activeQueue.ResetUploadHistory);
                ShowCounts();
                status.Text = "Upload history reset. The next scan will check the files again.";
            });
        }
        finally
        {
            if (!closing && !revoked)
                timer.Start();
        }
    }
#endif

    private async Task<UploadQueue> OpenQueueAsync(Linked activeLink)
    {
        var activeQueue = queue ??= await Task.Run(() => UploadQueue.Open(statePath!, activeLink.Team!.Value));
        folder.Text = activeQueue.Folder;
        return activeQueue;
    }

    private void ShowCounts()
    {
        if (lastStatus is not null)
            counts.Text = $"{lastStatus.Pending} pending    {lastStatus.Stored} stored    {lastStatus.Skipped} skipped    {lastStatus.Failed} failed";
    }

    private void Pause(string message)
    {
        revoked = true;
        timer.Stop();
        tray.Text = $"{UploaderEnvironment.Title} — uploads paused";
        status.Text = message;
    }

    private async Task RunOperationAsync(string message, Func<Task> operation)
    {
        if (busy || closing)
            return;
        busy = true;
        status.Text = message;
        UpdateControls();
        try
        {
            await operation();
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested)
        {
        }
        catch (InvalidDataException)
        {
            ShowFailure(link is null ? "The folder cannot be previewed." :
                "The saved upload queue is damaged or belongs to another team. " +
                "The queue was preserved. Contact support before continuing.");
        }
        catch (UnauthorizedAccessException)
        {
            ShowFailure("Folder or local queue access denied. Check your Windows folder permissions, then retry.");
        }
        catch (IOException)
        {
            ShowFailure("The folder or local queue is unavailable. Check its location and available disk space, then retry.");
        }
        catch (Exception)
        {
            ShowFailure(link is null ? "Could not preview the folder. Check the folder and retry." :
                "The operation failed. Check your connection and retry. Contact support if the failure persists.");
        }
        finally
        {
            if (statePath is not null && File.Exists(statePath))
                hasSavedQueue = true;
            busy = false;
            UpdateControls();
            if (closing)
                Close();
        }
    }

    private void ShowFailure(string message)
    {
        if (link is null)
        {
            counts.Text = "Preview unavailable";
            message += " No data has been sent.";
        }
        else if (revoked)
        {
            message += " Automatic uploads remain paused. Unlink to link again.";
        }
        status.Text = message;
    }

    private void UpdateControls()
    {
        pair.Enabled = !busy && !closing && link is null;
        forget.Enabled = !busy && !closing && link is not null;
        choose.Enabled = !busy && !closing && !revoked && !hasSavedQueue;
#if !UPLOADER_PRODUCTION
        resetHistory.Enabled = !busy && !closing && !revoked && link is not null && hasSavedQueue;
#endif
        retry.Text = link is null ? "Refresh preview" : "Retry now";
        retry.Enabled = !busy && !closing && (link is null
            ? previewFolder is not null
            : !revoked);
    }

    private void ReadStartup()
    {
        settingStartup = true;
        try
        {
            startup.Checked = LoginStartup.Enabled();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            startup.Enabled = false;
            startup.Text = "Start at Windows login (setting unavailable)";
        }
        finally
        {
            settingStartup = false;
        }
    }

    private void ChangeStartup()
    {
        if (settingStartup)
            return;
        try
        {
            LoginStartup.SetEnabled(startup.Checked);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            ReadStartup();
            MessageBox.Show(this, "Windows could not update the login startup setting.", Text,
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        closing = true;
        timer.Stop();
        lifetime.Cancel();
        if (busy && e.CloseReason != CloseReason.WindowsShutDown)
        {
            e.Cancel = true;
            status.Text = "Stopping automatic uploads…";
            UpdateControls();
        }
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            tray.ContextMenuStrip?.Dispose();
            tray.Dispose();
            timer.Dispose();
            handler.Dispose();
            lifetime.Dispose();
        }
        base.Dispose(disposing);
    }
}
