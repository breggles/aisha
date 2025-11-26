using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace Aisha;

class AgentTools
{
    private readonly string _workingDirectory;
    private readonly string _powershellExecutable;
    
    public bool IsTaskComplete { get; private set; }
    public string? TaskResult { get; private set; }
    public bool HasExecutedTool { get; private set; }

    public AgentTools(string workingDirectory)
    {
        _workingDirectory = workingDirectory;
        
        // Prefer pwsh (PowerShell 7+) for better ANSI color support
        _powershellExecutable = FindPowerShellExecutable();
    }

    private static string FindPowerShellExecutable()
    {
        // Try to find pwsh first (PowerShell 7+)
        try
        {
            var result = Process.Start(new ProcessStartInfo
            {
                FileName = "where",
                Arguments = "pwsh",
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true
            });
            
            if (result != null)
            {
                result.WaitForExit();
                if (result.ExitCode == 0)
                {
                    return "pwsh";
                }
            }
        }
        catch { }
        
        // Fall back to powershell.exe
        return "powershell.exe";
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
                FileName = _powershellExecutable,
                Arguments = $"-NoProfile -NonInteractive -Command \"{command.Replace("\"", "\\\"")}\"",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = _workingDirectory
            };

            // Set environment variables to force colored output
            startInfo.Environment["FORCE_COLOR"] = "1";
            startInfo.Environment["CLICOLOR_FORCE"] = "1";
            startInfo.Environment["TERM"] = "xterm-256color";
            startInfo.Environment["COLORTERM"] = "truecolor";

            using var process = new Process { StartInfo = startInfo };
            var outputBuilder = new StringBuilder();
            var errorBuilder = new StringBuilder();

            process.OutputDataReceived += (sender, e) =>
            {
                if (e.Data != null)
                {
                    WriteWithAnsiColors(e.Data);
                    Console.WriteLine();
                    outputBuilder.AppendLine(e.Data);
                }
            };

            process.ErrorDataReceived += (sender, e) =>
            {
                if (e.Data != null)
                {
                    // Check if error contains ANSI codes, otherwise use red
                    if (e.Data.Contains("\x1b["))
                    {
                        WriteWithAnsiColors(e.Data);
                    }
                    else
                    {
                        WriteColored(e.Data, ConsoleColor.Red);
                    }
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

    private static void WriteWithAnsiColors(string text)
    {
        // Pattern to match ANSI escape codes: ESC[...m
        var ansiPattern = @"\x1b\[([0-9;]+)m";
        var matches = Regex.Matches(text, ansiPattern);
        
        if (matches.Count == 0)
        {
            // No ANSI codes, just write normally
            Console.Write(text);
            return;
        }

        int lastIndex = 0;
        var originalColor = Console.ForegroundColor;
        
        foreach (Match match in matches)
        {
            // Write text before this ANSI code
            if (match.Index > lastIndex)
            {
                Console.Write(text.Substring(lastIndex, match.Index - lastIndex));
            }
            
            // Parse and apply the ANSI code
            var codes = match.Groups[1].Value.Split(';');
            foreach (var code in codes)
            {
                if (int.TryParse(code, out int colorCode))
                {
                    Console.ForegroundColor = AnsiCodeToConsoleColor(colorCode, Console.ForegroundColor);
                }
            }
            
            lastIndex = match.Index + match.Length;
        }
        
        // Write remaining text after last ANSI code
        if (lastIndex < text.Length)
        {
            Console.Write(text.Substring(lastIndex));
        }
        
        // Reset to original color
        Console.ForegroundColor = originalColor;
    }

    private static ConsoleColor AnsiCodeToConsoleColor(int code, ConsoleColor currentColor)
    {
        return code switch
        {
            0 => ConsoleColor.Gray,              // Reset
            30 => ConsoleColor.Black,            // Black
            31 => ConsoleColor.DarkRed,          // Red
            32 => ConsoleColor.DarkGreen,        // Green
            33 => ConsoleColor.DarkYellow,       // Yellow
            34 => ConsoleColor.DarkBlue,         // Blue
            35 => ConsoleColor.DarkMagenta,      // Magenta
            36 => ConsoleColor.DarkCyan,         // Cyan
            37 => ConsoleColor.Gray,             // White
            90 => ConsoleColor.DarkGray,         // Bright Black (Gray)
            91 => ConsoleColor.Red,              // Bright Red
            92 => ConsoleColor.Green,            // Bright Green
            93 => ConsoleColor.Yellow,           // Bright Yellow
            94 => ConsoleColor.Blue,             // Bright Blue
            95 => ConsoleColor.Magenta,          // Bright Magenta
            96 => ConsoleColor.Cyan,             // Bright Cyan
            97 => ConsoleColor.White,            // Bright White
            _ => currentColor                    // Unknown code, keep current
        };
    }
}
