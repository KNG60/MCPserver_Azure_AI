# Prosty serwer MCP w C#

Ten projekt implementuje prosty serwer Model Context Protocol (MCP) w języku C#.

## Wymagania

- .NET 8.0 SDK lub nowszy

## Budowanie projektu

```bash
dotnet build
```

## Uruchamianie serwera

```bash
dotnet run
```

## Funkcjonalności

Serwer implementuje następujące narzędzia (tools):

1. **echo** - Zwraca otrzymaną wiadomość
   - Parametry: `message` (string)
   - Przykład: `{"message": "Hello, World!"}`

2. **get_time** - Zwraca bieżący czas serwera
   - Parametry: brak
   - Przykład: `{}`

3. **add** - Dodaje dwie liczby
   - Parametry: `a` (number), `b` (number)
   - Przykład: `{"a": 5, "b": 3}`

## Protokół komunikacji

Serwer komunikuje się przez stdin/stdout używając JSON-RPC 2.0.

### Przykładowe żądania

**Inicjalizacja:**
```json
{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2024-11-05","clientInfo":{"name":"test-client","version":"1.0.0"}}}
```

**Lista narzędzi:**
```json
{"jsonrpc":"2.0","id":2,"method":"tools/list"}
```

**Wywołanie narzędzia:**
```json
{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"echo","arguments":{"message":"Hello!"}}}
```

```json
{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"get_time","arguments":{}}}
```

```json
{"jsonrpc":"2.0","id":5,"method":"tools/call","params":{"name":"add","arguments":{"a":10,"b":20}}}
```

## Struktura projektu

- `Program.cs` - Główna logika serwera MCP
- `McpServer.csproj` - Plik projektu .NET
- `README.md` - Dokumentacja

## Implementacja

Serwer implementuje podstawowe metody protokołu MCP:
- `initialize` - Inicjalizacja serwera
- `tools/list` - Lista dostępnych narzędzi
- `tools/call` - Wywołanie narzędzia
- `resources/list` - Lista zasobów (pusta)
- `prompts/list` - Lista promptów (pusta)

Komunikaty są logowane do stderr, aby nie zakłócać komunikacji JSON-RPC przez stdout.
