import os
import sys
from urllib.parse import urlparse

from dotenv import load_dotenv
from openai import AzureOpenAI


def _to_base_endpoint(url: str) -> str:
    """Return base endpoint (scheme://host/) from a possibly full path URL."""
    parsed = urlparse(url)
    if not parsed.scheme or not parsed.netloc:
        # Fallback: return as-is; SDK will error with a clear message
        return url
    return f"{parsed.scheme}://{parsed.netloc}"


def main() -> int:
    # Ensure .env values are loaded and override any existing environment
    load_dotenv(override=True)

    api_key = (
        os.getenv("AZURE_OPENAI_API_KEY")
        or os.getenv("AZURE_OPENAI_KEY")
        or os.getenv("OPENAI_API_KEY")
    )
    endpoint_raw = (
        os.getenv("AZURE_OPENAI_ENDPOINT")
        or os.getenv("AZURE_OPENAI_ENDPOINT_BASE")
        or os.getenv("AZURE_OPENAI_RESOURCE_ENDPOINT")
    )
    api_version = os.getenv("AZURE_OPENAI_API_VERSION", "2024-08-01-preview")
    deployment = os.getenv("AZURE_OPENAI_CHAT_DEPLOYMENT")

    missing = []
    if not api_key:
        missing.append("AZURE_OPENAI_API_KEY")
    if not endpoint_raw:
        missing.append("AZURE_OPENAI_ENDPOINT")
    if not deployment:
        missing.append("AZURE_OPENAI_CHAT_DEPLOYMENT")

    if missing:
        print(
            "Missing required environment variables: " + ", ".join(missing),
            file=sys.stderr,
        )
        print("Ensure they are set in your .env file.", file=sys.stderr)
        return 1

    endpoint = _to_base_endpoint(endpoint_raw)

    client = AzureOpenAI(
        api_version=api_version,
        azure_endpoint=endpoint,
        api_key=api_key,
    )

    # Minimal sanity request
    user_prompt = "Say pupa from Azure OpenAI in one short sentence."
    resp = client.chat.completions.create(
        model=deployment,
        messages=[{"role": "user", "content": user_prompt}],
        temperature=0.2,
    )

    message = resp.choices[0].message.content if resp.choices else "<no content>"
    print(message)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
