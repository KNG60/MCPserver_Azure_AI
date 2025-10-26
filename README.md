# Prosty serwer MCP w C# + Klient LLM

Ten repozytorium zawiera:
- prosty serwer Model Context Protocol (MCP) w języku C# (projekt `McpServer`),
- klienta w C#, który wykorzystuje Azure OpenAI (Chat Completions) do wywoływania narzędzi MCP przez LLM (projekt `McpClient`).

## Wymagania

- .NET 8.0 SDK lub nowszy

## Szybki start

```bash
dotnet build
dotnet run --project McpClient/McpClient.csproj -- "Sprawdź, czy https://example.com jest dostępne (użyj narzędzia check_url)."
```

## Wysyłanie promptu

Prompt — sprawdź URL (check_url)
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

Ustaw zmienne środowiskowe (np. przez plik `.env` lub w środowisku powłoki):

```bash
export AZURE_OPENAI_API_KEY="<twój_klucz>"
export AZURE_OPENAI_ENDPOINT="https://<twoja_nazwa>.openai.azure.com"
export AZURE_OPENAI_CHAT_DEPLOYMENT="<nazwa_deploymentu_modelu>" # np. gpt-4o-mini
# Opcjonalnie, jeśli projekt serwera nie jest w katalogu głównym repo:
# export MCP_SERVER_PROJECT="/pełna/ścieżka/do/McpServer.csproj"
```

Obsługiwane są także aliasy: `AZURE_OPENAI_KEY`, `AZURE_OPENAI_ENDPOINT_BASE`, `AZURE_OPENAI_RESOURCE_ENDPOINT`, `AZURE_OPENAI_API_VERSION` (domyślnie `2024-08-01-preview`).

Możesz też użyć pliku `.env` w katalogu repo (klient sam go wczyta):

```properties
AZURE_OPENAI_ENDPOINT=https://<twoja_nazwa>.openai.azure.com
AZURE_OPENAI_API_KEY=***
AZURE_OPENAI_CHAT_DEPLOYMENT=gpt-4o-mini
AZURE_OPENAI_API_VERSION=2024-08-01-preview
```

Wartości w `.env` nie są commitowane (patrz `.gitignore`).

### Budowanie i uruchomienie klienta

```bash
dotnet build
dotnet run --project McpClient/McpClient.csproj -- "Dodaj 2 i 3 używając narzędzia add, a potem powiedz wynik po polsku."
```

Przykładowy przepływ:
1. Klient prosi model o rozwiązanie zadania i przekazuje specyfikacje narzędzi (pobraną z MCP).
2. Model może poprosić o wywołanie narzędzia (tool_calls).
3. Klient wywołuje odpowiednie narzędzie przez MCP (`tools/call`) i dołącza wynik jako wiadomość `tool`.
4. Model finalizuje odpowiedź tekstową dla użytkownika.

> Uwaga: W ramach tej migracji stary plik `azure_ai.py` został zastąpiony rozwiązaniem w .NET (projekt `McpClient`).

## Troubleshooting

- `dotnet: command not found` lub `otnet: command not found`:
   - Użyj PowerShell/cmd (Start → "Developer PowerShell for VS"), albo dodaj .NET SDK do PATH w Bash.
- Błąd Azure OpenAI (HTTP 4xx/5xx):
   - Sprawdź poprawność klucza, deploymentu i regionu. `AZURE_OPENAI_ENDPOINT` powinien być bazowym adresem hosta: `https://<twoja_nazwa>.openai.azure.com` (bez ścieżki `/openai/deployments/...`).
- MCP server nie startuje:
   - Zweryfikuj ścieżkę `McpServer/McpServer.csproj` lub ustaw `MCP_SERVER_PROJECT` na pełną ścieżkę do projektu serwera.
