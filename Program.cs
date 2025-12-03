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
        bool showSession = false;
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
            else if (args[i] == "--show-session")
            {
                showSession = true;
            }
            else
            {
                taskArgs.Add(args[i]);
            }
        }

        if (showSession)
        {
            var session = GetSession(maxHistoryLines);

            Console.WriteLine(session);

            return 0;
        }

        var task = string.Join(" ", taskArgs);

        if (string.IsNullOrWhiteSpace(task))
        {
            Console.ForegroundColor = ConsoleColor.Red;
            Console.WriteLine("Usage: aisha [--max-history-lines <number>] [--show-session] <task>");
            Console.WriteLine("  --max-history-lines <number>    Number of recent console lines to include (default: 10000, 0 = all)");
            Console.WriteLine("  --show-session                   Print the recent terminal session and exit");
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
            var session = GetSession(maxHistoryLines);
            if (!string.IsNullOrEmpty(session))
            {
                contextBuilder.AppendLine("Recent terminal session (for context):");
                contextBuilder.AppendLine(session);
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

    static string GetSession(int maxHistoryLines)
    {
        var lines = ConsoleBufferReader.GetBufferLines(maxHistoryLines);

        // Don't include last line, because that's the invocation of Aisha
        //
        return string.Join(Environment.NewLine, lines.Take(lines.Count - 1));
    }

    static void WriteColored(string text, ConsoleColor color)
    {
        var originalColor = Console.ForegroundColor;
        Console.ForegroundColor = color;
        Console.Write(text);
        Console.ForegroundColor = originalColor;
    }
}