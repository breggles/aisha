using System.Text;
using Azure;
using Azure.AI.OpenAI;
using Azure.Identity;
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
        var defaultMaxHistoryLines = int.TryParse(configuration["Agent:MaxHistoryLines"], out var maxHistLines) ? maxHistLines : 10000; // Default to 10000 lines

        if (string.IsNullOrEmpty(endpoint))
        {
            Console.ForegroundColor = ConsoleColor.Red;
            Console.WriteLine("Error: AzureOpenAI:Endpoint is not configured.");
            Console.WriteLine("Please set it in appsettings.json, environment variables, or user secrets.");
            Console.ResetColor();
            return 1;
        }

        // Parse command line arguments
        int maxHistoryLines = defaultMaxHistoryLines;
        bool printTranscript = false;
        bool newTranscript = false;
        var taskArgs = new List<string>();

        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--max-history-lines" && i + 1 < args.Length)
            {
                if (int.TryParse(args[i + 1], out var parsedMaxHistoryLines))
                {
                    maxHistoryLines = parsedMaxHistoryLines;
                    i++;
                }
            }
            else if (args[i] == "--show-transcript")
            {
                printTranscript = true;
            }
            else if (args[i] == "--new-transcript")
            {
                newTranscript = true;
            }
            else
            {
                taskArgs.Add(args[i]);
            }
        }

        if (printTranscript)
        {
            var transcript = GetRecentTranscript(maxHistoryLines);
            if (!string.IsNullOrEmpty(transcript))
            {
                Console.WriteLine(transcript);
            }
            return 0;
        }

        if (newTranscript)
        {
            StartNewTranscript();
            return 0;
        }

        var task = string.Join(" ", taskArgs);

        if (string.IsNullOrWhiteSpace(task))
        {
            Console.ForegroundColor = ConsoleColor.Red;
            Console.WriteLine("Usage: aisha [--max-history-lines <number>] [--show-transcript] [--new-transcript] <task>");
            Console.WriteLine("  --max-history-lines <number>    Number of recent console commands to include (default: 10000, 0 = all)");
            Console.WriteLine("  --show-transcript                Print the recent terminal transcript and exit");
            Console.WriteLine("  --new-transcript                 Start a new transcript, archiving the old one");
            Console.ResetColor();
            return 1;
        }

        try
        {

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

            Console.WriteLine();
            WriteColored("[Aisha] ", ConsoleColor.Cyan);
            Console.WriteLine("Analyzing your request...");
            Console.WriteLine();

            var contextBuilder = new StringBuilder();
            var transcript = GetRecentTranscript(maxHistoryLines);
            if (!string.IsNullOrEmpty(transcript))
            {
                contextBuilder.AppendLine("Recent terminal transcript (for context):");
                contextBuilder.AppendLine(transcript);
                contextBuilder.AppendLine();
            }

            contextBuilder.AppendLine("Current request:");
            contextBuilder.Append(task);

            var fullTask = contextBuilder.ToString();

            // Estimate token count (rough approximation: 1 token ≈ 4 characters for English text)
            var estimatedTokens = fullTask.Length / 4;

            WriteColored("[Context] ", ConsoleColor.DarkGray);
            Console.WriteLine($"~{estimatedTokens:N0} tokens (estimated)");
            Console.WriteLine();

            // Warn if approaching token limits (model limit is typically 272k for gpt-4o)
            if (estimatedTokens > 200000)
            {
                WriteColored("[Warning] ", ConsoleColor.Yellow);
                Console.WriteLine($"Context is very large and may exceed model limits!");
                Console.WriteLine($"Consider using --max-history-lines with a smaller value (current: {maxHistoryLines})");
                Console.WriteLine();
            }

            // Run the agent loop
            int iterations = 0;
            bool taskCompleted = false;

            while (!taskCompleted && iterations < maxIterations)
            {
                iterations++;

                bool hasDisplayedPrefix = false;
                bool hasReceivedText = false;

                await foreach (var update in agent.RunStreamingAsync(fullTask))
                {
                    if (update.Text != null)
                    {
                        if (!hasDisplayedPrefix)
                        {
                            WriteColored("[Aisha] ", ConsoleColor.Cyan);
                            hasDisplayedPrefix = true;
                        }
                        Console.Write(update.Text);
                        hasReceivedText = true;
                    }
                }

                if (hasDisplayedPrefix)
                {
                    Console.WriteLine();
                    Console.WriteLine();
                }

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
                }
                else if (hasReceivedText && !tools.HasExecutedTool)
                {
                    taskCompleted = true;
                }

                tools.ResetToolFlags();
            }

            if (!taskCompleted && iterations >= maxIterations)
            {
                WriteColored("[Aisha] ", ConsoleColor.Yellow);
                Console.WriteLine($"Reached maximum iterations ({maxIterations}). Task may not be complete.");
            }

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
            - You will receive recent terminal activity as context - use this to understand what the user has been working on
            - The terminal history includes all recent commands, not just commands to you
            """;
    }

    static string? GetRecentTranscript(int maxHistoryLines)
    {
        // Get transcript file path from environment variable
        var transcriptPath = Environment.GetEnvironmentVariable("AISHA_TRANSCRIPT_FILE");

        if (string.IsNullOrEmpty(transcriptPath))
        {
            Console.ForegroundColor = ConsoleColor.Red;
            Console.WriteLine("Error: AISHA_TRANSCRIPT_FILE environment variable is not set.");
            Console.WriteLine("Make sure your PowerShell profile is configured to start transcripts.");
            Console.WriteLine("Add this to your profile: Start-Transcript -Path $env:AISHA_TRANSCRIPT_FILE");
            Console.ResetColor();
            Environment.Exit(1);
            return null;
        }

        if (!File.Exists(transcriptPath))
        {
            Console.ForegroundColor = ConsoleColor.Red;
            Console.WriteLine($"Error: Transcript file not found: {transcriptPath}");
            Console.WriteLine("Make sure PowerShell transcript is running.");
            Console.ResetColor();
            Environment.Exit(1);
            return null;
        }

        try
        {
            // Read all lines from transcript (using FileShare.ReadWrite to allow reading while PowerShell is writing)
            var allLines = new List<string>();
            using (var fileStream = new FileStream(transcriptPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var reader = new StreamReader(fileStream))
            {
                string? line;
                while ((line = reader.ReadLine()) != null)
                {
                    allLines.Add(line);
                }
            }

            // Filter out PowerShell transcript header/footer lines
            var filteredLines = new List<string>();
            bool inHeader = false;

            for (int i = 0; i < allLines.Count; i++)
            {
                var line = allLines[i];

                // Skip transcript markers and their content
                if (line.StartsWith("**********************"))
                {
                    inHeader = !inHeader;
                    continue;
                }

                if (inHeader)
                {
                    continue;
                }

                filteredLines.Add(line);
            }

            // Remove trailing empty lines
            while (filteredLines.Count > 0 && string.IsNullOrWhiteSpace(filteredLines[filteredLines.Count - 1]))
            {
                filteredLines.RemoveAt(filteredLines.Count - 1);
            }

            // Find and remove the last command block (the current aisha invocation)
            // Work backwards to find the last PS prompt
            for (int i = filteredLines.Count - 1; i >= 0; i--)
            {
                if (filteredLines[i].StartsWith("PS "))
                {
                    // Remove from this PS prompt to the end
                    filteredLines.RemoveRange(i, filteredLines.Count - i);
                    break;
                }
            }

            // Apply line limit if specified (0 or negative means no limit)
            var lines = maxHistoryLines > 0
                ? filteredLines.TakeLast(maxHistoryLines).ToList()
                : filteredLines;

            if (lines.Count == 0)
            {
                return null;
            }

            return string.Join(Environment.NewLine, lines);
        }
        catch (Exception ex)
        {
            Console.ForegroundColor = ConsoleColor.Red;
            Console.WriteLine($"Error reading transcript: {ex.Message}");
            Console.ResetColor();
            Environment.Exit(1);
            return null;
        }
    }

    static void WriteColored(string text, ConsoleColor color)
    {
        var originalColor = Console.ForegroundColor;
        Console.ForegroundColor = color;
        Console.Write(text);
        Console.ForegroundColor = originalColor;
    }

    static void StartNewTranscript()
    {
        var transcriptPath = Environment.GetEnvironmentVariable("AISHA_TRANSCRIPT_FILE");

        if (string.IsNullOrEmpty(transcriptPath))
        {
            Console.ForegroundColor = ConsoleColor.Red;
            Console.WriteLine("Error: AISHA_TRANSCRIPT_FILE environment variable is not set.");
            Console.ResetColor();
            Environment.Exit(1);
        }

        if (!File.Exists(transcriptPath))
        {
            Console.ForegroundColor = ConsoleColor.Yellow;
            Console.WriteLine($"Warning: Transcript file does not exist: {transcriptPath}");
            Console.WriteLine("No file to archive. A new transcript will be created on next PowerShell session.");
            Console.ResetColor();
            return;
        }

        try
        {
            var timestamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
            var directory = Path.GetDirectoryName(transcriptPath);
            var fileName = Path.GetFileNameWithoutExtension(transcriptPath);
            var extension = Path.GetExtension(transcriptPath);
            var archivePath = Path.Combine(directory!, $"{fileName}_{timestamp}{extension}");

            File.Copy(transcriptPath, archivePath, overwrite: false);

            File.WriteAllText(transcriptPath, string.Empty);

            WriteColored("[Success] ", ConsoleColor.Green);
            Console.WriteLine($"Transcript archived to: {archivePath}");
            Console.WriteLine("New transcript started. PowerShell will continue logging to the same file.");
        }
        catch (Exception ex)
        {
            Console.ForegroundColor = ConsoleColor.Red;
            Console.WriteLine($"Error starting new transcript: {ex.Message}");
            Console.ResetColor();
            Environment.Exit(1);
        }
    }
}