using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading.Tasks;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

internal class Program
{
    static async Task<int> Main(string[] args)
    {
        try
        {
            LoadDotEnv();
            var config = ClientConfig.FromEnv();
            if (!config.IsValid(out var err))
            {
                Console.Error.WriteLine(err);
                return 1;
            }

            await using var mcp = await McpJsonRpcClient.StartAsync(config.ServerProjectPath);
            await mcp.InitializeAsync();

            var tools = await mcp.ListToolsAsync();
            var toolSpecs = ToolConverter.ToOpenAITools(tools);

            var llm = new AzureChatClient(config);

            bool interactive = args.Length == 0 || (args.Length > 0 && (args[0] == "--chat" || args[0] == "-i"));

            // Base system message
            var baseSystem = new JObject
            {
                ["role"] = "system",
                ["content"] = "Jesteś pomocnikiem. Jeśli to potrzebne, używaj dostępnych narzędzi do wykonania zadania."
            };

            if (interactive)
            {
                var messages = new List<JObject> { baseSystem };
                Console.Error.WriteLine("Interactive chat: wpisz pytanie i Enter. Komendy: /reset, /exit.");
                while (true)
                {
                    Console.Write("you> ");
                    var line = Console.ReadLine();
                    if (line == null) break;
                    var trimmed = line.Trim();
                    if (string.Equals(trimmed, "/exit", StringComparison.OrdinalIgnoreCase) || string.Equals(trimmed, "/quit", StringComparison.OrdinalIgnoreCase))
                        break;
                    if (string.Equals(trimmed, "/reset", StringComparison.OrdinalIgnoreCase))
                    {
                        messages = new List<JObject> { baseSystem };
                        Console.Error.WriteLine("[reset] Historia wyczyszczona.");
                        continue;
                    }
                    if (string.IsNullOrWhiteSpace(trimmed)) continue;

                    // Echo user's query in blue
                    var prevColor = Console.ForegroundColor;
                    Console.ForegroundColor = ConsoleColor.Blue;
                    Console.WriteLine($"you: {trimmed}");
                    Console.ForegroundColor = prevColor;

                    messages.Add(new JObject { ["role"] = "user", ["content"] = trimmed });
                    var answer = await CompleteOnce(messages, toolSpecs, llm, mcp);
                    if (answer == null)
                    {
                        Console.Error.WriteLine("[błąd] Brak odpowiedzi.");
                        continue;
                    }
                    // Assistant response in green
                    prevColor = Console.ForegroundColor;
                    Console.ForegroundColor = ConsoleColor.Green;
                    Console.WriteLine(answer);
                    Console.ForegroundColor = prevColor;
                    messages.Add(new JObject { ["role"] = "assistant", ["content"] = answer });
                }
                return 0;
            }
            else
            {
                var userPrompt = string.Join(" ", args);
                var messages = new List<JObject> { baseSystem, new JObject { ["role"] = "user", ["content"] = userPrompt } };
                var answer = await CompleteOnce(messages, toolSpecs, llm, mcp);
                if (answer == null) return 2;
                // Single-shot: assistant response in green
                var prevColor = Console.ForegroundColor;
                Console.ForegroundColor = ConsoleColor.Green;
                Console.WriteLine(answer);
                Console.ForegroundColor = prevColor;
                return 0;
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Błąd: {ex.Message}\n{ex}");
            return 99;
        }
    }

    private static async Task<string?> CompleteOnce(List<JObject> messages, JArray toolSpecs, AzureChatClient llm, McpJsonRpcClient mcp)
    {
        const int maxToolIterations = 5;
        for (int i = 0; i < maxToolIterations; i++)
        {
            var response = await llm.CreateChatCompletionAsync(messages, toolSpecs);
            var choice = response["choices"]?[0] as JObject;
            if (choice == null)
            {
                return null;
            }

            var msg = choice["message"] as JObject ?? new JObject();

            var toolCalls = msg["tool_calls"] as JArray;
            if (toolCalls == null || !toolCalls.HasValues)
            {
                return msg["content"]?.ToString() ?? string.Empty;
            }

            // Execute tool calls via MCP server
            messages.Add(new JObject
            {
                ["role"] = "assistant",
                ["content"] = msg["content"] ?? string.Empty,
                ["tool_calls"] = toolCalls
            });

            foreach (var tc in toolCalls!)
            {
                var toolCall = (JObject)tc!;
                var callId = toolCall["id"]?.ToString();
                var f = toolCall["function"] as JObject;
                var name = f?["name"]?.ToString() ?? string.Empty;
                var argumentsJson = f?["arguments"]?.ToString() ?? "{}";

                JObject argsObj;
                try { argsObj = string.IsNullOrWhiteSpace(argumentsJson) ? new JObject() : JObject.Parse(argumentsJson); }
                catch { argsObj = new JObject { ["raw"] = argumentsJson }; }

                var resultText = await mcp.CallToolAsync(name, argsObj);

                messages.Add(new JObject
                {
                    ["role"] = "tool",
                    ["tool_call_id"] = callId,
                    ["name"] = name,
                    ["content"] = resultText
                });
            }
        }
        return "[limit] Przekroczono limit iteracji narzędzi.";
    }

    private static void LoadDotEnv()
    {
        try
        {
            string cwd = Directory.GetCurrentDirectory();
            var candidates = new[]
            {
                Path.Combine(cwd, ".env"),
                Path.Combine(Directory.GetParent(cwd)?.FullName ?? cwd, ".env")
            };
            var path = candidates.FirstOrDefault(File.Exists);
            if (path == null) return;

            foreach (var raw in File.ReadAllLines(path))
            {
                var line = raw.Trim();
                if (string.IsNullOrEmpty(line) || line.StartsWith("#")) continue;
                var idx = line.IndexOf('=');
                if (idx <= 0) continue;
                var key = line.Substring(0, idx).Trim();
                var value = line.Substring(idx + 1).Trim();
                // Remove optional surrounding quotes
                if ((value.StartsWith("\"") && value.EndsWith("\"")) || (value.StartsWith("'") && value.EndsWith("'")))
                {
                    value = value.Substring(1, value.Length - 2);
                }
                Environment.SetEnvironmentVariable(key, value);
            }
        }
        catch
        {
            // ignore .env loading errors
        }
    }
}

internal sealed class ClientConfig
{
    public string ApiKey { get; init; } = string.Empty;
    public string Endpoint { get; init; } = string.Empty;
    public string ApiVersion { get; init; } = "2024-08-01-preview";
    public string Deployment { get; init; } = string.Empty;
    public string ServerProjectPath { get; init; } = string.Empty;

    public static ClientConfig FromEnv()
    {
        string cwd = Directory.GetCurrentDirectory();
        // Candidate paths for McpServer.csproj
        var candidates = new[]
        {
            Path.Combine(cwd, "McpServer", "McpServer.csproj"),
            Path.Combine(cwd, "McpServer.csproj"),
            Path.Combine(Directory.GetParent(cwd)?.FullName ?? cwd, "McpServer", "McpServer.csproj"),
            Path.Combine(Directory.GetParent(cwd)?.FullName ?? cwd, "McpServer.csproj")
        };
        string defaultServerProj = candidates.FirstOrDefault(File.Exists) ?? Path.Combine(cwd, "McpServer", "McpServer.csproj");

        return new ClientConfig
        {
            ApiKey = Environment.GetEnvironmentVariable("AZURE_OPENAI_API_KEY")
                     ?? Environment.GetEnvironmentVariable("AZURE_OPENAI_KEY")
                     ?? Environment.GetEnvironmentVariable("OPENAI_API_KEY")
                     ?? string.Empty,
            Endpoint = ToBaseEndpoint(
                Environment.GetEnvironmentVariable("AZURE_OPENAI_ENDPOINT")
                ?? Environment.GetEnvironmentVariable("AZURE_OPENAI_ENDPOINT_BASE")
                ?? Environment.GetEnvironmentVariable("AZURE_OPENAI_RESOURCE_ENDPOINT")
                ?? string.Empty
            ),
            ApiVersion = Environment.GetEnvironmentVariable("AZURE_OPENAI_API_VERSION") ?? "2024-08-01-preview",
            Deployment = Environment.GetEnvironmentVariable("AZURE_OPENAI_CHAT_DEPLOYMENT") ?? string.Empty,
            ServerProjectPath = Environment.GetEnvironmentVariable("MCP_SERVER_PROJECT") ?? defaultServerProj
        };
    }

    public bool IsValid(out string error)
    {
        var missing = new List<string>();
        if (string.IsNullOrWhiteSpace(ApiKey)) missing.Add("AZURE_OPENAI_API_KEY");
        if (string.IsNullOrWhiteSpace(Endpoint)) missing.Add("AZURE_OPENAI_ENDPOINT");
        if (string.IsNullOrWhiteSpace(Deployment)) missing.Add("AZURE_OPENAI_CHAT_DEPLOYMENT");
        if (!File.Exists(ServerProjectPath)) missing.Add($"MCP_SERVER_PROJECT (missing file: {ServerProjectPath})");

        if (missing.Count > 0)
        {
            error = "Brak wymaganych zmiennych: " + string.Join(", ", missing);
            return false;
        }
        error = string.Empty;
        return true;
    }

    private static string ToBaseEndpoint(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return url;
        try
        {
            var uri = new Uri(url);
            if (string.IsNullOrEmpty(uri.Scheme) || string.IsNullOrEmpty(uri.Host)) return url;
            return $"{uri.Scheme}://{uri.Host}";
        }
        catch { return url; }
    }
}

internal sealed class AzureChatClient
{
    private readonly HttpClient _http;
    private readonly ClientConfig _cfg;
    private readonly Uri _chatUri;

    public AzureChatClient(ClientConfig cfg)
    {
        _cfg = cfg;
        _http = new HttpClient();
        _http.DefaultRequestHeaders.Add("api-key", _cfg.ApiKey);
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        _chatUri = new Uri($"{_cfg.Endpoint}/openai/deployments/{_cfg.Deployment}/chat/completions?api-version={_cfg.ApiVersion}");
    }

    public async Task<JObject> CreateChatCompletionAsync(List<JObject> messages, JArray toolSpecs)
    {
        var body = new JObject
        {
            ["messages"] = JArray.FromObject(messages),
            ["tools"] = toolSpecs,
            ["tool_choice"] = "auto",
            ["temperature"] = 0.2,
            ["model"] = _cfg.Deployment
        };

        using var req = new HttpRequestMessage(HttpMethod.Post, _chatUri)
        {
            Content = new StringContent(body.ToString(Formatting.None), Encoding.UTF8, "application/json")
        };

        using var res = await _http.SendAsync(req);
        var json = await res.Content.ReadAsStringAsync();
        if (!res.IsSuccessStatusCode)
        {
            throw new Exception($"Azure OpenAI error {(int)res.StatusCode}: {json}");
        }
        return JObject.Parse(json);
    }
}

internal static class ToolConverter
{
    public static JArray ToOpenAITools(List<McpTool> tools)
    {
        var arr = new JArray();
        foreach (var t in tools)
        {
            var tool = new JObject
            {
                ["type"] = "function",
                ["function"] = new JObject
                {
                    ["name"] = t.Name,
                    ["description"] = t.Description ?? string.Empty,
                    ["parameters"] = t.InputSchema ?? new JObject { ["type"] = "object" }
                }
            };
            arr.Add(tool);
        }
        return arr;
    }
}

internal sealed class McpTool
{
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public JObject? InputSchema { get; set; }
}

internal sealed class McpJsonRpcClient : IAsyncDisposable
{
    private readonly Process _proc;
    private readonly StreamReader _reader;
    private readonly StreamWriter _writer;
    private int _nextId = 1;

    private McpJsonRpcClient(Process proc, StreamReader reader, StreamWriter writer)
    {
        _proc = proc;
        _reader = reader;
        _writer = writer;
    }

    public static async Task<McpJsonRpcClient> StartAsync(string serverProjectPath)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "dotnet",
            Arguments = $"run --project \"{serverProjectPath}\"",
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(serverProjectPath) ?? Directory.GetCurrentDirectory()
        };

        // Ensure the MCP server uses Chinook database if available and not overridden
        try
        {
            var serverDir = Path.GetDirectoryName(serverProjectPath) ?? Directory.GetCurrentDirectory();
            var chinookPath = Path.Combine(serverDir, "chinook.db");
            var currentEnv = Environment.GetEnvironmentVariable("DB_SQLITE_PATH");
            if (string.IsNullOrWhiteSpace(currentEnv) && File.Exists(chinookPath))
            {
                psi.EnvironmentVariables["DB_SQLITE_PATH"] = chinookPath;
            }
        }
        catch { /* ignore env setup errors */ }

        var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
        proc.ErrorDataReceived += (s, e) => { if (!string.IsNullOrEmpty(e.Data)) Console.Error.WriteLine($"[server] {e.Data}"); };

        if (!proc.Start()) throw new Exception("Nie udało się uruchomić serwera MCP");
        proc.BeginErrorReadLine();

        var reader = new StreamReader(proc.StandardOutput.BaseStream, Encoding.UTF8);
        var writer = new StreamWriter(proc.StandardInput.BaseStream, new UTF8Encoding(false)) { AutoFlush = true };

        // Give server a moment to start
        await Task.Delay(200);

        return new McpJsonRpcClient(proc, reader, writer);
    }

    public async Task InitializeAsync()
    {
        var req = new JObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = NextId(),
            ["method"] = "initialize",
            ["params"] = new JObject
            {
                ["protocolVersion"] = "2024-11-05",
                ["clientInfo"] = new JObject
                {
                    ["name"] = "csharp-mcp-client",
                    ["version"] = "1.0.0"
                }
            }
        };
        await SendAsync(req);
        await ReadAsync(); // ignore the content for now
    }

    public async Task<List<McpTool>> ListToolsAsync()
    {
        var req = new JObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = NextId(),
            ["method"] = "tools/list"
        };
        await SendAsync(req);
        var res = await ReadAsync();
        var result = res["result"] as JObject;
        var toolsArr = result?["tools"] as JArray ?? new JArray();
        var list = new List<McpTool>();
        foreach (var tkn in toolsArr)
        {
            var t = (JObject)tkn;
            list.Add(new McpTool
            {
                Name = t["name"]?.ToString() ?? string.Empty,
                Description = t["description"]?.ToString(),
                InputSchema = t["inputSchema"] as JObject
            });
        }
        return list;
    }

    public async Task<string> CallToolAsync(string name, JObject arguments)
    {
        var req = new JObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = NextId(),
            ["method"] = "tools/call",
            ["params"] = new JObject
            {
                ["name"] = name,
                ["arguments"] = arguments
            }
        };
        await SendAsync(req);
        var res = await ReadAsync();
        var result = res["result"] as JObject;
        var contentArr = result?["content"] as JArray;
        var first = contentArr?.Count > 0 ? contentArr[0] as JObject : null;
        var text = first?["text"]?.ToString() ?? string.Empty;
        return text;
    }

    private async Task SendAsync(JObject req)
    {
        var json = req.ToString(Formatting.None);
        await _writer.WriteLineAsync(json);
    }

    private async Task<JObject> ReadAsync()
    {
        var line = await _reader.ReadLineAsync();
        if (line == null) throw new EndOfStreamException("MCP server closed the stream");
        try
        {
            return JObject.Parse(line);
        }
        catch (Exception ex)
        {
            throw new Exception($"Invalid JSON from MCP server: {line}\n{ex.Message}");
        }
    }

    private int NextId() => _nextId++;

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (!_proc.HasExited)
            {
                _proc.Kill(entireProcessTree: true);
                await _proc.WaitForExitAsync();
            }
        }
        catch { /* ignore */ }
        _reader.Dispose();
        _writer.Dispose();
        _proc.Dispose();
    }
}
