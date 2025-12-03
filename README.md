# Aisha

An AI assistant that helps you accomplish tasks on your Windows computer by reading your terminal session directly from the console buffer.

## Features

- **Console Buffer Reading**: Aisha reads your terminal session directly from the Windows console buffer to see both commands AND their output
- **PowerShell Execution**: Can execute PowerShell commands to interact with your system
- **Context-Aware**: Uses complete terminal history visible in your console to provide relevant assistance
- **Zero Setup**: Works out of the box with Windows Terminal and PowerShell 7+ - no profile configuration needed

## Usage

```powershell
# Basic usage
aisha "what have I been working on?"

# Limit console history lines to avoid token limits
aisha --max-history-lines 50 "help me with this error"

# Use all available console history (may hit token limits with large history)
aisha --max-history-lines 0 "analyze everything I've done"
```

## Configuration

Edit `appsettings.json` to configure Aisha:

```json
{
  "AzureOpenAI": {
    "Endpoint": "https://your-endpoint.openai.azure.com/",
    "DeploymentName": "gpt-4o",
    "ApiKey": "your-api-key-optional"
  },
  "Agent": {
    "MaxIterations": 20,
    "MaxHistoryLines": 100
  }
}
```

### Configuration Options

- **MaxIterations**: Maximum number of agent iterations before stopping (default: 20)
- **MaxHistoryLines**: Number of recent console lines to include as context
  - Default: `10000` (provides extensive context while staying within token limits)
  - Set to `0` for all available console history (⚠️ may exceed token limits if history is large)
  - Console buffer includes both commands AND their output, providing complete terminal context
  - Note: Limited by Windows console buffer size (typically 9,999 lines, configurable in Windows Terminal settings)

### Token Limits

The model has a token limit (e.g., 272,000 tokens for gpt-4o). If your console history is very large, you may exceed this limit. 

**Token Estimation:**
- Aisha displays an estimated token count when you run a command
- Uses approximation: 1 token ≈ 4 characters (rough estimate for English text)
- Warns if context approaches 200k tokens (leaves buffer before 272k limit)

**Symptoms of hitting token limits:**
- Error: `context_length_exceeded`
- Message about input tokens exceeding configured limit

**Solutions:**
1. Reduce `MaxHistoryLines` in config (try: 5000, 1000, or 500)
2. Use `--max-history-lines` flag with a smaller number
3. Clear your terminal or start a new terminal session

## Command-Line Options

- `--max-history-lines <number>`: Override the configured console history line limit for this invocation
  - Example: `aisha --max-history-lines 100 "your task"`
- `--show-session`: Print the recent terminal session and exit
  - Example: `aisha --show-session`

## Authentication

Aisha supports two authentication methods:

1. **API Key**: Set `AzureOpenAI:ApiKey` in appsettings.json
2. **Azure CLI**: If no API key is provided, Aisha will use Azure CLI credentials (requires `az login`)

## How It Works

1. When Aisha starts, it reads the Windows console buffer to capture your recent terminal session (commands and their output)
2. Extracts the recent history (exactly what you see on screen)
3. Combines it with your current request
4. Uses the Azure OpenAI model to understand and respond
5. Can execute PowerShell commands to accomplish tasks
6. Returns results directly to your console

The console buffer is read on-demand when Aisha starts, capturing exactly what you see on screen. No background logging or file management required.
