"""Nosedive: the Windows trust check for the Codex CLI (owner + ACL via pywin32).

pywin32 is faked here so the rules run on every OS; the real calls are the same
names and shapes (GetNamedSecurityInfo, GetAce, ConvertSidToStringSid)."""

from __future__ import annotations

import sys
import types
from pathlib import Path

import pytest

from freefall.providers import chatgpt

ME = "S-1-5-21-1-2-3-1001"
OTHER = "S-1-5-21-1-2-3-1002"
USERS = "S-1-5-32-545"
EVERYONE = "S-1-1-0"
SYSTEM = "S-1-5-18"
ADMINS = "S-1-5-32-544"
READ_EXECUTE = 0x001200A9
FULL = 0x001F01FF
ALLOWED, DENIED = 0, 1


class _Dacl:
    def __init__(self, aces):
        self._aces = aces

    def GetAceCount(self):  # noqa: N802 (pywin32 names)
        return len(self._aces)

    def GetAce(self, i):  # noqa: N802
        kind, mask, sid = self._aces[i]
        return ((kind, 0), mask, sid)


class _Sd:
    def __init__(self, owner, aces):
        self._owner, self._dacl = owner, None if aces is None else _Dacl(aces)

    def GetSecurityDescriptorOwner(self):  # noqa: N802
        return self._owner

    def GetSecurityDescriptorDacl(self):  # noqa: N802
        return self._dacl


@pytest.fixture
def fake_win(monkeypatch):
    acls: dict[str, _Sd] = {}
    sec = types.ModuleType("win32security")
    sec.SE_FILE_OBJECT = 1
    sec.OWNER_SECURITY_INFORMATION = 1
    sec.DACL_SECURITY_INFORMATION = 4
    sec.TOKEN_QUERY = 8
    sec.TokenUser = 1
    sec.GetNamedSecurityInfo = lambda path, *_: acls[path]
    sec.OpenProcessToken = lambda *_: object()
    sec.GetTokenInformation = lambda *_: (ME, 0)
    sec.ConvertSidToStringSid = lambda sid: sid
    api = types.ModuleType("win32api")
    api.GetCurrentProcess = lambda: object()
    con = types.ModuleType("ntsecuritycon")
    con.ACCESS_ALLOWED_ACE_TYPE = ALLOWED
    con.ACCESS_DENIED_ACE_TYPE = DENIED
    for name, mod in {"win32security": sec, "win32api": api, "ntsecuritycon": con}.items():
        monkeypatch.setitem(sys.modules, name, mod)
    monkeypatch.setattr(chatgpt, "_IS_WINDOWS", True)
    return acls


def _safe(acls, owner, aces, path="C:\\x"):
    acls[path] = _Sd(owner, aces)
    return chatgpt._win_safe_owner(Path(path))


def test_npm_install_owned_by_me_is_trusted(fake_win):
    aces = [(ALLOWED, FULL, ME), (ALLOWED, FULL, SYSTEM), (ALLOWED, FULL, ADMINS), (ALLOWED, READ_EXECUTE, USERS)]
    assert _safe(fake_win, ME, aces)


def test_program_files_owned_by_trustedinstaller_is_trusted(fake_win):
    ti = next(s for s in chatgpt._WIN_TRUSTED_OWNERS if s.startswith("S-1-5-80"))
    assert _safe(fake_win, ti, [(ALLOWED, FULL, ti), (ALLOWED, READ_EXECUTE, USERS)])


@pytest.mark.parametrize("writer", [USERS, EVERYONE, OTHER])
def test_anyone_else_who_can_write_makes_it_untrusted(fake_win, writer):
    assert not _safe(fake_win, ME, [(ALLOWED, FULL, ME), (ALLOWED, 0x00000002, writer)])


def test_owned_by_another_user_is_untrusted(fake_win):
    assert not _safe(fake_win, OTHER, [(ALLOWED, FULL, OTHER)])


def test_null_dacl_and_unknown_aces_are_untrusted(fake_win):
    assert not _safe(fake_win, ME, None)
    assert not _safe(fake_win, ME, [(ALLOWED, FULL, ME), (9, READ_EXECUTE, USERS)])


def test_deny_aces_are_fine(fake_win):
    assert _safe(fake_win, ME, [(DENIED, FULL, EVERYONE), (ALLOWED, FULL, ME)])


def test_unreadable_acl_is_untrusted(fake_win):
    assert not chatgpt._win_safe_owner(Path("C:\\missing"))  # KeyError in the fake → not trusted


def test_ownership_issue_clears_when_pywin32_can_check(fake_win, monkeypatch):
    monkeypatch.delattr(chatgpt.os, "getuid", raising=False)
    assert chatgpt.ownership_issue() is None


def test_npm_native_exe_is_found_inside_the_package(tmp_path):
    exe = tmp_path / "npm/node_modules/@openai/codex/vendor/x86_64-pc-windows-msvc/codex/codex.exe"
    exe.parent.mkdir(parents=True)
    exe.write_bytes(b"MZ")
    assert chatgpt._win_codex_exes(str(tmp_path / "npm")) == [str(exe)]


def test_child_env_keeps_windows_variables_and_drops_keys(fake_win, monkeypatch):
    monkeypatch.setattr(chatgpt, "_safe_owner", lambda p: True)
    env = {
        "UserProfile": "C:\\Users\\a",
        "APPDATA": "C:\\Users\\a\\AppData\\Roaming",
        "SystemRoot": "C:\\Windows",
        "OPENAI_API_KEY": "sk-secret",
        "ANTHROPIC_API_KEY": "x",
        "PATH": "C:\\evil",
    }
    out = chatgpt.child_env("C:\\npm\\codex.exe", env=env, home=Path("C:\\Users\\a"))
    assert out["UserProfile"] == "C:\\Users\\a" and out["SystemRoot"] == "C:\\Windows"
    assert "OPENAI_API_KEY" not in out and "ANTHROPIC_API_KEY" not in out
    assert "C:\\evil" not in out["PATH"]
