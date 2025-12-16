using System.Diagnostics;
using System.Text;
using Azure;
using Azure.AI.OpenAI;
using Azure.Identity;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;

namespace Aisha;

internal sealed class Program
{
    private sealed record AzureOpenAIConfig(
        string Endpoint,
        string DeploymentName,
        string? ApiKey,
        int MaxIterations);

    static async Task<int> Main(string[] args)
    {
        int? controllerShellPid = null;
        int maxHistoryLines = 10000;
        bool showSession = false;
        var taskArgs = new List<string>();

        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--controller" && i + 1 < args.Length)
            {
                if (int.TryParse(args[i + 1], out var pid))
                {
                    controllerShellPid = pid;
                    i++;
                }
            }
            else if (args[i] == "--max-history-lines" && i + 1 < args.Length)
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

        if (controllerShellPid.HasValue)
        {
            return await RunController(controllerShellPid.Value, task, maxHistoryLines);
        }

        return await LaunchControllerAsync(task, maxHistoryLines);
    }

    static async Task<int> LaunchControllerAsync(string task, int maxHistoryLines)
    {
        var config = GetConfig();

        if (config is null)
        {
            return 1;
        }

        var chatClient = CreateChatClient(config);

        var fullTask = BuildFullTask(task, maxHistoryLines);

        var tools = new List<AITool>
        {
            AIFunctionFactory.Create(() => "executed", "ExecutePowerShell", "Execute a PowerShell command"),
            AIFunctionFactory.Create(() => "executed", "TaskComplete", "Mark the task as complete")
        };

        var options = new ChatOptions
        {
            Tools = tools,
            ToolMode = ChatToolMode.Auto
        };

        var messages = new List<ChatMessage>
        {
            new(ChatRole.System, GetSystemPrompt()),
            new(ChatRole.User, fullTask)
        };

        var textBuffer = new StringBuilder();
        bool hasToolCall = false;

        await foreach (var update in chatClient.GetStreamingResponseAsync(messages, options))
        {
            if (update.Contents.OfType<FunctionCallContent>().Any())
            {
                hasToolCall = true;

                break;
            }

            if (!string.IsNullOrEmpty(update.Text))
            {
                textBuffer.Append(update.Text);
            }
        }

        if (hasToolCall)
        {
            return SpawnController(task, maxHistoryLines);
        }

        if (textBuffer.Length > 0)
        {
            WriteColored("[Aisha] ", ConsoleColor.Cyan);
            Console.WriteLine(textBuffer.ToString());
        }

        return 0;
    }

    static int SpawnController(string task, int maxHistoryLines)
    {
        var shellPid = ProcessMonitor.GetParentShellPid();
        var exePath = Environment.ProcessPath!;

        var escapedTask = task.Replace("\"", "\\\"");
        var arguments = $"--controller {shellPid} --max-history-lines {maxHistoryLines} \"{escapedTask}\"";

        var startInfo = new ProcessStartInfo
        {
            FileName = exePath,
            Arguments = arguments,
            UseShellExecute = false,
            CreateNoWindow = false,
        };

        Process.Start(startInfo);

        return 0;
    }

    static async Task<int> RunController(int shellPid, string task, int maxHistoryLines)
    {
        var config = GetConfig();

        if (config is null)
        {
            return 1;
        }

        ConsoleInputWriter.DisableInput();

        try
        {
            var chatClient = CreateChatClient(config);

            var tools = new AgentTools(shellPid);

            var agent = chatClient.CreateAIAgent(
                name: "Aisha",
                instructions: GetSystemPrompt(),
                tools: [
                    AIFunctionFactory.Create(tools.ExecutePowerShell),
                    AIFunctionFactory.Create(tools.TaskComplete)
                ]);

            var fullTask = BuildFullTask(task, maxHistoryLines);

            int iterations = 0;
            bool taskCompleted = false;

            while (!taskCompleted && iterations < config.MaxIterations)
            {
                iterations++;

                bool hasDisplayedPrefix = false;
                bool hasReceivedText = false;

                await foreach (var update in agent.RunStreamingAsync(fullTask))
                {
                    if (!string.IsNullOrEmpty(update.Text))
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

                if (hasReceivedText)
                {
                    Console.WriteLine();
                }

                if (tools.IsTaskComplete)
                {
                    taskCompleted = true;
                }
                else if (hasReceivedText && !tools.HasExecutedTool)
                {
                    taskCompleted = true;
                }

                tools.ResetToolFlags();
            }

            if (!taskCompleted && iterations >= config.MaxIterations)
            {
                WriteColored("[Aisha] ", ConsoleColor.Yellow);
                Console.WriteLine($"Reached maximum iterations ({config.MaxIterations}). Task may not be complete.");
            }

            return 0;
        }
        catch (Exception exception)
        {
            Console.ForegroundColor = ConsoleColor.Red;
            Console.WriteLine($"Error: {exception.Message}");
            Console.ResetColor();

            return 1;
        }
        finally
        {
            ConsoleInputWriter.EnableInput();
        }
    }

    static AzureOpenAIConfig? GetConfig()
    {
        var configuration = new ConfigurationBuilder()
            .SetBasePath(AppContext.BaseDirectory)
            .AddJsonFile("appsettings.json", optional: true)
            .AddEnvironmentVariables()
            .AddUserSecrets<Program>(optional: true)
            .Build();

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

            return null;
        }

        return new AzureOpenAIConfig(endpoint, deploymentName, apiKey, maxIterations);
    }

    static IChatClient CreateChatClient(AzureOpenAIConfig config)
    {
        AzureOpenAIClient openAIClient;

        if (!string.IsNullOrEmpty(config.ApiKey))
        {
            openAIClient = new AzureOpenAIClient(
                new Uri(config.Endpoint),
                new AzureKeyCredential(config.ApiKey));
        }
        else
        {
            openAIClient = new AzureOpenAIClient(
                new Uri(config.Endpoint),
                new AzureCliCredential());
        }

        return openAIClient
            .GetChatClient(config.DeploymentName)
            .AsIChatClient();
    }

    static string BuildFullTask(string task, int maxHistoryLines)
    {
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

        return contextBuilder.ToString();
    }

    static string GetSystemPrompt()
    {
        return """
            You are Aisha, an AI assistant that helps users accomplish tasks on their Windows computer.
            You can execute PowerShell commands and answer questions from your knowledge.

            Guidelines:
            - Be extremely concise. No unnecessary commentary.
            - Do NOT repeat or summarize command output - the user already sees it in their terminal.
            - Do NOT offer suggestions or ask what to do next unless explicitly asked.
            - Do NOT say "Done" or provide any confirmation after commands - just call TaskComplete silently.
            - Do NOT output any text when calling TaskComplete - call it with no preceding text.
            - If a command fails, try alternatives silently.
            - For complex tasks, execute steps without narrating each one.
            - Only output text if you need to explain something or ask a question.

            Important:
            - Commands execute in the user's actual shell session (cd persists, history works).
            - Be careful with destructive operations.
            - Do NOT search the web - only use your knowledge or PowerShell.
            """;
    }

    static string GetSession(int maxHistoryLines)
    {
        var lines = ConsoleBufferReader.GetBufferLines(maxHistoryLines);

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
