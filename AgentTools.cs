using System.ComponentModel;

namespace Aisha;

internal sealed class AgentTools
{
    private readonly ProcessMonitor _processMonitor;

    public bool IsTaskComplete { get; private set; }
    public bool HasExecutedTool { get; private set; }

    public AgentTools(int shellPid)
    {
        _processMonitor = new ProcessMonitor(shellPid);
    }

    public void ResetToolFlags()
    {
        HasExecutedTool = false;
    }

    [Description("Execute a PowerShell command in the user's shell. The command runs in the user's actual shell session, so cd changes the working directory, environment variables persist, and commands appear in history.")]
    public async Task<string> ExecutePowerShell(
        [Description("The PowerShell command to execute")] string command)
    {
        HasExecutedTool = true;

        try
        {
            var cursorPositionBefore = ConsoleBufferReader.GetCursorPosition();

            ConsoleInputWriter.SendCommand(command);

            await _processMonitor.WaitForCommandCompletionAsync();

            await Task.Delay(100);

            var outputLines = ConsoleBufferReader.GetBufferLinesSince(cursorPositionBefore);

            var output = string.Join(Environment.NewLine, outputLines);

            return string.IsNullOrWhiteSpace(output)
                ? "Command completed successfully with no output."
                : $"Output:\n{output}";
        }
        catch (Exception exception)
        {
            return $"Error: {exception.Message}";
        }
    }

    [Description("Mark the task as complete. Call this when you have finished the user's request.")]
    public string TaskComplete()
    {
        HasExecutedTool = true;
        IsTaskComplete = true;

        return "Done.";
    }
}