using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace Aisha;

class AgentTools
{
    private readonly string _workingDirectory;
    
    public bool IsTaskComplete { get; private set; }
    public string? TaskResult { get; private set; }
    public bool HasExecutedTool { get; private set; }

    public AgentTools(string workingDirectory)
    {
        _workingDirectory = workingDirectory;
    }

    public void ResetToolFlags()
    {
        HasExecutedTool = false;
    }

    [Description("Execute a PowerShell command on the user's Windows computer. Use this for file operations, system information, process management, and other computer tasks.")]
    public string ExecutePowerShell(
        [Description("The PowerShell command to execute")] string command,
        [Description("Brief explanation of what this command does")] string explanation)
    {
        HasExecutedTool = true;
        
        // Display what we're about to do
        WriteColored("[Aisha] ", ConsoleColor.Cyan);
        Console.WriteLine(explanation);
        Console.WriteLine();

        WriteColored("[Executing] ", ConsoleColor.Yellow);
        Console.WriteLine(command);
        Console.WriteLine();

        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = $"-NoProfile -NonInteractive -Command \"{command.Replace("\"", "\\\"")}\"",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = _workingDirectory
            };

            using var process = new Process { StartInfo = startInfo };
            var outputBuilder = new StringBuilder();
            var errorBuilder = new StringBuilder();

            process.OutputDataReceived += (sender, e) =>
            {
                if (e.Data != null)
                {
                    Console.WriteLine(e.Data);
                    outputBuilder.AppendLine(e.Data);
                }
            };

            process.ErrorDataReceived += (sender, e) =>
            {
                if (e.Data != null)
                {
                    WriteColored(e.Data, ConsoleColor.Red);
                    Console.WriteLine();
                    errorBuilder.AppendLine(e.Data);
                }
            };

            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            process.WaitForExit(60000); // 60 second timeout

            Console.WriteLine();

            var output = outputBuilder.ToString();
            var error = errorBuilder.ToString();

            if (process.ExitCode != 0 && !string.IsNullOrEmpty(error))
            {
                return $"Command completed with exit code {process.ExitCode}.\nOutput:\n{output}\nErrors:\n{error}";
            }

            return string.IsNullOrEmpty(output) ? "Command completed successfully with no output." : $"Output:\n{output}";
        }
        catch (Exception ex)
        {
            WriteColored($"Error executing command: {ex.Message}", ConsoleColor.Red);
            Console.WriteLine();
            return $"Error executing command: {ex.Message}";
        }
    }

    [Description("Mark the task as complete and provide a final summary to the user. Call this when you have fully accomplished what the user asked for.")]
    public string TaskComplete(
        [Description("A summary of what was accomplished")] string summary)
    {
        HasExecutedTool = true;
        IsTaskComplete = true;
        TaskResult = summary;
        return "Task marked as complete.";
    }

    private static void WriteColored(string text, ConsoleColor color)
    {
        var originalColor = Console.ForegroundColor;
        Console.ForegroundColor = color;
        Console.Write(text);
        Console.ForegroundColor = originalColor;
    }
}
