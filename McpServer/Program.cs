using System;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Linq;
using System.Globalization;
using System.Collections.Generic;
using System.Diagnostics;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Microsoft.Data.Sqlite;

class McpServer
{
    private static readonly HttpClient _http = new HttpClient();
    private static readonly string _dbPath = Environment.GetEnvironmentVariable("DB_SQLITE_PATH")
        ?? Path.Combine(AppContext.BaseDirectory, "data.sqlite");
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
                        name = "check_url",
                        description = "Checks if a given URL is reachable and returns HTTP status and latency",
                        inputSchema = new
                        {
                            type = "object",
                            properties = new
                            {
                                url = new { type = "string", description = "Absolute URL to check (e.g., https://example.com)" },
                                method = new { type = "string", description = "Preferred HTTP method (HEAD or GET)", @enum = new[] { "HEAD", "GET" } },
                                timeoutMs = new { type = "integer", description = "Timeout in milliseconds (100-10000)", minimum = 100, maximum = 10000 }
                            },
                            required = new[] { "url" }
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
                    },
                    new
                    {
                        name = "db_query",
                        description = "Executes a read-only SQL SELECT against a SQLite database and returns rows as JSON (limited)",
                        inputSchema = new
                        {
                            type = "object",
                            properties = new
                            {
                                sql = new { type = "string", description = "SELECT statement with optional parameters (use @name placeholders)" },
                                parameters = new { type = "object", description = "Key-value map of parameters (without @ prefix allowed)" },
                                limit = new { type = "integer", description = "Max rows to return (default 100, max 1000)", minimum = 1, maximum = 1000 }
                            },
                            required = new[] { "sql" }
                        }
                    },
                    new
                    {
                        name = "db_execute",
                        description = "Executes a non-SELECT SQL statement (INSERT/UPDATE/DELETE/DDL) against SQLite and returns affected rows",
                        inputSchema = new
                        {
                            type = "object",
                            properties = new
                            {
                                sql = new { type = "string", description = "Non-SELECT SQL with optional parameters (use @name placeholders)" },
                                parameters = new { type = "object", description = "Key-value map of parameters (without @ prefix allowed)" }
                            },
                            required = new[] { "sql" }
                        }
                    },
                    new
                    {
                        name = "db_schema",
                        description = "Returns SQLite schema (tables and columns) as JSON",
                        inputSchema = new
                        {
                            type = "object",
                            properties = new { }
                        }
                    },
                    new
                    {
                        name = "db_find_track_artist",
                        description = "Finds tracks by title and returns track, album and artist from Chinook schema",
                        inputSchema = new
                        {
                            type = "object",
                            properties = new
                            {
                                title = new { type = "string", description = "Track title to search (substring match)" },
                                limit = new { type = "integer", description = "Max rows (default 10, max 50)", minimum = 1, maximum = 50 }
                            },
                            required = new[] { "title" }
                        }
                    },
                    new
                    {
                        name = "db_list_tracks_by_artist",
                        description = "Lists tracks for a given artist (joins tracks→albums→artists) in Chinook schema",
                        inputSchema = new
                        {
                            type = "object",
                            properties = new
                            {
                                artist = new { type = "string", description = "Artist name (substring match)" },
                                limit = new { type = "integer", description = "Max rows (default 200, max 1000)", minimum = 1, maximum = 1000 }
                            },
                            required = new[] { "artist" }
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
            "check_url" => ExecuteCheckUrl(arguments),
            "check_weather" => ExecuteCheckWeather(arguments),
            "db_query" => ExecuteDbQuery(arguments),
            "db_execute" => ExecuteDbExecute(arguments),
            "db_schema" => ExecuteDbSchema(),
            "db_find_track_artist" => ExecuteDbFindTrackArtist(arguments),
            "db_list_tracks_by_artist" => ExecuteDbListTracksByArtist(arguments),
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

    private string ExecuteCheckUrl(JObject? arguments)
    {
        var url = arguments?["url"]?.ToString()?.Trim();
        if (string.IsNullOrWhiteSpace(url)) return "Parameter 'url' is required";
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            return "Provide a valid absolute http(s) URL";

        var methodPref = (arguments?["method"]?.ToString() ?? "HEAD").ToUpperInvariant();
        if (methodPref != "HEAD" && methodPref != "GET") methodPref = "HEAD";
        int timeoutMs = arguments?["timeoutMs"]?.ToObject<int?>() ?? 3000;
        if (timeoutMs < 100) timeoutMs = 100; if (timeoutMs > 10000) timeoutMs = 10000;

        try
        {
            using var cts = new System.Threading.CancellationTokenSource(timeoutMs);
            var sw = Stopwatch.StartNew();

            var ok = TryRequest(uri, methodPref, cts.Token, out var status, out var reason);
            if (!ok && methodPref == "HEAD")
            {
                // Fallback to GET if HEAD rejected/failed
                ok = TryRequest(uri, "GET", cts.Token, out status, out reason);
            }
            sw.Stop();

            if (ok)
            {
                return $"URL {uri} dostępny (status {(int)status} {reason}, {sw.ElapsedMilliseconds}ms)";
            }
            else
            {
                return $"URL {uri} nieosiągalny (status {(int)status} {reason}, {sw.ElapsedMilliseconds}ms)";
            }
        }
        catch (TaskCanceledException)
        {
            return $"URL {uri} timeout po {timeoutMs}ms";
        }
        catch (Exception ex)
        {
            return $"URL {uri} błąd: {ex.Message}";
        }
    }

    private bool TryRequest(Uri uri, string method, System.Threading.CancellationToken ct, out System.Net.HttpStatusCode status, out string reason)
    {
        try
        {
            using var req = new HttpRequestMessage(method == "HEAD" ? HttpMethod.Head : HttpMethod.Get, uri);
            using var resp = _http.Send(req, HttpCompletionOption.ResponseHeadersRead, ct);
            status = resp.StatusCode;
            reason = resp.ReasonPhrase ?? status.ToString();
            return (int)status >= 200 && (int)status < 400;
        }
        catch (HttpRequestException ex) when (ex.StatusCode.HasValue)
        {
            status = ex.StatusCode.Value;
            reason = ex.Message;
            return false;
        }
        catch (Exception ex)
        {
            status = 0;
            reason = ex.Message;
            return false;
        }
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

    private string ExecuteDbQuery(JObject? arguments)
    {
        var sql = arguments?["sql"]?.ToString()?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(sql)) return "Parameter 'sql' is required";
        var firstWord = sql.Split(new[] { ' ', '\t', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.ToUpperInvariant();
        if (firstWord != "SELECT" && !sql.TrimStart().StartsWith("WITH", StringComparison.OrdinalIgnoreCase))
            return "db_query accepts only SELECT (or WITH ... SELECT) statements";

        int limit = arguments?["limit"]?.ToObject<int?>() ?? 100;
        if (limit < 1) limit = 1; if (limit > 1000) limit = 1000;

        var parameters = arguments?["parameters"] as JObject;

        try
        {
            var csb = new SqliteConnectionStringBuilder { DataSource = _dbPath };
            using var conn = new SqliteConnection(csb.ToString());
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = sql;

            if (parameters != null)
            {
                foreach (var prop in parameters.Properties())
                {
                    var name = prop.Name.StartsWith("@") ? prop.Name : "@" + prop.Name;
                    var value = (prop.Value as JValue)?.Value;
                    var p = cmd.CreateParameter();
                    p.ParameterName = name;
                    p.Value = value ?? DBNull.Value;
                    cmd.Parameters.Add(p);
                }
            }

            using var reader = cmd.ExecuteReader();
            var rows = new JArray();
            int count = 0;
            while (reader.Read() && count < limit)
            {
                var row = new JObject();
                for (int i = 0; i < reader.FieldCount; i++)
                {
                    var colName = reader.GetName(i);
                    var val = reader.IsDBNull(i) ? null : reader.GetValue(i);
                    row[colName] = val == null ? JValue.CreateNull() : JToken.FromObject(val);
                }
                rows.Add(row);
                count++;
            }

            var resultObj = new JObject
            {
                ["rows"] = rows,
                ["rowCount"] = count,
                ["path"] = _dbPath
            };
            return resultObj.ToString(Formatting.None);
        }
        catch (Exception ex)
        {
            return $"db_query error: {ex.Message}";
        }
    }

    private string ExecuteDbExecute(JObject? arguments)
    {
        var sql = arguments?["sql"]?.ToString()?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(sql)) return "Parameter 'sql' is required";
        var firstWord = sql.Split(new[] { ' ', '\t', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.ToUpperInvariant();
        if (firstWord == "SELECT" || sql.TrimStart().StartsWith("WITH", StringComparison.OrdinalIgnoreCase))
            return "db_execute does not allow SELECT statements";

        var parameters = arguments?["parameters"] as JObject;

        try
        {
            var csb = new SqliteConnectionStringBuilder { DataSource = _dbPath };
            using var conn = new SqliteConnection(csb.ToString());
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = sql;

            if (parameters != null)
            {
                foreach (var prop in parameters.Properties())
                {
                    var name = prop.Name.StartsWith("@") ? prop.Name : "@" + prop.Name;
                    var value = (prop.Value as JValue)?.Value;
                    var p = cmd.CreateParameter();
                    p.ParameterName = name;
                    p.Value = value ?? DBNull.Value;
                    cmd.Parameters.Add(p);
                }
            }

            int affected = cmd.ExecuteNonQuery();
            return $"db_execute ok, affectedRows={affected}, path={_dbPath}";
        }
        catch (Exception ex)
        {
            return $"db_execute error: {ex.Message}";
        }
    }

    private string ExecuteDbSchema()
    {
        try
        {
            var csb = new SqliteConnectionStringBuilder { DataSource = _dbPath };
            using var conn = new SqliteConnection(csb.ToString());
            conn.Open();
            var tables = new JArray();
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%' ORDER BY name";
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    var tbl = r.GetString(0);
                    var cols = new JArray();
                    using var cmd2 = conn.CreateCommand();
                    cmd2.CommandText = $"PRAGMA table_info('{tbl.Replace("'","''")}')";
                    using var r2 = cmd2.ExecuteReader();
                    while (r2.Read())
                    {
                        cols.Add(new JObject
                        {
                            ["cid"] = r2.GetInt32(0),
                            ["name"] = r2.GetString(1),
                            ["type"] = r2.IsDBNull(2) ? null : r2.GetString(2),
                            ["notnull"] = r2.GetInt32(3) == 1,
                            ["dflt_value"] = r2.IsDBNull(4) ? JValue.CreateNull() : JToken.FromObject(r2.GetValue(4)!),
                            ["pk"] = r2.GetInt32(5) == 1
                        });
                    }
                    tables.Add(new JObject { ["table"] = tbl, ["columns"] = cols });
                }
            }
            var obj = new JObject
            {
                ["path"] = _dbPath,
                ["tables"] = tables
            };
            return obj.ToString(Formatting.None);
        }
        catch (Exception ex)
        {
            return $"db_schema error: {ex.Message}";
        }
    }

    private string ExecuteDbFindTrackArtist(JObject? arguments)
    {
        var title = arguments?["title"]?.ToString() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(title)) return "Parameter 'title' is required";
        int limit = arguments?["limit"]?.ToObject<int?>() ?? 10;
        if (limit < 1) limit = 1; if (limit > 50) limit = 50;

        try
        {
            var csb = new SqliteConnectionStringBuilder { DataSource = _dbPath };
            using var conn = new SqliteConnection(csb.ToString());
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"SELECT t.TrackId, t.Name AS Track, al.Title AS Album, ar.Name AS Artist
                                 FROM tracks t
                                 JOIN albums al ON t.AlbumId = al.AlbumId
                                 JOIN artists ar ON al.ArtistId = ar.ArtistId
                                 WHERE t.Name LIKE @title
                                 ORDER BY t.Name
                                 LIMIT @limit";
            var p1 = cmd.CreateParameter(); p1.ParameterName = "@title"; p1.Value = "%" + title + "%"; cmd.Parameters.Add(p1);
            var p2 = cmd.CreateParameter(); p2.ParameterName = "@limit"; p2.Value = limit; cmd.Parameters.Add(p2);

            using var r = cmd.ExecuteReader();
            var rows = new JArray();
            while (r.Read())
            {
                rows.Add(new JObject
                {
                    ["TrackId"] = r.GetInt32(0),
                    ["Track"] = r.GetString(1),
                    ["Album"] = r.IsDBNull(2) ? null : r.GetString(2),
                    ["Artist"] = r.GetString(3)
                });
            }
            var obj = new JObject { ["rows"] = rows, ["path"] = _dbPath };
            return obj.ToString(Formatting.None);
        }
        catch (Exception ex)
        {
            return $"db_find_track_artist error: {ex.Message}";
        }
    }

    private string ExecuteDbListTracksByArtist(JObject? arguments)
    {
        var artist = arguments?["artist"]?.ToString() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(artist)) return "Parameter 'artist' is required";
        int limit = arguments?["limit"]?.ToObject<int?>() ?? 200;
        if (limit < 1) limit = 1; if (limit > 1000) limit = 1000;

        try
        {
            var csb = new SqliteConnectionStringBuilder { DataSource = _dbPath };
            using var conn = new SqliteConnection(csb.ToString());
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"SELECT ar.Name AS Artist, al.Title AS Album, t.Name AS Track
                                 FROM tracks t
                                 JOIN albums al ON t.AlbumId = al.AlbumId
                                 JOIN artists ar ON al.ArtistId = ar.ArtistId
                                 WHERE ar.Name LIKE @artist
                                 ORDER BY ar.Name, al.Title, t.Name
                                 LIMIT @limit";
            var p1 = cmd.CreateParameter(); p1.ParameterName = "@artist"; p1.Value = "%" + artist + "%"; cmd.Parameters.Add(p1);
            var p2 = cmd.CreateParameter(); p2.ParameterName = "@limit"; p2.Value = limit; cmd.Parameters.Add(p2);

            using var r = cmd.ExecuteReader();
            var rows = new JArray();
            while (r.Read())
            {
                rows.Add(new JObject
                {
                    ["Artist"] = r.GetString(0),
                    ["Album"] = r.IsDBNull(1) ? null : r.GetString(1),
                    ["Track"] = r.GetString(2)
                });
            }
            var obj = new JObject { ["rows"] = rows, ["path"] = _dbPath };
            return obj.ToString(Formatting.None);
        }
        catch (Exception ex)
        {
            return $"db_list_tracks_by_artist error: {ex.Message}";
        }
    }
}
