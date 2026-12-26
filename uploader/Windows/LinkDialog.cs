using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Inferno.Client;

namespace Inferno.Uploader;

/// <summary>Opens the link page and takes the text it shows.</summary>
internal sealed class LinkDialog : Form
{
    private readonly Linking linking;
    private readonly CancellationTokenSource lifetime = new();
    private readonly TextBox pasted = new() { UseSystemPasswordChar = true, Dock = DockStyle.Fill, PlaceholderText = "Paste the text from the page" };
    private readonly Button accept = new() { Text = "Link", AutoSize = true };
    private readonly Label status = new() { AutoSize = true, MaximumSize = new(512, 0) };
    public Linked? Linked { get; private set; }

    public LinkDialog(ServiceClient client)
    {
        linking = new Linking(client, Environment.MachineName, Linking.Uploader);

        Text = $"Link to a {UploaderEnvironment.TeamDescription}";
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
            Text = "Sign in on the page in your browser, choose the team and approve. Then paste the text it shows here.",
        });
        layout.Controls.Add(pasted);
        var buttons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill };
        var open = new Button { Text = "Open page again", AutoSize = true };
        var copy = new Button { Text = "Copy page address", AutoSize = true };
        var cancel = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
        accept.Click += async (_, _) => await LinkAsync();
        open.Click += (_, _) => OpenBrowser();
        copy.Click += (_, _) => CopyAddress();
        buttons.Controls.AddRange([accept, open, copy, cancel]);
        layout.Controls.Add(buttons);
        layout.Controls.Add(status);
        AcceptButton = accept;
        CancelButton = cancel;
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        OpenBrowser();
    }

    private void OpenBrowser()
    {
        try
        {
            Process.Start(new ProcessStartInfo(linking.Address) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            status.Text = "Could not open your browser. Copy the page's address and open it yourself.";
        }
    }

    private void CopyAddress()
    {
        try
        {
            Clipboard.SetText(linking.Address);
            status.Text = "Address copied. Open it in your browser.";
        }
        catch (ExternalException)
        {
            status.Text = "Clipboard unavailable. Try again.";
        }
    }

    private async Task LinkAsync()
    {
        accept.Enabled = false;
        status.Text = "Linking…";
        try
        {
            Linked = await linking.RedeemAsync(pasted.Text, lifetime.Token);
            if (Linked is not null)
            {
                DialogResult = DialogResult.OK;
                return;
            }

            status.Text = "That is not the text the page shows. Copy it from the page again.";
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested)
        {
            return;
        }
        catch (Exception failed) when (failed is CallFailed or JsonException)
        {
            status.Text = failed is CallFailed { Status: 400 }
                ? "That text was not accepted. It works once and for five minutes. Open the page again for a new one."
                : "The service could not be reached. Check your connection and select Link again.";
        }

        accept.Enabled = true;
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        lifetime.Cancel();
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            lifetime.Dispose();
        base.Dispose(disposing);
    }
}
