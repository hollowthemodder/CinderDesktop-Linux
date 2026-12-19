# Cinder Code

A Claude-Code-style desktop coding agent for Windows, written in C# / WPF (.NET 10).
It is code-agent only (no plain chat mode) and works with any AI provider you give it an API key for.

## Requirements
- Windows 10/11
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) (to build). To only run a prebuilt copy you need the .NET 10 *Desktop Runtime*.

## Build and run
```powershell
dotnet run
```
or open this folder in Antigravity / VS Code (C# Dev Kit extension), press F5 (config is in `.vscode/`).
Visual Studio 2022+ can open `CinderCode.csproj` directly.

## First launch
Settings opens automatically. Pick a provider (Gemini, OpenAI, Anthropic, OpenRouter, Groq, DeepSeek, Ollama, LM Studio, or your own), paste an API key, use **Test connection**, then **Save & use**.
API keys are stored encrypted (Windows DPAPI, current user only) in `%APPDATA%\CinderCode\settings.json`.
Sessions are saved in `%APPDATA%\CinderCode\sessions\`. Nothing is shipped inside this source with keys.

## Code map
| File | What it does |
|---|---|
| `Agent.cs` | The agent loop: model call -> tool calls -> results, with approvals (max 40 steps) |
| `Tools/ToolRunner.cs` | Tools: read_file, write_file, edit_file, list_dir, glob, grep, run_command (PowerShell) |
| `Llm/Models.cs` | Message types, `ProviderProfile`, provider presets (add new providers/models here) |
| `Llm/OpenAiCompatibleClient.cs` | `/chat/completions` client (Gemini, OpenAI, OpenRouter, Groq, DeepSeek, Ollama, LM Studio) |
| `Llm/AnthropicClient.cs` | Anthropic `/v1/messages` client |
| `MainWindow.xaml(.cs)` | Main UI: sidebar, empty state, transcript, composer, menus |
| `ModelPicker.cs` | The model popup above the model chip |
| `SettingsWindow.xaml(.cs)` | Providers, base URLs, model lists, API keys |
| `Ui.cs` | Theme colors, markdown renderer, tool cards / approval buttons |
| `Anim.cs` | Animation helpers |
| `App.xaml` | Palette and control styles |
| `Storage.cs` | Settings and session persistence |

## Notes
- The C# namespace is `AgentCode` (the app's original name); the product name is Cinder Code. Rename freely.
- Responses are not streamed yet (a good first improvement).
- Writes, edits and commands ask for approval unless you switch the chip to "Auto".
