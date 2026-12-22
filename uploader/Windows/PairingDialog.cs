using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Inferno.Uploader;

internal sealed class PairingDialog : Form
{
    private const string TeamPage = "https://auth.staging.inferno.racing/team";
    private readonly DeviceApproval approval = new();
    private readonly CancellationTokenSource lifetime = new();
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 5_000 };
    private readonly string token;
    private readonly string code;
    private readonly Label status = new() { AutoSize = true, MaximumSize = new(512, 0) };
    private bool polling;
    public DeviceGrant? Grant { get; private set; }

    public PairingDialog(byte[] secret)
    {
        token = DeviceApproval.Bearer(secret);
        code = DeviceApproval.PairingCode(secret);

        Text = "Link to a staging team";
        AutoScaleMode = AutoScaleMode.Font;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new(550, 220);
        MinimumSize = new(560, 260);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new(16), AutoScroll = true };
        layout.ColumnStyles.Add(new(SizeType.Percent, 100));
        Controls.Add(layout);
        layout.Controls.Add(new Label
        {
            AutoSize = true,
            MaximumSize = new(512, 0),
            Text = "Approve this device from the staging Team page in your browser. If needed, paste the pairing code there. " +
                "The uploader will ask you to confirm the approved team before sending anything.",
        });
        layout.Controls.Add(new TextBox { Text = code, ReadOnly = true, Dock = DockStyle.Fill, Font = new Font(FontFamily.GenericMonospace, 10) });
        var buttons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill };
        var open = new Button { Text = "Open Team page", AutoSize = true };
        var copy = new Button { Text = "Copy code", AutoSize = true };
        var cancel = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
        open.Click += (_, _) => OpenBrowser();
        copy.Click += (_, _) => CopyCode();
        buttons.Controls.Add(open);
        buttons.Controls.Add(copy);
        buttons.Controls.Add(cancel);
        layout.Controls.Add(buttons);
        layout.Controls.Add(status);
        CancelButton = cancel;

        timer.Tick += async (_, _) => await PollAsync();
        status.Text = "Waiting for browser approval…";
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        OpenBrowser();
        timer.Start();
    }

    private void OpenBrowser()
    {
        try
        {
            Process.Start(new ProcessStartInfo(TeamPage + "#uploader=" + code) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            status.Text = "Could not open your browser. Open " + TeamPage + " and paste the code.";
        }
    }

    private void CopyCode()
    {
        try
        {
            Clipboard.SetText(code);
            status.Text = "Pairing code copied. Paste it in the staging Team page.";
        }
        catch (ExternalException)
        {
            status.Text = "Clipboard unavailable. Select and copy the pairing code manually.";
        }
    }

    private async Task PollAsync()
    {
        if (polling || lifetime.IsCancellationRequested)
            return;
        polling = true;
        try
        {
            var grant = await approval.ContactAsync(token, lifetime.Token);
            if (lifetime.IsCancellationRequested)
                return;
            if (grant is null)
            {
                status.Text = "Waiting for browser approval…";
                return;
            }
            timer.Stop();
            if (MessageBox.Show(this, $"Link this uploader to {grant.TeamName}?\n\nTeam ID {grant.TeamId:D}\n\n" +
                    "You will choose its dedicated folder and confirm any existing files separately.",
                    "Confirm approved team", MessageBoxButtons.YesNo, MessageBoxIcon.Question,
                    MessageBoxDefaultButton.Button2) == DialogResult.Yes)
            {
                Grant = grant;
                DialogResult = DialogResult.OK;
            }
            else
            {
                DialogResult = DialogResult.Cancel;
            }
            Close();
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (HttpRequestException)
        {
            if (!lifetime.IsCancellationRequested)
                status.Text = "Approval unreachable. Check your connection. Retrying automatically…";
        }
        finally
        {
            polling = false;
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        timer.Stop();
        lifetime.Cancel();
        // Clear the copied code only if another application has not replaced it.
        try
        {
            if (Clipboard.ContainsText() && Clipboard.GetText() == code)
                Clipboard.Clear();
        }
        catch (ExternalException) { }
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            timer.Dispose();
            lifetime.Cancel();
            approval.Dispose();
            lifetime.Dispose();
        }
        base.Dispose(disposing);
    }
}
