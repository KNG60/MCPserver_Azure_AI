using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Server;

var builder = Host.CreateApplicationBuilder(args);
builder.Logging.AddConsole(o =>
{
    // Write all logs to stderr so stdio protocol stays clean on stdout
    o.LogToStandardErrorThreshold = LogLevel.Trace;
});

builder.Services
    .AddMcpServer(options =>
    {
        options.ServerInfo = new() { Name = "simple-csharp-mcp-server", Version = "1.0.0" };
    })
    .WithStdioServerTransport()
    .WithToolsFromAssembly();

await builder.Build().RunAsync();

[McpServerToolType]
internal static class UtilityTools
{
    private static readonly HttpClient _http = new HttpClient();

    [McpServerTool(Name = "get_time"), Description("Returns the current server time")]
    public static string GetTime() => $"Current server time: {DateTime.Now:yyyy-MM-dd HH:mm:ss}";

    [McpServerTool(Name = "check_url"), Description("Checks if a given URL is reachable and returns HTTP status and latency")]
    public static string CheckUrl(
        [Description("Absolute URL to check (e.g., https://example.com)")] string url,
        [Description("Preferred HTTP method (HEAD or GET)")] string? method = "HEAD",
        [Description("Timeout in milliseconds (100-10000)")] int timeoutMs = 3000)
    {
        if (string.IsNullOrWhiteSpace(url)) return "Parameter 'url' is required";
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            return "Provide a valid absolute http(s) URL";

        var methodPref = (method ?? "HEAD").ToUpperInvariant();
        if (methodPref != "HEAD" && methodPref != "GET") methodPref = "HEAD";
        if (timeoutMs < 100) timeoutMs = 100; if (timeoutMs > 10000) timeoutMs = 10000;

        try
        {
            using var cts = new CancellationTokenSource(timeoutMs);
            var sw = Stopwatch.StartNew();

            var ok = TryRequest(uri, methodPref, cts.Token, out var status, out var reason);
            if (!ok && methodPref == "HEAD")
            {
                ok = TryRequest(uri, "GET", cts.Token, out status, out reason);
            }
            sw.Stop();

            return ok
                ? $"URL {uri} dostępny (status {(int)status} {reason}, {sw.ElapsedMilliseconds}ms)"
                : $"URL {uri} nieosiągalny (status {(int)status} {reason}, {sw.ElapsedMilliseconds}ms)";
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

    private static bool TryRequest(Uri uri, string method, CancellationToken ct, out System.Net.HttpStatusCode status, out string reason)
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

    [McpServerTool(Name = "check_weather"), Description("Returns current weather for a city via Open-Meteo (online) with offline fallback")]
    public static async Task<string> CheckWeather(
        [Description("City name (e.g., Warszawa)")] string city,
        [Description("metric or imperial")] string units = "metric")
    {
        if (string.IsNullOrWhiteSpace(city)) return "City is required";
        city = city.Trim();
        units = (units ?? "metric").ToLowerInvariant();

        try
        {
            var online = await FetchWeatherOnlineAsync(city, units);
            if (!string.IsNullOrWhiteSpace(online)) return online;
        }
        catch { }

        var data = new Dictionary<string, (double tempC, string condition)>(StringComparer.OrdinalIgnoreCase)
        {
            ["Warszawa"] = (18, "słonecznie"),
            ["Kraków"] = (17, "pochmurno"),
            ["Gdańsk"] = (16, "wietrznie"),
            ["Wrocław"] = (19, "przelotne opady"),
            ["Poznań"] = (18, "częściowe zachmurzenie"),
        };

        if (!data.TryGetValue(city, out var info)) info = (18, "zmienne");

        double temp = info.tempC;
        string unitSymbol = "°C";
        if (units == "imperial") { temp = Math.Round((temp * 9 / 5) + 32, 1); unitSymbol = "°F"; }

        return $"[offline] Pogoda w {city}: {info.condition}, temperatura ok. {temp}{unitSymbol}.";
    }

    private static async Task<string> FetchWeatherOnlineAsync(string city, string units)
    {
        var unitParam = units == "imperial" ? "fahrenheit" : "celsius";
        var unitSymbol = units == "imperial" ? "°F" : "°C";

        var geoUrl = $"https://geocoding-api.open-meteo.com/v1/search?name={Uri.EscapeDataString(city)}&count=1&language=pl&format=json";
        using (var geoRes = await _http.GetAsync(geoUrl))
        {
            var geoJson = await geoRes.Content.ReadAsStringAsync();
            if (!geoRes.IsSuccessStatusCode) return string.Empty;
            using var geoDoc = JsonDocument.Parse(geoJson);
            var results = geoDoc.RootElement.GetProperty("results");
            if (results.GetArrayLength() == 0) return string.Empty;
            var first = results[0];
            if (!first.TryGetProperty("latitude", out var latEl) || !first.TryGetProperty("longitude", out var lonEl)) return string.Empty;
            var lat = latEl.GetDouble();
            var lon = lonEl.GetDouble();
            var cityOut = first.TryGetProperty("name", out var nameEl) ? nameEl.GetString() ?? city : city;

            var fcUrl = $"https://api.open-meteo.com/v1/forecast?latitude={lat.ToString(System.Globalization.CultureInfo.InvariantCulture)}&longitude={lon.ToString(System.Globalization.CultureInfo.InvariantCulture)}&current=temperature_2m&temperature_unit={unitParam}&timezone=auto";
            using (var fcRes = await _http.GetAsync(fcUrl))
            {
                var fcJson = await fcRes.Content.ReadAsStringAsync();
                if (!fcRes.IsSuccessStatusCode) return string.Empty;
                using var fcDoc = JsonDocument.Parse(fcJson);
                if (!fcDoc.RootElement.TryGetProperty("current", out var current) || !current.TryGetProperty("temperature_2m", out var tempEl)) return string.Empty;
                var temp = tempEl.GetDouble();
                return $"Pogoda w {cityOut}: aktualna temperatura {temp}{unitSymbol} (Open‑Meteo).";
            }
        }
    }
}

[McpServerToolType]
internal static class DbTools
{
    private static readonly string _dbPath = Environment.GetEnvironmentVariable("DB_SQLITE_PATH")
        ?? Path.Combine(AppContext.BaseDirectory, "data.sqlite");

    [McpServerTool(Name = "db_query"), Description("Executes a read-only SQL SELECT against a SQLite database and returns rows as JSON (limited)")]
    public static string DbQuery(
        [Description("SELECT statement with optional parameters (use @name placeholders)")] string sql,
        [Description("Key-value map of parameters (without @ prefix allowed)")] Dictionary<string, object?>? parameters = null,
        [Description("Max rows to return (default 100, max 1000)")] int limit = 100)
    {
        if (string.IsNullOrWhiteSpace(sql)) return "Parameter 'sql' is required";
        var firstWord = sql.Split(new[] { ' ', '\t', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.ToUpperInvariant();
        if (firstWord != "SELECT" && !sql.TrimStart().StartsWith("WITH", StringComparison.OrdinalIgnoreCase))
            return "db_query accepts only SELECT (or WITH ... SELECT) statements";
        if (limit < 1) limit = 1; if (limit > 1000) limit = 1000;

        try
        {
            var csb = new SqliteConnectionStringBuilder { DataSource = _dbPath };
            using var conn = new SqliteConnection(csb.ToString());
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = sql;

            if (parameters != null)
            {
                foreach (var kvp in parameters)
                {
                    var name = kvp.Key.StartsWith("@") ? kvp.Key : "@" + kvp.Key;
                    var p = cmd.CreateParameter();
                    p.ParameterName = name;
                    p.Value = kvp.Value ?? DBNull.Value;
                    cmd.Parameters.Add(p);
                }
            }

            using var reader = cmd.ExecuteReader();
            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream))
            {
                writer.WriteStartObject();
                writer.WriteString("path", _dbPath);
                writer.WriteStartArray("rows");
                int count = 0;
                while (reader.Read() && count < limit)
                {
                    writer.WriteStartObject();
                    for (int i = 0; i < reader.FieldCount; i++)
                    {
                        var colName = reader.GetName(i);
                        if (reader.IsDBNull(i)) { writer.WriteNull(colName); continue; }
                        var val = reader.GetValue(i);
                        writer.WritePropertyName(colName);
                        JsonSerializer.Serialize(writer, val, val.GetType());
                    }
                    writer.WriteEndObject();
                    count++;
                }
                writer.WriteEndArray();
                writer.WriteEndObject();
            }
            return System.Text.Encoding.UTF8.GetString(stream.ToArray());
        }
        catch (Exception ex)
        {
            return $"db_query error: {ex.Message}";
        }
    }

    [McpServerTool(Name = "db_execute"), Description("Executes a non-SELECT SQL statement (INSERT/UPDATE/DELETE/DDL) against SQLite and returns affected rows")]
    public static string DbExecute(
        [Description("Non-SELECT SQL with optional parameters (use @name placeholders)")] string sql,
        [Description("Key-value map of parameters (without @ prefix allowed)")] Dictionary<string, object?>? parameters = null)
    {
        if (string.IsNullOrWhiteSpace(sql)) return "Parameter 'sql' is required";
        var firstWord = sql.Split(new[] { ' ', '\t', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.ToUpperInvariant();
        if (firstWord == "SELECT" || sql.TrimStart().StartsWith("WITH", StringComparison.OrdinalIgnoreCase))
            return "db_execute does not allow SELECT statements";

        try
        {
            var csb = new SqliteConnectionStringBuilder { DataSource = _dbPath };
            using var conn = new SqliteConnection(csb.ToString());
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = sql;

            if (parameters != null)
            {
                foreach (var kvp in parameters)
                {
                    var name = kvp.Key.StartsWith("@") ? kvp.Key : "@" + kvp.Key;
                    var p = cmd.CreateParameter();
                    p.ParameterName = name;
                    p.Value = kvp.Value ?? DBNull.Value;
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

    [McpServerTool(Name = "db_schema"), Description("Returns SQLite schema (tables and columns) as JSON")]
    public static string DbSchema()
    {
        try
        {
            var csb = new SqliteConnectionStringBuilder { DataSource = _dbPath };
            using var conn = new SqliteConnection(csb.ToString());
            conn.Open();
            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream))
            {
                writer.WriteStartObject();
                writer.WriteString("path", _dbPath);
                writer.WriteStartArray("tables");
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%' ORDER BY name";
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    var tbl = r.GetString(0);
                    writer.WriteStartObject();
                    writer.WriteString("table", tbl);
                    writer.WriteStartArray("columns");
                    using var cmd2 = conn.CreateCommand();
                    cmd2.CommandText = $"PRAGMA table_info('{tbl.Replace("'","''")}')";
                    using var r2 = cmd2.ExecuteReader();
                    while (r2.Read())
                    {
                        writer.WriteStartObject();
                        writer.WriteNumber("cid", r2.GetInt32(0));
                        writer.WriteString("name", r2.GetString(1));
                        if (!r2.IsDBNull(2)) writer.WriteString("type", r2.GetString(2)); else writer.WriteNull("type");
                        writer.WriteBoolean("notnull", r2.GetInt32(3) == 1);
                        if (!r2.IsDBNull(4)) JsonSerializer.Serialize(writer, r2.GetValue(4)); else writer.WriteNull("dflt_value");
                        writer.WriteBoolean("pk", r2.GetInt32(5) == 1);
                        writer.WriteEndObject();
                    }
                    writer.WriteEndArray();
                    writer.WriteEndObject();
                }
                writer.WriteEndArray();
                writer.WriteEndObject();
            }
            return System.Text.Encoding.UTF8.GetString(stream.ToArray());
        }
        catch (Exception ex)
        {
            return $"db_schema error: {ex.Message}";
        }
    }

    [McpServerTool(Name = "db_find_track_artist"), Description("Finds tracks by title and returns track, album and artist from Chinook schema")]
    public static string DbFindTrackArtist(
        [Description("Track title to search (substring match)")] string title,
        [Description("Max rows (default 10, max 50)")] int limit = 10)
    {
        if (string.IsNullOrWhiteSpace(title)) return "Parameter 'title' is required";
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
            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream))
            {
                writer.WriteStartObject();
                writer.WriteString("path", _dbPath);
                writer.WriteStartArray("rows");
                while (r.Read())
                {
                    writer.WriteStartObject();
                    writer.WriteNumber("TrackId", r.GetInt32(0));
                    writer.WriteString("Track", r.GetString(1));
                    if (!r.IsDBNull(2)) writer.WriteString("Album", r.GetString(2)); else writer.WriteNull("Album");
                    writer.WriteString("Artist", r.GetString(3));
                    writer.WriteEndObject();
                }
                writer.WriteEndArray();
                writer.WriteEndObject();
            }
            return System.Text.Encoding.UTF8.GetString(stream.ToArray());
        }
        catch (Exception ex)
        {
            return $"db_find_track_artist error: {ex.Message}";
        }
    }

    [McpServerTool(Name = "db_list_tracks_by_artist"), Description("Lists tracks for a given artist (joins tracks→albums→artists) in Chinook schema")]
    public static string DbListTracksByArtist(
        [Description("Artist name (substring match)")] string artist,
        [Description("Max rows (default 200, max 1000)")] int limit = 200)
    {
        if (string.IsNullOrWhiteSpace(artist)) return "Parameter 'artist' is required";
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
            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream))
            {
                writer.WriteStartObject();
                writer.WriteString("path", _dbPath);
                writer.WriteStartArray("rows");
                while (r.Read())
                {
                    writer.WriteStartObject();
                    writer.WriteString("Artist", r.GetString(0));
                    if (!r.IsDBNull(1)) writer.WriteString("Album", r.GetString(1)); else writer.WriteNull("Album");
                    writer.WriteString("Track", r.GetString(2));
                    writer.WriteEndObject();
                }
                writer.WriteEndArray();
                writer.WriteEndObject();
            }
            return System.Text.Encoding.UTF8.GetString(stream.ToArray());
        }
        catch (Exception ex)
        {
            return $"db_list_tracks_by_artist error: {ex.Message}";
        }
    }
}
