using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading.Tasks;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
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

            // Start MCP server via SDK client transport (stdio)
            var stdioOptions = new StdioClientTransportOptions
            {
                Name = "csharp-mcp-server",
                Command = "dotnet",
                Arguments = new List<string> { "run", "--project", config.ServerProjectPath },
                WorkingDirectory = Path.GetDirectoryName(config.ServerProjectPath)
            };
            // Surface server logs in the client terminal (stderr) for visibility
            stdioOptions.StandardErrorLines = line =>
            {
                if (!string.IsNullOrWhiteSpace(line))
                {
                    Console.Error.WriteLine($"[mcp-server] {line}");
                }
            };
            // Pass Chinook path if present and env not set
            try
            {
                var serverDir = Path.GetDirectoryName(config.ServerProjectPath) ?? Directory.GetCurrentDirectory();
                var chinookPath = Path.Combine(serverDir, "chinook.db");
                if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DB_SQLITE_PATH")) && File.Exists(chinookPath))
                {
                    stdioOptions.EnvironmentVariables = new Dictionary<string, string?> { ["DB_SQLITE_PATH"] = chinookPath };
                }
            }
            catch { }

            var clientTransport = new StdioClientTransport(stdioOptions);
            await using var mcp = await McpClient.CreateAsync(clientTransport);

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

    private static async Task<string?> CompleteOnce(List<JObject> messages, JArray toolSpecs, AzureChatClient llm, McpClient mcp)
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

                // Convert JObject args to Dictionary<string, object?> for SDK
                var dict = new Dictionary<string, object?>();
                foreach (var prop in argsObj.Properties())
                {
                    dict[prop.Name] = (prop.Value as JValue)?.Value ?? prop.Value;
                }

                var result = await mcp.CallToolAsync(name, dict);
                var text = result.Content.FirstOrDefault(c => c.Type == "text") is TextContentBlock tcb ? tcb.Text : string.Empty;

                messages.Add(new JObject
                {
                    ["role"] = "tool",
                    ["tool_call_id"] = callId,
                    ["name"] = name,
                    ["content"] = text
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
    public static JArray ToOpenAITools(IList<McpClientTool> tools)
    {
        var arr = new JArray();
        foreach (var t in tools)
        {
            JObject parameters;
            try
            {
                var raw = t.JsonSchema.GetRawText();
                parameters = string.IsNullOrWhiteSpace(raw) ? new JObject { ["type"] = "object" } : JObject.Parse(raw);
            }
            catch
            {
                parameters = new JObject { ["type"] = "object" };
            }

            var tool = new JObject
            {
                ["type"] = "function",
                ["function"] = new JObject
                {
                    ["name"] = t.Name,
                    ["description"] = t.Description ?? string.Empty,
                    ["parameters"] = parameters
                }
            };
            arr.Add(tool);
        }
        return arr;
    }
}
