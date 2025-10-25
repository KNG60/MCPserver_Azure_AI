using System;
using System.IO;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

class McpServer
{
    static async Task Main(string[] args)
    {
        var server = new McpServer();
        await server.RunAsync();
    }

    private async Task RunAsync()
    {
        Console.Error.WriteLine("MCP Server started...");
        
        using var stdin = Console.OpenStandardInput();
        using var stdout = Console.OpenStandardOutput();
        using var reader = new StreamReader(stdin, Encoding.UTF8);
        using var writer = new StreamWriter(stdout, Encoding.UTF8) { AutoFlush = true };

        while (true)
        {
            try
            {
                var line = await reader.ReadLineAsync();
                if (line == null)
                {
                    Console.Error.WriteLine("End of input stream");
                    break;
                }

                Console.Error.WriteLine($"Received: {line}");

                var request = JObject.Parse(line);
                var response = HandleRequest(request);

                var responseJson = JsonConvert.SerializeObject(response);
                Console.Error.WriteLine($"Sending: {responseJson}");
                
                await writer.WriteLineAsync(responseJson);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Error: {ex.Message}");
                var errorResponse = new
                {
                    jsonrpc = "2.0",
                    id = (object?)null,
                    error = new
                    {
                        code = -32603,
                        message = ex.Message
                    }
                };
                await writer.WriteLineAsync(JsonConvert.SerializeObject(errorResponse));
            }
        }
    }

    private object HandleRequest(JObject request)
    {
        var method = request["method"]?.ToString();
        var id = request["id"];
        var @params = request["params"] as JObject;

        Console.Error.WriteLine($"Method: {method}");

        return method switch
        {
            "initialize" => HandleInitialize(id, @params),
            "tools/list" => HandleToolsList(id),
            "tools/call" => HandleToolsCall(id, @params),
            "resources/list" => HandleResourcesList(id),
            "prompts/list" => HandlePromptsList(id),
            _ => new
            {
                jsonrpc = "2.0",
                id = id,
                error = new
                {
                    code = -32601,
                    message = $"Method not found: {method}"
                }
            }
        };
    }

    private object HandleInitialize(JToken? id, JObject? @params)
    {
        return new
        {
            jsonrpc = "2.0",
            id = id,
            result = new
            {
                protocolVersion = "2024-11-05",
                capabilities = new
                {
                    tools = new { },
                    resources = new { },
                    prompts = new { }
                },
                serverInfo = new
                {
                    name = "simple-csharp-mcp-server",
                    version = "1.0.0"
                }
            }
        };
    }

    private object HandleToolsList(JToken? id)
    {
        return new
        {
            jsonrpc = "2.0",
            id = id,
            result = new
            {
                tools = new object[]
                {
                    new
                    {
                        name = "echo",
                        description = "Echoes back the provided message",
                        inputSchema = new
                        {
                            type = "object",
                            properties = new
                            {
                                message = new
                                {
                                    type = "string",
                                    description = "Message to echo back"
                                }
                            },
                            required = new[] { "message" }
                        }
                    },
                    new
                    {
                        name = "get_time",
                        description = "Returns the current server time",
                        inputSchema = new
                        {
                            type = "object",
                            properties = new { }
                        }
                    },
                    new
                    {
                        name = "add",
                        description = "Adds two numbers together",
                        inputSchema = new
                        {
                            type = "object",
                            properties = new
                            {
                                a = new
                                {
                                    type = "number",
                                    description = "First number"
                                },
                                b = new
                                {
                                    type = "number",
                                    description = "Second number"
                                }
                            },
                            required = new[] { "a", "b" }
                        }
                    }
                }
            }
        };
    }

    private object HandleToolsCall(JToken? id, JObject? @params)
    {
        var toolName = @params?["name"]?.ToString();
        var arguments = @params?["arguments"] as JObject;

        Console.Error.WriteLine($"Tool: {toolName}");

        var content = toolName switch
        {
            "echo" => ExecuteEcho(arguments),
            "get_time" => ExecuteGetTime(),
            "add" => ExecuteAdd(arguments),
            _ => throw new Exception($"Unknown tool: {toolName}")
        };

        return new
        {
            jsonrpc = "2.0",
            id = id,
            result = new
            {
                content = new[]
                {
                    new
                    {
                        type = "text",
                        text = content
                    }
                }
            }
        };
    }

    private string ExecuteEcho(JObject? arguments)
    {
        var message = arguments?["message"]?.ToString() ?? "No message provided";
        return $"Echo: {message}";
    }

    private string ExecuteGetTime()
    {
        return $"Current server time: {DateTime.Now:yyyy-MM-dd HH:mm:ss}";
    }

    private string ExecuteAdd(JObject? arguments)
    {
        var a = arguments?["a"]?.ToObject<double>() ?? 0;
        var b = arguments?["b"]?.ToObject<double>() ?? 0;
        var result = a + b;
        return $"{a} + {b} = {result}";
    }

    private object HandleResourcesList(JToken? id)
    {
        return new
        {
            jsonrpc = "2.0",
            id = id,
            result = new
            {
                resources = new object[] { }
            }
        };
    }

    private object HandlePromptsList(JToken? id)
    {
        return new
        {
            jsonrpc = "2.0",
            id = id,
            result = new
            {
                prompts = new object[] { }
            }
        };
    }
}
