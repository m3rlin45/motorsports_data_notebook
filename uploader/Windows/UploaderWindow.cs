namespace Inferno.Uploader;

internal sealed class UploaderWindow : Form
{
    private readonly DeviceStore store;
    private readonly DeviceApproval approval = new();
    private DeviceLink? link;
    private string? statePath;
    private string? teamName;
    private readonly bool background;
    private readonly CancellationTokenSource lifetime = new();
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 30_000 };
    private readonly NotifyIcon tray;
    private readonly Label team = new() { AutoSize = true, MaximumSize = new(570, 0) };
    private readonly Button pair = new() { Text = "Link device…", AutoSize = true };
    private readonly Button forget = new() { Text = "Forget device…", AutoSize = true };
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
        store = new DeviceStore(dataPath);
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
        forget.Click += (_, _) => Forget();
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
            status.Text = "The protected device credential cannot be read. Forget the old device to link again.";
        }
        ReadStartup();
        UpdateControls();
    }

    private void SetLink(DeviceLink? value)
    {
        link?.Dispose();
        link = value;
        queue = null;
        lastStatus = null;
        previewFolder = null;
        revoked = false;
        offeredPreviousQueue = false;
        folder.Clear();
        teamName = value?.Grant.TeamName;
        statePath = value is null ? null : store.QueuePath(value.Grant);
        hasSavedQueue = statePath is not null && File.Exists(statePath);
        team.Text = value is null ? $"No {UploaderEnvironment.TeamDescription} linked" : $"Linked {UploaderEnvironment.TeamDescription}: {teamName}";
        tray.Text = UploaderEnvironment.Title;
        counts.Text = value is null ? "Local preview only" : "No upload status yet";
        status.Text = value is null
            ? "Link the uploader to a team or preview a local folder. No data will be sent until a team and folder are confirmed."
            : "Checking device approval…";
        UpdateControls();
    }

    private async Task PairAsync()
    {
        if (link is not null || store.Exists || busy || closing)
            return;

        byte[] secret = DeviceApproval.CreateSecret();
        try
        {
            using var dialog = new PairingDialog(secret);
            if (dialog.ShowDialog(this) != DialogResult.OK || dialog.Grant is not { } grant || closing)
            {
                status.Text = "Approval cancelled. To link again, generate a new pairing code. " +
                    "Revoke any unused approval from the Team page.";
                return;
            }

            store.Save(grant, secret);
            SetLink(new DeviceLink(grant, secret));
        }
        catch (Exception)
        {
            status.Text = "Could not save the protected device credential. Check local storage before retrying. " +
                "Revoke any unused approval from the Team page.";
            UpdateControls();
            return;
        }
        finally
        {
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(secret);
        }

        await OfferPreviousQueueAsync();
        if (!closing)
            timer.Start();
        await PumpAsync(retryNow: false);
    }

    private void Forget()
    {
        if (busy || closing)
            return;
        timer.Stop();
        string device = link is null ? "" : $"\n\nDevice ID {link.Grant.Id:D}";
        if (MessageBox.Show(this, "Forget the protected device credential on this PC?" + device +
                "\n\nTo revoke its server approval, remove the device from the Team page. " +
                "Link again with a fresh approval. You can resume the previous folder and queue if the new approval is for the same team.", "Forget device", MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
        {
            if (!revoked && !closing)
                timer.Start();
            return;
        }

        try
        {
            store.Forget();
            SetLink(null);
        }
        catch (Exception)
        {
            Pause("Could not remove the protected credential. Uploads are paused for this session. Retry Forget device.");
            UpdateControls();
        }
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
            string? previousPath = await Task.Run(() => store.FindPreviousQueue(activeLink.Grant));
            if (previousPath is null)
            {
                offeredPreviousQueue = true;
                status.Text = "Choose a dedicated folder used only for this team to enable automatic uploads.";
                return;
            }
            var previousQueue = await Task.Run(() => UploadQueue.Open(previousPath, activeLink.Grant.TeamId));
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
                return UploadQueue.Create(statePath!, activeLink.Grant.TeamId, selected, backlog == DialogResult.Yes);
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
        var activeLink = link;
        if (activeLink is null || busy || closing || revoked)
            return;

        await RunOperationAsync("Checking device approval…", async () =>
        {
            DeviceGrant? contacted;
            try
            {
                contacted = await activeLink.ContactAsync(approval, lifetime.Token);
            }
            catch (HttpRequestException)
            {
                if (hasSavedQueue)
                {
                    var localQueue = await OpenQueueAsync(activeLink);
                    lastStatus = await Task.Run(() => localQueue.Observe(lifetime.Token));
                    ShowCounts();
                    if (lastStatus.Revoked)
                    {
                        Pause("Device revoked. Forget and link again with a fresh approval.");
                        return;
                    }
                }
                status.Text = hasSavedQueue
                    ? "Approval server unreachable. Files are queued locally and uploads will resume after approval can be verified."
                    : "Approval server unreachable. Choose a dedicated folder to queue files locally.";
                return;
            }
            if (contacted is null || !activeLink.Grant.Matches(contacted))
            {
                Pause("Device revoked or approval changed. Automatic uploads are paused. Forget and link again with a fresh approval.");
                if (hasSavedQueue)
                {
                    var localQueue = await OpenQueueAsync(activeLink);
                    lastStatus = await Task.Run(localQueue.MarkRevoked);
                    ShowCounts();
                }
                return;
            }
            teamName = contacted.TeamName;
            team.Text = $"Linked {UploaderEnvironment.TeamDescription}: {teamName}";
            if (!hasSavedQueue)
            {
                status.Text = "Choose a dedicated folder used only for this team to enable automatic uploads.";
                return;
            }
            status.Text = "Scanning folder and sending queued files…";
            var activeQueue = await OpenQueueAsync(activeLink);
            lastStatus = await Task.Run(() => activeQueue.RunOnceAsync(activeLink.Sender, retryNow, lifetime.Token));
            ShowCounts();
            if (lastStatus.Revoked)
            {
                Pause("Device revoked or unlinked. Automatic uploads are paused. Forget and link again with a fresh approval.");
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

    private async Task<UploadQueue> OpenQueueAsync(DeviceLink activeLink)
    {
        var activeQueue = queue ??= await Task.Run(() => UploadQueue.Open(statePath!, activeLink.Grant.TeamId));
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
        catch (HttpRequestException)
        {
            ShowFailure("Could not check device approval. Uploads are paused until the next successful check.");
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
            message += " Automatic uploads remain paused. Forget the device to link again.";
        }
        status.Text = message;
    }

    private void UpdateControls()
    {
        pair.Enabled = !busy && !closing && link is null && !store.Exists;
        forget.Enabled = !busy && !closing && (link is not null || store.Exists);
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
            approval.Dispose();
            link?.Dispose();
            lifetime.Dispose();
        }
        base.Dispose(disposing);
    }
}
