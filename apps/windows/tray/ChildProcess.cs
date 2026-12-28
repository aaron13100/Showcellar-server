// SlopTank modification notice: added or changed by SlopTank on 2026-12-28.
using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading.Tasks;

namespace Showcellar.Windows;

internal sealed class ChildProcess : IDisposable
{
    private readonly Process _process;
    private readonly StringBuilder _output = new StringBuilder();
    private bool _inputClosed;

    public ChildProcess(string executable, params string[] arguments)
    {
        var startInfo = new ProcessStartInfo(executable, WindowsCommand.Arguments(arguments))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(executable),
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        startInfo.EnvironmentVariables["SLOPTANK_EXIT_WITH_PARENT"] = "1";
        startInfo.EnvironmentVariables["TMP"] = InstalledPaths.Cache;
        startInfo.EnvironmentVariables["TEMP"] = InstalledPaths.Cache;
        _process = new Process { StartInfo = startInfo };
        _process.OutputDataReceived += RecordOutput;
        _process.ErrorDataReceived += RecordOutput;
        try
        {
            _process.Start();
            _process.BeginOutputReadLine();
            _process.BeginErrorReadLine();
            Exit = Task.Run(() =>
            {
                _process.WaitForExit();
                return _process.ExitCode;
            });
        }
        catch
        {
            _process.Dispose();
            throw;
        }
    }

    public Task<int> Exit { get; }
    public bool IsRunning => !Exit.IsCompleted;

    public string Output
    {
        get
        {
            lock (_output)
            {
                return _output.ToString().Trim();
            }
        }
    }

    public async Task StopAsync()
    {
        if (!_inputClosed)
        {
            _inputClosed = true;
            try
            {
                _process.StandardInput.Close();
            }
            catch (IOException) when (!IsRunning)
            {
                // The child has already closed the pipe.
            }
        }

        if (await Task.WhenAny(Exit, Task.Delay(TimeSpan.FromSeconds(75))) != Exit)
        {
            throw new TimeoutException($"{Path.GetFileName(_process.StartInfo.FileName)} is still shutting down.");
        }

        await Exit;
    }

    public void Dispose() => _process.Dispose();

    private void RecordOutput(object sender, DataReceivedEventArgs entry)
    {
        if (entry.Data == null)
        {
            return;
        }

        lock (_output)
        {
            _output.AppendLine(entry.Data);
            if (_output.Length > 12000)
            {
                _output.Remove(0, _output.Length - 12000);
            }
        }
    }
}
