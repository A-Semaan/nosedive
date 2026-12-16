"""Nosedive: chatgpt-account: (official "Sign in with ChatGPT") against a fake api.openai.com."""

from __future__ import annotations

import asyncio
import json
import os
import time

import httpx
import pytest

from freefall.providers import chatgpt_account as ca
from freefall.providers import get_provider
from freefall.providers.base import Message, ProviderError

CID = "oaiapp_test"


class MemStore(ca.TokenStore):
    def __init__(self, tokens):
        self.tokens, self.saved = tokens, []

    def load(self):
        return self.tokens

    def save(self, tokens):
        self.tokens = tokens
        self.saved.append(tokens)


def sse(*events):
    return "".join(f"data: {json.dumps(e)}\n\n" for e in events)


def run(provider, messages):
    async def go():
        return [d async for d in provider.stream(messages)]

    return asyncio.run(go())


def client_for(handler):
    return lambda: httpx.AsyncClient(transport=httpx.MockTransport(handler))


def test_streams_from_the_public_responses_api_within_the_documented_limits():
    seen = {}

    def handler(request):
        seen["url"] = str(request.url)
        seen["headers"] = request.headers
        seen["body"] = json.loads(request.content)
        return httpx.Response(
            200,
            text=sse(
                {"type": "response.output_text.delta", "delta": "click 1 2"},
                {"type": "response.completed", "response": {"usage": {"input_tokens": 5, "output_tokens": 3}}},
            ),
        )

    store = MemStore(ca.Tokens("at", "r1", time.time() + 3600, CID))
    p = ca.ChatGptAccount("gpt-5.5", store=store, http=client_for(handler))
    out = run(p, [Message("system", "PLAN"), Message("user", "task")])
    assert out == ["click 1 2"]
    assert seen["url"] == "https://api.openai.com/v1/responses"
    assert seen["headers"]["authorization"] == "Bearer at"
    assert "chatgpt-account-id" not in seen["headers"]
    body = seen["body"]
    assert body["instructions"] == "PLAN" and body["store"] is False and body["stream"] is True
    assert all(m.get("role") != "system" for m in body["input"])
    for omitted in ("max_output_tokens", "temperature", "top_p", "metadata", "user", "truncation"):
        assert omitted not in body
    assert store.saved == []  # not expired: no refresh


def test_refreshes_with_the_issued_client_id_and_saves_the_rotated_token():
    calls = []

    def handler(request):
        calls.append(str(request.url))
        if request.url.host == "auth.openai.com":
            form = dict(x.split("=") for x in request.content.decode().split("&"))
            assert form["grant_type"] == "refresh_token" and form["refresh_token"] == "old"
            assert form["client_id"] == CID and "scope" not in form
            assert httpx.QueryParams(request.content.decode())["resource"] == ca.RESOURCE
            return httpx.Response(200, json={"access_token": "at2", "refresh_token": "new", "expires_in": 3600})
        return httpx.Response(200, text=sse({"type": "response.completed", "response": {}}))

    store = MemStore(ca.Tokens("", "old", 0, CID))
    run(ca.ChatGptAccount("m", store=store, http=client_for(handler)), [Message("user", "x")])
    assert calls[0] == ca.TOKEN_URL
    assert store.saved and store.saved[-1].refresh == "new" and store.saved[-1].client_id == CID


def test_no_model_picks_the_first_listed_one():
    def handler(request):
        if request.url.path == "/v1/models":
            models = [{"slug": "hidden", "visibility": "hide"}, {"slug": "gpt-x", "visibility": "list"}]
            return httpx.Response(200, json={"models": models})
        assert json.loads(request.content)["model"] == "gpt-x"
        return httpx.Response(200, text=sse({"type": "response.completed", "response": {}}))

    p = ca.ChatGptAccount("", store=MemStore(ca.Tokens("at", "r", time.time() + 999, CID)), http=client_for(handler))
    run(p, [Message("user", "x")])
    assert p.name == "chatgpt-account:gpt-x"


def test_plan_usage_limit_is_explained():
    def handler(request):
        event = {
            "type": "response.failed",
            "response": {"error": {"code": "subscription_sharing_usage_limit_exceeded", "message": "limit"}},
        }
        return httpx.Response(200, text=sse(event))

    p = ca.ChatGptAccount("m", store=MemStore(ca.Tokens("at", "r", time.time() + 999, CID)), http=client_for(handler))
    with pytest.raises(ProviderError, match="usage limit"):
        run(p, [Message("user", "x")])


def test_a_registration_placeholder_is_never_accepted_as_a_saved_client():
    with pytest.raises(ProviderError, match="incomplete"):
        ca.Tokens.from_json(json.dumps({"refresh": "r", "client_id": "dynamic_agent_client"}))


@pytest.mark.parametrize("status", [400, 401])
def test_revoked_refresh_asks_to_sign_in_again(status):
    store = MemStore(ca.Tokens("", "old", 0, CID))
    p = ca.ChatGptAccount(
        "m", store=store, http=client_for(lambda r: httpx.Response(status, json={"error": "invalid_grant"}))
    )
    with pytest.raises(ProviderError, match="Add ChatGPT account"):
        run(p, [Message("user", "x")])


def test_not_signed_in():
    p = ca.ChatGptAccount("m", store=MemStore(None), http=client_for(lambda r: httpx.Response(500)))
    with pytest.raises(ProviderError, match="not signed in"):
        run(p, [Message("user", "x")])


def test_errors_never_contain_tokens():
    token = "secret-access-token"

    def handler(request):
        return httpx.Response(429, json={"error": {"message": "usage limit", "token": token}})

    p = ca.ChatGptAccount("m", store=MemStore(ca.Tokens(token, "r", time.time() + 999, CID)), http=client_for(handler))
    with pytest.raises(ProviderError) as e:
        run(p, [Message("user", "x")])
    assert "429" in str(e.value) and token not in str(e.value)


def test_file_store_round_trip_and_must_be_private(tmp_path, monkeypatch):
    path = tmp_path / "chatgpt.json"
    store = ca.FileTokenStore(path)
    store.save(ca.Tokens("a", "r", 1.0, CID))
    assert store.load() == ca.Tokens("", "r", 0.0, CID)  # the access token is never saved
    assert "a" not in json.loads(path.read_text()).values()
    if hasattr(os, "getuid"):
        path.chmod(0o644)
        with pytest.raises(ProviderError, match="chmod 600"):
            store.load()


def test_registry_accepts_the_vendor_with_or_without_a_model(monkeypatch):
    assert get_provider("chatgpt-account:").model == ""
    assert get_provider("chatgpt-account:gpt-5.4").name == "chatgpt-account:gpt-5.4"


def test_vscode_extension_codex_is_a_candidate_on_windows(tmp_path, monkeypatch):
    from freefall.providers import chatgpt

    exe_dir = tmp_path / ".vscode/extensions/openai.chatgpt-26.1212.42035-win32-x64/bin/windows-x86_64"
    exe_dir.mkdir(parents=True)
    monkeypatch.setattr(chatgpt, "_IS_WINDOWS", True)
    assert str(exe_dir) in chatgpt._win_candidate_dirs(tmp_path)
