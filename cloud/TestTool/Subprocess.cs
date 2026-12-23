using System.ComponentModel;
using System.Diagnostics;

namespace InfernoCloud.TestTool;

/// <summary>A program the tool starts and waits for. What it says on its error stream is read and dropped.</summary>
internal static class Subprocess
{
    /// <param name="input">What it reads on its standard input, where alone a secret is given to it.</param>
    public static async Task<(int Exit, string Said)> RunAsync(string program, IEnumerable<string> arguments, string input, TimeSpan longest, CancellationToken cancel)
    {
        var name = Path.GetFileName(program);
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo(program, arguments) { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true },
        };
        try
        {
            process.Start();
        }
        catch (Win32Exception)
        {
            throw new ToolFailure($"{name} could not be started. The tool needs it (infra/README.md).");
        }

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(longest);
        try
        {
            var said = process.StandardOutput.ReadToEndAsync(limit.Token);
            var errors = process.StandardError.ReadToEndAsync(limit.Token);
            try
            {
                await process.StandardInput.WriteAsync(input.AsMemory(), limit.Token);
                process.StandardInput.Close();
            }
            catch (IOException)
            {
                // It ended without reading, and its exit says so.
            }

            await process.WaitForExitAsync(limit.Token);
            await errors;
            return (process.ExitCode, await said);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            cancel.ThrowIfCancellationRequested();
            throw new ToolFailure($"{name} did not end within {longest.TotalSeconds:0} s.");
        }
    }
}
