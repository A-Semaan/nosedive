"""Nosedive: hands-free listening (input.audio.end with a wake phrase)."""

import asyncio
import time

import pytest

from freefall.audio.utterance import sounds_like_follow_up, strip_wake
from freefall.server import session as session_mod
from test_early_stt import voiced
from test_server import HEADER, client, send, until


@pytest.mark.parametrize(
    ("heard", "expected"),
    [
        ("Nosedive, open Notepad and type hello", "open Notepad and type hello"),
        ("nose dive open notepad", "open notepad"),
        ("Hey Nose-dive: search for jev", "search for jev"),
        ("Nosedives open notepad", "open notepad"),
        ("Nosedive.", ""),
        ("open notepad", None),
        ("the nosedive was scary", None),
        ("", None),
    ],
)
def test_wake_phrase_is_found_and_removed(heard, expected):
    assert strip_wake(heard, "Nosedive") == expected


@pytest.mark.parametrize(
    ("heard", "follow_up"),
    [
        ("now make it bold", True),
        ("and save it", True),
        ("undo that", True),
        ("maintenant enregistre", True),
        ("rends-le plus grand", True),
        ("then the title too", True),  # names what the last request named
        ("so I told him the meeting was moved to Thursday and he said fine", False),
        ("the weather tomorrow will be sunny", False),
        ("can you pass me the salt", False),
        ("it was a great game last night", False),
        ("no I told you already", False),
        ("this is the news at nine", False),
        ("go go go", False),
        ("make " + "it " * 25, False),
    ],
)
def test_follow_ups_are_judged_on_this_computer(heard, follow_up):
    assert sounds_like_follow_up(heard, previous="change the title of this document") is follow_up


@pytest.mark.parametrize(
    ("heard", "expected"),
    [
        ("So Nosedive, open Notepad", "open Notepad"),
        ("No, dive in", None),
        ("Noise dive open notepad", "open notepad"),
    ],
)
def test_wake_phrase_edge_cases(heard, expected):
    assert strip_wake(heard, "Nosedive") == expected


class FixedSTT:
    def __init__(self, texts):
        self.texts = list(texts)

    async def transcribe(self, pcm, rate):
        return self.texts.pop(0)


_SEQ = [1]


async def speak(ws, wake="Nosedive"):
    chunk = voiced(400)
    for i in range(0, len(chunk), 960):
        await ws.send(HEADER.pack(2, 0, _SEQ[0]) + chunk[i : i + 960])
        _SEQ[0] += 1
    await send(ws, "input.audio.end", wake=wake) if wake else await send(ws, "input.audio.end")


def test_only_addressed_speech_starts_a_task_and_ignored_speech_raises_no_error(monkeypatch):
    stt = FixedSTT(["what a nice day outside today honestly", "Nosedive, search for jev"])
    monkeypatch.setattr("freefall.server.session.make_stt", lambda *a, **kw: stt)
    started = []

    async def run():
        async with client() as (ws, s):
            real = s.start

            async def spy(text, *a, **kw):
                started.append(text)
                return await real(text, *a, **kw)

            s.start = spy
            await speak(ws)
            await asyncio.sleep(0.2)
            assert started == []
            await speak(ws)
            await until(ws, "task.updated", title="search for jev")

    asyncio.run(run())
    assert started == ["search for jev"]


def test_a_follow_up_within_a_minute_needs_no_name_but_not_after(monkeypatch):
    stt = FixedSTT(["now search for kev", "now search for lev"])  # "search" is a command verb
    monkeypatch.setattr("freefall.server.session.make_stt", lambda *a, **kw: stt)
    started = []

    async def run():
        async with client() as (ws, s):
            real = s.start

            async def spy(text, *a, **kw):
                started.append(text)
                return await real(text, *a, **kw)

            s.start = spy
            s.follow_up_t = time.monotonic() - 5
            await speak(ws)
            await until(ws, "task.updated", title="now search for kev")
            await s.stop()
            await asyncio.sleep(0.05)
            s.follow_up_t = time.monotonic() - session_mod.HANDS_FREE_FOLLOW_UP_S - 1
            await speak(ws)
            await asyncio.sleep(0.2)

    asyncio.run(run())
    assert started == ["now search for kev"]


def test_a_bad_wake_phrase_is_refused(monkeypatch):
    async def run():
        async with client() as (ws, s):
            await send(ws, "input.audio.end", wake="")
            await until(ws, "error")

    asyncio.run(run())


def test_a_new_spoken_request_replaces_the_running_task(monkeypatch):
    stt = FixedSTT(["Nosedive, search for jev", "Nosedive, search for kev"])
    monkeypatch.setattr("freefall.server.session.make_stt", lambda *a, **kw: stt)
    started = []
    stopped = []

    async def run():
        async with client() as (ws, s):
            real_start, real_stop = s.start, s.stop

            async def spy(text, *a, **kw):
                started.append(text)
                return await real_start(text, *a, **kw)

            async def stop_spy(*a, **kw):
                stopped.append(s.current)
                return await real_stop(*a, **kw)

            s.start, s.stop = spy, stop_spy
            hold = asyncio.Event()
            s.job = asyncio.create_task(hold.wait())  # a task is running
            await speak(ws)
            async with asyncio.timeout(3):
                while len(started) < 1:
                    await asyncio.sleep(0.01)
            assert len(stopped) == 1  # the running task was stopped first
            s.job = asyncio.create_task(hold.wait())  # and that one is running now
            await speak(ws)
            async with asyncio.timeout(3):
                while len(started) < 2:
                    await asyncio.sleep(0.01)

    asyncio.run(run())
    assert started == ["search for jev", "search for kev"]
    assert len(stopped) >= 2  # one per replaced task (closing the session may stop once more)


def test_the_name_alone_then_the_task_works(monkeypatch):
    stt = FixedSTT(["Nosedive.", "open the weather site"])
    monkeypatch.setattr("freefall.server.session.make_stt", lambda *a, **kw: stt)
    started = []

    async def run():
        async with client() as (ws, s):
            real = s.start

            async def spy(text, *a, **kw):
                started.append(text)
                return await real(text, *a, **kw)

            s.start = spy
            await speak(ws)
            msg = await until(ws, "error")
            assert msg["message"].startswith("Listening")
            await speak(ws)
            await until(ws, "task.updated", title="open the weather site")

    asyncio.run(run())
    assert started == ["open the weather site"]


def test_speech_while_earlier_speech_is_transcribing_waits_its_turn(monkeypatch):
    gate = asyncio.Event()

    class SlowFirst:
        def __init__(self):
            self.texts = ["what a nice day outside today honestly", "Nosedive, search for jev"]

        async def transcribe(self, pcm, rate):
            text = self.texts.pop(0)
            if text.startswith("what"):
                await gate.wait()  # the model is still loading, or busy
            return text

    stt = SlowFirst()
    monkeypatch.setattr("freefall.server.session.make_stt", lambda *a, **kw: stt)
    started = []

    async def run():
        async with client() as (ws, s):
            real = s.start

            async def spy(text, *a, **kw):
                started.append(text)
                return await real(text, *a, **kw)

            s.start = spy
            await speak(ws)
            await asyncio.sleep(0.05)
            await speak(ws)  # ends while the first is still being transcribed
            await asyncio.sleep(0.05)
            assert started == []
            gate.set()
            await until(ws, "task.updated", title="search for jev")

    asyncio.run(run())
    assert started == ["search for jev"]


@pytest.mark.parametrize(
    ("heard", "expected"),
    [
        ("Jarvis, open YouTube", "open YouTube"),
        ("Hey Jarvis open YouTube", "open YouTube"),
        ("Garvis, open YouTube", "open YouTube"),  # same first sound
        ("Jervis open notepad", "open notepad"),
        ("Travis, open YouTube", None),  # another name
        ("Charles, open YouTube", None),
    ],
)
def test_a_short_name_like_jarvis_is_heard(heard, expected):
    assert strip_wake(heard, "Jarvis") == expected
