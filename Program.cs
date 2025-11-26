using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Azure;
using Azure.AI.OpenAI;
using Azure.Identity;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;

namespace Aisha;

class Program
{
    static async Task<int> Main(string[] args)
    {
        // Build configuration
        var configuration = new ConfigurationBuilder()
            .SetBasePath(Directory.GetCurrentDirectory())
            .AddJsonFile("appsettings.json", optional: true)
            .AddEnvironmentVariables()
            .AddUserSecrets<Program>(optional: true)
            .Build();

        // Get Azure OpenAI settings
        var endpoint = configuration["AzureOpenAI:Endpoint"];
        var deploymentName = configuration["AzureOpenAI:DeploymentName"] ?? "gpt-4o";
        var apiKey = configuration["AzureOpenAI:ApiKey"];
        var maxIterations = int.TryParse(configuration["Agent:MaxIterations"], out var max) ? max : 20;

        if (string.IsNullOrEmpty(endpoint))
        {
            Console.ForegroundColor = ConsoleColor.Red;
            Console.WriteLine("Error: AzureOpenAI:Endpoint is not configured.");
            Console.WriteLine("Please set it in appsettings.json, environment variables, or user secrets.");
            Console.ResetColor();
            return 1;
        }

        // Parse command line arguments
        bool newSession = false;
        var taskArgs = new List<string>();
        
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--new" || args[i] == "-n")
            {
                newSession = true;
            }
            else
            {
                taskArgs.Add(args[i]);
            }
        }

        var task = string.Join(" ", taskArgs);
        
        if (string.IsNullOrWhiteSpace(task))
        {
            Console.ForegroundColor = ConsoleColor.Red;
            Console.WriteLine("Usage: aisha [--new | -n] <task>");
            Console.WriteLine("  --new, -n    Start a new session");
            Console.ResetColor();
            return 1;
        }

        try
        {
            // Get session directory
            var sessionDir = Path.Combine(Path.GetTempPath(), "aisha_sessions");
            Directory.CreateDirectory(sessionDir);
            var sessionFile = Path.Combine(sessionDir, "current_session.json");
            
            // Load or create session
            var sessionHistory = new List<ChatMessage>();
            if (!newSession && File.Exists(sessionFile))
            {
                try
                {
                    var json = await File.ReadAllTextAsync(sessionFile);
                    var loaded = JsonSerializer.Deserialize<List<SessionMessage>>(json);
                    if (loaded != null)
                    {
                        foreach (var msg in loaded)
                        {
                            sessionHistory.Add(new ChatMessage(
                                msg.Role == "user" ? ChatRole.User : ChatRole.Assistant,
                                msg.Content
                            ));
                        }
                    }
                }
                catch
                {
                    // If session file is corrupt, start fresh
                    sessionHistory.Clear();
                }
            }

            // Create the Azure OpenAI client
            AzureOpenAIClient openAIClient;
            if (!string.IsNullOrEmpty(apiKey))
            {
                openAIClient = new AzureOpenAIClient(
                    new Uri(endpoint),
                    new AzureKeyCredential(apiKey));
            }
            else
            {
                // Use Azure CLI credential for authentication
                openAIClient = new AzureOpenAIClient(
                    new Uri(endpoint),
                    new AzureCliCredential());
            }

            // Create tools
            var tools = new AgentTools(Directory.GetCurrentDirectory());

            // Create the agent with tools
            IChatClient chatClient = openAIClient
                .GetChatClient(deploymentName)
                .AsIChatClient();

            var agent = chatClient.CreateAIAgent(
                name: "Aisha",
                instructions: GetSystemPrompt(Directory.GetCurrentDirectory()),
                tools: [
                    AIFunctionFactory.Create(tools.ExecutePowerShell),
                    AIFunctionFactory.Create(tools.TaskComplete)
                ]);

            // Create a thread with conversation history
            var thread = agent.GetNewThread();

            Console.WriteLine();
            WriteColored("[Aisha] ", ConsoleColor.Cyan);
            Console.WriteLine("Analyzing your request...");
            Console.WriteLine();

            // Build context from session history
            var contextBuilder = new StringBuilder();
            if (sessionHistory.Count > 0)
            {
                contextBuilder.AppendLine("Previous conversation:");
                foreach (var msg in sessionHistory)
                {
                    contextBuilder.AppendLine($"{msg.Role.Value}: {msg.Text}");
                }
                contextBuilder.AppendLine();
                contextBuilder.AppendLine("Current request:");
            }
            contextBuilder.Append(task);
            
            var fullTask = contextBuilder.ToString();

            // Add user message to history
            sessionHistory.Add(new ChatMessage(ChatRole.User, task));

            // Run the agent loop
            int iterations = 0;
            bool taskCompleted = false;

            while (!taskCompleted && iterations < maxIterations)
            {
                iterations++;

                // Run the agent
                var response = await agent.RunAsync(fullTask, thread);
                var responseText = response.ToString();

                // Check if the task is complete
                if (tools.IsTaskComplete)
                {
                    taskCompleted = true;
                    WriteColored("[Aisha] ", ConsoleColor.Cyan);
                    Console.WriteLine("Task completed!");
                    Console.WriteLine();
                    if (!string.IsNullOrEmpty(tools.TaskResult))
                    {
                        Console.WriteLine(tools.TaskResult);
                    }
                    
                    // Add assistant response to history
                    if (!string.IsNullOrEmpty(tools.TaskResult))
                    {
                        sessionHistory.Add(new ChatMessage(ChatRole.Assistant, tools.TaskResult));
                    }
                }
                else if (!string.IsNullOrWhiteSpace(responseText) && !tools.HasExecutedTool)
                {
                    // Agent responded without using a tool - show response and end
                    WriteColored("[Aisha] ", ConsoleColor.Cyan);
                    Console.WriteLine(responseText);
                    Console.WriteLine();
                    
                    // Add assistant response to history
                    sessionHistory.Add(new ChatMessage(ChatRole.Assistant, responseText));
                    taskCompleted = true;
                }

                // Reset tool execution flag for next iteration
                tools.ResetToolFlags();
            }

            if (!taskCompleted && iterations >= maxIterations)
            {
                WriteColored("[Aisha] ", ConsoleColor.Yellow);
                Console.WriteLine($"Reached maximum iterations ({maxIterations}). Task may not be complete.");
            }

            // Save session history
            var sessionMessages = sessionHistory.Select(m => new SessionMessage
            {
                Role = m.Role.Value,
                Content = m.Text ?? ""
            }).ToList();
            
            var sessionJson = JsonSerializer.Serialize(sessionMessages, new JsonSerializerOptions 
            { 
                WriteIndented = true 
            });
            await File.WriteAllTextAsync(sessionFile, sessionJson);

            return 0;
        }
        catch (Exception ex)
        {
            Console.ForegroundColor = ConsoleColor.Red;
            Console.WriteLine($"Error: {ex.Message}");
            Console.ResetColor();
            return 1;
        }
    }

    static string GetSystemPrompt(string workingDirectory)
    {
        return $"""
            You are Aisha, an AI assistant that helps users accomplish tasks on their Windows computer.
            You can:
            1. Answer questions using your existing knowledge
            2. Execute PowerShell commands to perform tasks on the user's computer

            Guidelines:
            - For questions you can answer from knowledge, provide your answer then call TaskComplete with your full answer as the summary
            - For tasks that require interacting with the computer (file operations, system info, etc.), use ExecutePowerShell
            - Always explain what you're about to do before executing commands
            - After executing commands, analyze the output and determine next steps
            - When the task is complete, call TaskComplete with a summary of what was accomplished
            - If a command fails, try alternative approaches
            - Be concise but informative in your responses
            - For complex tasks, break them down into steps and execute them one at a time
            - If you cannot accomplish a task or don't have current information, explain why in TaskComplete

            Important:
            - The user is on Windows and you should use PowerShell commands
            - The current working directory is: {workingDirectory}
            - When no directory is specified in file operations, use the current working directory
            - Always be careful with destructive operations and warn the user
            - Do NOT search the web or fetch web pages - only use your existing knowledge or PowerShell commands
            """;
    }

    static void WriteColored(string text, ConsoleColor color)
    {
        var originalColor = Console.ForegroundColor;
        Console.ForegroundColor = color;
        Console.Write(text);
        Console.ForegroundColor = originalColor;
    }
}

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

class SessionMessage
{
    public string Role { get; set; } = "";
    public string Content { get; set; } = "";
}
