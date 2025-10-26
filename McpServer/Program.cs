using System;
using System.IO;
using System.Net.Http;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

class McpServer
{
    private static readonly HttpClient _http = new HttpClient();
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
                    },
                    new
                    {
                        name = "check_weather",
                        description = "Returns current weather for a city via Open-Meteo (online) with offline fallback",
                        inputSchema = new
                        {
                            type = "object",
                            properties = new
                            {
                                city = new { type = "string", description = "City name (e.g., Warszawa)" },
                                units = new { type = "string", description = "metric or imperial", @enum = new[] { "metric", "imperial" } }
                            },
                            required = new[] { "city" }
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
            "get_time" => ExecuteGetTime(),
            "add" => ExecuteAdd(arguments),
            "check_weather" => ExecuteCheckWeather(arguments),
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

    private string ExecuteCheckWeather(JObject? arguments)
    {
        var cityRaw = arguments?["city"]?.ToString() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(cityRaw)) return "City is required";
        var city = cityRaw.Trim();
        var units = arguments?["units"]?.ToString()?.ToLowerInvariant() ?? "metric";

        // Try online via Open-Meteo (no API key). Fallback to offline on failure.
        try
        {
            var online = FetchWeatherOnlineAsync(city, units).GetAwaiter().GetResult();
            if (!string.IsNullOrWhiteSpace(online)) return online;
        }
        catch
        {
            // ignore and fallback
        }

        // Offline fallback dataset (temperatures in °C)
        var data = new Dictionary<string, (double tempC, string condition)>(StringComparer.OrdinalIgnoreCase)
        {
            ["Warszawa"] = (18, "słonecznie"),
            ["Kraków"] = (17, "pochmurno"),
            ["Gdańsk"] = (16, "wietrznie"),
            ["Wrocław"] = (19, "przelotne opady"),
            ["Poznań"] = (18, "częściowe zachmurzenie"),
        };

        if (!data.TryGetValue(city, out var info))
        {
            info = (18, "zmienne");
        }

        double temp = info.tempC;
        string unitSymbol = "°C";
        if (units == "imperial")
        {
            temp = Math.Round((temp * 9 / 5) + 32, 1);
            unitSymbol = "°F";
        }

        return $"[offline] Pogoda w {city}: {info.condition}, temperatura ok. {temp}{unitSymbol}.";
    }

    private async Task<string> FetchWeatherOnlineAsync(string city, string units)
    {
        var unitParam = units == "imperial" ? "fahrenheit" : "celsius";
        var unitSymbol = units == "imperial" ? "°F" : "°C";

        var geoUrl = $"https://geocoding-api.open-meteo.com/v1/search?name={Uri.EscapeDataString(city)}&count=1&language=pl&format=json";
        using (var geoRes = await _http.GetAsync(geoUrl))
        {
            var geoJson = await geoRes.Content.ReadAsStringAsync();
            if (!geoRes.IsSuccessStatusCode) return string.Empty;
            var geo = JObject.Parse(geoJson);
            var results = geo["results"] as JArray;
            if (results == null || results.Count == 0) return string.Empty;
            var first = results[0] as JObject;
            var lat = first?["latitude"]?.ToObject<double?>();
            var lon = first?["longitude"]?.ToObject<double?>();
            var cityOut = first?["name"]?.ToString() ?? city;
            if (lat == null || lon == null) return string.Empty;

            var fcUrl = $"https://api.open-meteo.com/v1/forecast?latitude={lat.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)}&longitude={lon.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)}&current=temperature_2m&temperature_unit={unitParam}&timezone=auto";
            using (var fcRes = await _http.GetAsync(fcUrl))
            {
                var fcJson = await fcRes.Content.ReadAsStringAsync();
                if (!fcRes.IsSuccessStatusCode) return string.Empty;
                var fc = JObject.Parse(fcJson);
                var current = fc["current"] as JObject;
                var temp = current?["temperature_2m"]?.ToObject<double?>();
                if (temp == null) return string.Empty;
                return $"Pogoda w {cityOut}: aktualna temperatura {temp.Value}{unitSymbol} (Open‑Meteo).";
            }
        }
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
