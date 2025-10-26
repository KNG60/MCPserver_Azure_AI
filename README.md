# Prosty serwer MCP w C# + Klient LLM

Ten repozytorium zawiera:
- prosty serwer Model Context Protocol (MCP) w języku C# (projekt `McpServer`),
- klienta w C#, który wykorzystuje Azure OpenAI (Chat Completions) do wywoływania narzędzi MCP przez LLM (projekt `McpClient`).

## Wymagania

- .NET 8.0 SDK lub nowszy

## Budowa projektu

```bash
dotnet build
```

Tryb czatu (interaktywny, jedna sesja MCP na wiele pytań):

```bash
dotnet run --project McpClient/McpClient.csproj -- --chat
# alias: -i
```

W trybie czatu dostępne są komendy:
- `/reset` — czyści historię rozmowy (pozostawia tylko wiadomość systemową),
- `/exit` lub `/quit` — kończy działanie klienta.

## Wysyłanie promptu (nie interaktywny)

Prompt — sprawdź URL
```bash
dotnet run --project McpClient/McpClient.csproj -- "Sprawdź, czy wp.pl jest dostępne."
```

Przykładowy wynik:

```
Strona wp.pl jest dostępna (status 200 OK, czas odpowiedzi 210 ms).
```

Prompt — podaj czas
```bash
dotnet run --project McpClient/McpClient.csproj -- "podaj czas, a potem powiedz wynik po polsku."
```

Przykładowy wynik:

```
Aktualny czas serwera to 19:19:36.
```

Prompt — pogoda (online, Open‑Meteo)
```bash
dotnet run --project McpClient/McpClient.csproj -- "Podaj pogodę dla Warszawy w stopniach Celsjusza."
```

Przykładowy wynik:

```
Aktualna temperatura w Warszawie wynosi 7,2°C.
```

## Funkcjonalności

Serwer implementuje następujące narzędzia (tools):

1. **get_time** - Zwraca bieżący czas serwera
   - Parametry: brak
   - Przykład: `{}`

2. **check_url** - Sprawdza dostępność strony/URL
   - Parametry: `url` (string, wymagane), `method` (string: `HEAD`/`GET`, opcjonalnie), `timeoutMs` (integer 100–10000, opcjonalnie)
   - Przykład: `{"url":"https://example.com","method":"HEAD","timeoutMs":3000}`

3. **check_weather** - Informacja o pogodzie dla miasta
   - Działa online (Open‑Meteo: geocoding + current temperature), z fallbackiem offline gdy API jest niedostępne.
   - Parametry: `city` (string), `units` (string, opcjonalnie: `metric`/`imperial`)
   - Przykład: `{"city": "Warszawa", "units": "metric"}`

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

```json
{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"get_time","arguments":{}}}
```

```json
{"jsonrpc":"2.0","id":6,"method":"tools/call","params":{"name":"check_weather","arguments":{"city":"Warszawa","units":"metric"}}}
```

```json
{"jsonrpc":"2.0","id":5,"method":"tools/call","params":{"name":"check_url","arguments":{"url":"https://example.com","method":"HEAD","timeoutMs":3000}}}
```

## Struktura projektu

- `McpServer/Program.cs` - Główna logika serwera MCP
- `McpServer/McpServer.csproj` - Plik projektu .NET serwera MCP
- `McpClient/Program.cs` - Klient LLM (Azure OpenAI) integrujący narzędzia MCP
- `McpClient/McpClient.csproj` - Plik projektu .NET klienta
- `README.md` - Dokumentacja

## Implementacja

Serwer implementuje podstawowe metody protokołu MCP:
- `initialize` - Inicjalizacja serwera
- `tools/list` - Lista dostępnych narzędzi
- `tools/call` - Wywołanie narzędzia
- `resources/list` - Lista zasobów (pusta)
- `prompts/list` - Lista promptów (pusta)

Komunikaty są logowane do stderr, aby nie zakłócać komunikacji JSON-RPC przez stdout.

## Klient MCP (C# + Azure OpenAI)

Klient `McpClient` uruchamia lokalnie serwer MCP (projekt `McpServer`) przez `dotnet run`, pobiera listę narzędzi MCP, mapuje je na funkcje dla Chat Completions (tools/function calling), a następnie pozwala LLM automatycznie wzywać narzędzia. Wyniki z narzędzi zwracane są z powrotem do modelu, aż do uzyskania finalnej odpowiedzi.

### Konfiguracja środowiska

```bash
export AZURE_OPENAI_API_KEY="<twój_klucz>"
export AZURE_OPENAI_ENDPOINT="https://<twoja_nazwa>.openai.azure.com"
export AZURE_OPENAI_CHAT_DEPLOYMENT="<nazwa_deploymentu_modelu>"
```

