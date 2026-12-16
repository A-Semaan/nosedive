"""Nosedive: your ChatGPT plan, signed in directly (no Codex CLI).

`chatgpt-account:<model>` uses OpenAI's "Sign in with ChatGPT" for open-source,
locally hosted apps (preview):
https://developers.openai.com/siwc/token-sharing-open-source
The Nosedive Windows app runs the sign-in ("Add ChatGPT account": PKCE on
auth.openai.com, a client id issued to this install, plan-usage scopes) and
keeps the refresh token and issued client id in Windows Credential Manager
under `Nosedive/chatgpt-account`. This provider trades the refresh token for a
one-hour access token, saves the rotated refresh token at once, and calls the
public Responses API (https://api.openai.com/v1/responses) under the documented
limits: store false, stream true, instructions instead of system items, and
none of the omitted fields (max_output_tokens, temperature, ...). Tokens never
reach logs, errors or the client.

Elsewhere, or for tests, FREEFALL_CHATGPT_ACCOUNT_FILE names a JSON file with
the same fields (it must be private to this user).
"""

from __future__ import annotations

import json
import os
import stat
import sys
import time
from dataclasses import asdict, dataclass
from pathlib import Path

import httpx

from ._http import _safe_error_text
from .base import Message, ProviderError, StreamTiming
from .openai_responses import _event_reason, inputs

TOKEN_URL = "https://auth.openai.com/api/accounts/oauth/token"
RESOURCE = "https://api.openai.com/v1"
BASE_URL = "https://api.openai.com/v1"
CREDENTIAL_TARGET = "Nosedive/chatgpt-account"
REFRESH_MARGIN_S = 120
SIGN_IN_HINT = "Sign in to ChatGPT in Nosedive: Settings → Add ChatGPT account."


@dataclass
class Tokens:
    access: str
    refresh: str
    expires: float  # Unix seconds
    client_id: str  # issued to this install at sign-in (oaiapp_...), never dynamic_agent_client

    @staticmethod
    def from_json(text: str) -> Tokens:
        try:
            d = json.loads(text)
            t = Tokens(str(d.get("access") or ""), str(d["refresh"]), float(d.get("expires") or 0), str(d["client_id"]))
        except (ValueError, KeyError, TypeError):
            raise ProviderError("the saved ChatGPT sign-in is unreadable. " + SIGN_IN_HINT) from None
        if not t.refresh or not t.client_id or t.client_id == "dynamic_agent_client":
            raise ProviderError("the saved ChatGPT sign-in is incomplete. " + SIGN_IN_HINT)
        return t

    def to_json(self) -> str:
        """What is saved: the refresh token and issued client id only. Credential Manager
        blobs hold at most 2560 bytes and a JWT access token does not fit; the access
        token lives in memory and is fetched again with the refresh token."""
        return json.dumps({"refresh": self.refresh, "client_id": self.client_id})


class TokenStore:
    def load(self) -> Tokens | None:
        raise NotImplementedError

    def save(self, tokens: Tokens) -> None:
        raise NotImplementedError


class FileTokenStore(TokenStore):
    def __init__(self, path: Path):
        self.path = path

    def load(self) -> Tokens | None:
        try:
            st = self.path.stat()
        except FileNotFoundError:
            return None
        if hasattr(os, "getuid") and (st.st_uid != os.getuid() or st.st_mode & (stat.S_IRWXG | stat.S_IRWXO)):
            raise ProviderError(f"{self.path} must be readable by you only (chmod 600)")
        return Tokens.from_json(self.path.read_text(encoding="utf-8"))

    def save(self, tokens: Tokens) -> None:
        tmp = self.path.with_suffix(".tmp")
        fd = os.open(tmp, os.O_WRONLY | os.O_CREAT | os.O_TRUNC, 0o600)
        with os.fdopen(fd, "w", encoding="utf-8") as f:
            f.write(tokens.to_json())
        os.replace(tmp, self.path)


class WindowsCredentialStore(TokenStore):
    """A generic credential, the same one the Windows app writes (UTF-16 blob)."""

    def load(self) -> Tokens | None:
        import pywintypes
        import win32cred

        try:
            cred = win32cred.CredRead(CREDENTIAL_TARGET, win32cred.CRED_TYPE_GENERIC)
        except pywintypes.error:
            return None
        blob = cred["CredentialBlob"]
        text = blob.decode("utf-16-le") if isinstance(blob, bytes) else str(blob)
        return Tokens.from_json(text)

    def save(self, tokens: Tokens) -> None:
        import win32cred

        win32cred.CredWrite(
            {
                "Type": win32cred.CRED_TYPE_GENERIC,
                "TargetName": CREDENTIAL_TARGET,
                "UserName": "Nosedive",
                "CredentialBlob": tokens.to_json(),
                "Persist": win32cred.CRED_PERSIST_LOCAL_MACHINE,
            },
            0,
        )


def default_store() -> TokenStore:
    path = os.environ.get("FREEFALL_CHATGPT_ACCOUNT_FILE", "").strip()
    if path:
        return FileTokenStore(Path(path).expanduser())
    if sys.platform == "win32":
        return WindowsCredentialStore()
    raise ProviderError(
        "chatgpt-account: is signed in from the Nosedive Windows app; elsewhere set FREEFALL_CHATGPT_ACCOUNT_FILE"
    )


async def refresh(tokens: Tokens, client: httpx.AsyncClient) -> Tokens:
    response = await client.post(
        TOKEN_URL,
        data={
            "grant_type": "refresh_token",
            "client_id": tokens.client_id,
            "refresh_token": tokens.refresh,
            "resource": RESOURCE,
        },
    )
    if response.status_code in (400, 401):
        raise ProviderError("the ChatGPT sign-in expired or was revoked. " + SIGN_IN_HINT)
    if not response.is_success:
        raise ProviderError(f"ChatGPT sign-in refresh failed (HTTP {response.status_code})")
    try:
        d = response.json()
        access, new_refresh, expires_in = (
            d["access_token"],
            d.get("refresh_token") or tokens.refresh,
            float(d.get("expires_in") or 3600),
        )
    except (ValueError, KeyError, TypeError):
        raise ProviderError("ChatGPT sign-in refresh returned an unexpected reply") from None
    return Tokens(access, new_refresh, time.time() + expires_in, tokens.client_id)


USAGE_ERRORS = {
    "subscription_sharing_usage_limit_exceeded": "your ChatGPT plan's usage limit is reached; try later or pick another model",
    "subscription_sharing_usage_unavailable": "your ChatGPT plan can't be used for this right now",
}


class ChatGptAccount:
    supports_images = True
    supports_audio_in = False

    def __init__(self, model: str = "", *, store: TokenStore | None = None, base_url: str = BASE_URL, http=None):
        self.model = model  # empty: the first model the plan lists (GET /v1/models)
        self.name = f"chatgpt-account:{model}"
        self._store = store
        self.base_url = base_url.rstrip("/")
        self._http = http or (lambda: httpx.AsyncClient(timeout=60))
        self._cached: Tokens | None = None

    async def _tokens(self, client: httpx.AsyncClient) -> Tokens:
        store = self._store or default_store()
        tokens = self._cached or store.load()
        if tokens is None:
            raise ProviderError("not signed in to ChatGPT. " + SIGN_IN_HINT)
        if tokens.expires - time.time() < REFRESH_MARGIN_S:
            tokens = await refresh(tokens, client)  # rotates the refresh token: save it at once
            store.save(tokens)
        self._cached = tokens
        return tokens

    async def _pick_model(self, client: httpx.AsyncClient, token: str) -> str:
        response = await client.get(f"{self.base_url}/models", headers={"Authorization": f"Bearer {token}"})
        try:
            models = response.json().get("models") or []
            listed = [m["slug"] for m in models if m.get("visibility") == "list" and m.get("slug")]
        except (ValueError, AttributeError, TypeError, KeyError):
            listed = []
        if not response.is_success or not listed:
            raise ProviderError("couldn't list your ChatGPT plan's models; name one as chatgpt-account:<model>")
        return listed[0]

    async def stream(self, messages: list[Message], *, images=(), tools=(), max_tokens=800):
        self.timing = StreamTiming()
        system = "\n\n".join(m.content for m in messages if m.role == "system")
        rest = [m for m in messages if m.role != "system"]  # system-role items are rejected
        async with self._http() as client:
            tokens = await self._tokens(client)
            if not self.model:
                self.model = await self._pick_model(client, tokens.access)
                self.name = f"chatgpt-account:{self.model}"
            body = {
                "model": self.model,
                "instructions": system or "You are a helpful assistant.",
                "input": inputs(rest, images),
                "stream": True,
                "store": False,
            }
            if tools:
                body["tools"] = [{"type": "function", **asdict(t)} for t in tools]
            headers = {"Authorization": f"Bearer {tokens.access}", "accept": "text/event-stream"}
            async with client.stream("POST", f"{self.base_url}/responses", headers=headers, json=body) as response:
                self.timing.mark_headers()
                if response.status_code == 401:
                    self._cached = None
                    raise ProviderError("OpenAI refused the ChatGPT sign-in (HTTP 401). " + SIGN_IN_HINT)
                if not response.is_success:
                    reason = _safe_error_text(await response.aread(), limit=200)
                    raise ProviderError(
                        f"HTTP {response.status_code} from api.openai.com" + (f": {reason}" if reason else "")
                    )
                async for line in response.aiter_lines():
                    if not line.startswith("data:"):
                        continue
                    data = line[5:].strip()
                    if data == "[DONE]":
                        self.timing.mark_done()
                        return
                    try:
                        event = json.loads(data)
                    except json.JSONDecodeError:
                        raise ProviderError("api.openai.com sent a reply that is not valid JSON") from None
                    kind = event.get("type") if isinstance(event, dict) else None
                    if kind == "response.output_text.delta":
                        self.timing.mark_token()
                        yield event["delta"]
                    elif kind == "response.completed":
                        self.timing.mark_done()
                        usage = (event.get("response") or {}).get("usage") or {}
                        self.timing.input_tokens = usage.get("input_tokens")
                        self.timing.output_tokens = usage.get("output_tokens")
                        return
                    elif kind in ("error", "response.failed", "response.incomplete", "response.refusal.done"):
                        reason = _event_reason(event)
                        for code, text in USAGE_ERRORS.items():
                            if code in reason:
                                raise ProviderError("ChatGPT: " + text)
                        raise ProviderError(f"ChatGPT: {kind}" + reason)
                raise ProviderError("ChatGPT stream ended prematurely")


def create(model, config):
    # No base-URL override: the plan's tokens go to api.openai.com and auth.openai.com only.
    return ChatGptAccount(model)
