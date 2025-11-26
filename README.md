# Aisha

An AI assistant that helps you accomplish tasks on your Windows computer using PowerShell transcripts as context.

## Features

- **Transcript Integration**: Aisha automatically reads your PowerShell transcript to see both commands AND their output
- **PowerShell Execution**: Can execute PowerShell commands to interact with your system
- **Context-Aware**: Uses complete terminal activity (commands + results) to provide relevant assistance
- **Session-Specific**: Each PowerShell window gets its own transcript for isolated context

## Usage

```powershell
# Basic usage
aisha "what have I been working on?"

# Limit transcript lines to avoid token limits
aisha --max-history-lines 50 "help me with this error"

# Use all available transcript (may hit token limits with large transcript)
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
- **MaxHistoryLines**: Number of recent transcript lines to include as context
  - Default: `10000` (provides extensive context while staying within token limits)
  - Set to `0` for unlimited transcript (⚠️ may exceed token limits if transcript is large)
  - Transcript includes both commands AND their output, providing much richer context than command history alone
  - Transcripts are stored at: `%APPDATA%\Aisha\Transcripts\transcript_<timestamp>_<PID>.txt`

### Token Limits

The model has a token limit (e.g., 272,000 tokens for gpt-4o). If your PowerShell transcript is very large, you may exceed this limit. 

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
3. Delete old transcript files or start a new PowerShell session for a fresh transcript

## Command-Line Options

- `--max-history-lines <number>`: Override the configured transcript line limit for this invocation
  - Example: `aisha --max-history-lines 100 "your task"`

## Authentication

Aisha supports two authentication methods:

1. **API Key**: Set `AzureOpenAI:ApiKey` in appsettings.json
2. **Azure CLI**: If no API key is provided, Aisha will use Azure CLI credentials (requires `az login`)

## How It Works

1. Your PowerShell profile starts a transcript that captures all commands AND their output
2. Aisha reads the recent transcript (both commands and results) as context
3. Combines it with your current request
4. Uses the Azure OpenAI model to understand and respond
5. Can execute PowerShell commands to accomplish tasks
6. Returns results directly to your console

The transcript is used as **ephemeral context** - it's passed to the AI for each request but not permanently stored in a session file. Each PowerShell session gets its own transcript file.

## Prerequisites

**Important:** Aisha requires PowerShell transcripts to be enabled. Your PowerShell profile must include:

```powershell
# Start Aisha transcript for this session
$AishaTranscriptDir = Join-Path $env:APPDATA "Aisha\Transcripts"
if (-not (Test-Path $AishaTranscriptDir)) {
    New-Item -ItemType Directory -Path $AishaTranscriptDir -Force | Out-Null
}
$timestamp = Get-Date -Format "yyyyMMdd_HHmmss"
$env:AISHA_TRANSCRIPT_FILE = Join-Path $AishaTranscriptDir "transcript_${timestamp}_$PID.txt"
Start-Transcript -Path $env:AISHA_TRANSCRIPT_FILE -Append
```

Add this to the end of your PowerShell profile (`$PROFILE`) to ensure transcripts capture only user commands, not profile initialization.
