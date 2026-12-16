"""What a push-to-talk recording asks for, before anything is planned.

  heard_speech(pcm, rate)   False for silence: nothing is transcribed (or sent
                            to a cloud speech service) for a recording without
                            a single loud enough moment
  clean_transcript(text)    drops the non-speech tags speech-to-text writes for
                            noise ("[BLANK_AUDIO]", "(coughing)", "[gunshot]", "♪")
  is_stop(text)             True when the whole utterance is a stop word
                            ("stop", "arrête", "توقف" ...): the session stops
                            the running task instead of starting a new one

Stop words are whole utterances only, so "stop the timer" stays a task.
"""

from __future__ import annotations

import re
import unicodedata

from .vad import rms_dbfs

# Quieter than this in every 30 ms window: digital or near silence. Far below
# speech from any microphone (about -40 to -15 dBFS), so a quiet speaker
# still gets through; a noisy room does too and is left to the transcript check.
SILENCE_DBFS = -55.0
_WINDOW_S = 0.03


def heard_speech(pcm: bytes, rate: int) -> bool:
    step = max(2, int(rate * _WINDOW_S) * 2)
    return any(rms_dbfs(pcm[i : i + step]) > SILENCE_DBFS for i in range(0, len(pcm), step))


# [BLANK_AUDIO], [ Silence ], (coughs), (music), *laughs*, ♪ ... ♪
_TAGS = re.compile(r"\[[^\]]*\]|\([^)]*\)|\*[^*]*\*|[♪♫]+")


def clean_transcript(text: str) -> str:
    """The spoken words only; "" when the transcript holds nothing but noise tags."""
    words = _TAGS.sub(" ", text or "")
    if not any(unicodedata.category(ch)[0] in "LN" for ch in words):
        return ""
    return " ".join(words.split())


def _norm(text: str) -> str:
    """Lower case, no punctuation except ' and -, no combining marks (Arabic
    short vowels, decomposed accents), single spaces."""
    s = unicodedata.normalize("NFD", text.replace("’", "'").lower())
    s = "".join(
        " " if unicodedata.category(ch)[0] == "P" and ch not in "'-" else ch
        for ch in s
        if unicodedata.category(ch) != "Mn"
    )
    return " ".join(s.split()).strip(" '-")


_STOP_WORDS = {
    # English
    "stop",
    "stop it",
    "stop now",
    "stop that",
    "stop stop",
    "cancel",
    "cancel that",
    "cancel it",
    "abort",
    "halt",
    "never mind",
    "nevermind",
    "freeze",
    # French
    "arrête",
    "arrete",
    "arrêtez",
    "arretez",
    "arrête-toi",
    "arrête toi",
    "arrête ça",
    "stoppe",
    "annule",
    "annuler",
    # Spanish, Portuguese
    "para",
    "pare",
    "detente",
    "alto",
    "cancela",
    "basta",
    "parar",
    # German
    "stopp",
    "abbrechen",
    "aufhören",
    "hör auf",
    # Arabic (with and without the article and hamza forms)
    "توقف",
    "وقف",
    "قف",
    "أوقف",
    "اوقف",
    "كفى",
    "إلغاء",
    "الغاء",
    "ألغ",
    "الغ",
    # Hindi, Chinese, Japanese, Korean, Russian
    "रुको",
    "बंद करो",
    "रुक जाओ",
    "停",
    "停止",
    "停下",
    "别动",
    "取消",
    "止めて",
    "やめて",
    "ストップ",
    "止まれ",
    "멈춰",
    "그만",
    "정지",
    "стоп",
    "остановись",
    "хватит",
    "отмена",
}
_STOP_WORDS = {_norm(w) for w in _STOP_WORDS}
_POLITE = r"hey|ok|okay|please|freefall|s'il te plait|por favor|bitte|من فضلك"
_LEAD = re.compile(rf"^(?:(?:{_POLITE})\s+)+")
_TRAIL = re.compile(rf"(?:\s+(?:{_POLITE}))+$")


def is_stop(text: str) -> bool:
    s = _norm(clean_transcript(text))
    s = _TRAIL.sub("", _LEAD.sub("", s)).strip()
    if s in _STOP_WORDS:
        return True
    # "stop, stop" / "arrête arrête"
    parts = s.split()
    return len(parts) in (2, 3) and len(set(parts)) == 1 and parts[0] in _STOP_WORDS


# Nosedive: hands-free listening. The client keeps the microphone open and
# sends each stretch of speech with a wake phrase; only speech that starts with
# it becomes a task. Transcription is local (the client only offers this with
# an on-device speech model), so nothing that was not addressed leaves the PC.
_WAKE_LEAD = {"hey", "ok", "okay", "hi", "yo", "so", "um", "uh", "and"}


def _squash(word: str) -> str:
    return "".join(ch for ch in _norm(word) if ch.isalnum())


# First letters speech-to-text swaps for the same sound ("Jarvis" / "Garvis",
# "Kai" / "Cai"): a name may start with either.
_ALIKE = ("jgy", "ckq", "szc", "fvp", "iey", "ou")


def _sounds_alike(a: str, b: str) -> bool:
    return a == b or any(a in group and b in group for group in _ALIKE)


def strip_wake(text: str, wake: str) -> str | None:
    """The request after the wake phrase ("Nosedive, open Notepad" -> "open
    Notepad"), "" when only the phrase was said, or None when the speech does
    not start with it. Forgiving about how speech-to-text spells it: spaces,
    hyphens and case are ignored ("nose dive", "Nose-dive"), as is a leading
    "hey" or "ok", and one or two letters may differ."""
    import difflib

    target = _squash(wake)
    if not target:
        return None
    words = list(re.finditer(r"[^\W_]+(?:['’-][^\W_]+)*", text))
    start = 0
    while start < len(words) and _squash(words[start].group()) in _WAKE_LEAD:
        start += 1
    for count in (1, 2, 3):
        if start + count > len(words):
            break
        span = words[start : start + count]
        if any(text[a.end() : b.start()].strip(" -") for a, b in zip(span, span[1:])):
            break  # "No, dive in": a comma or stop between words means they are not one name
        heard = "".join(_squash(w.group()) for w in span)
        close = heard == target or (
            len(target) >= 5
            and abs(len(heard) - len(target)) <= 2
            and _sounds_alike(heard[0], target[0])
            and difflib.SequenceMatcher(None, heard, target).ratio() >= 0.8
        )
        if close:
            rest = text[words[start + count - 1].end() :]
            return rest.lstrip(" ,.:;!?-–—").strip()
    return None


# Follow-ups without the wake phrase: judged here, on this computer, so speech
# that is not for Nosedive never leaves it. Strict on purpose: a follow-up must
# be a command (it opens with an action verb, maybe after "now", "and", "then"
# ...) or clearly continue the last request (it names something that request
# named). When unsure, it is ignored and the wake phrase is needed.
_FOLLOW_UP_JOINERS = {
    "now",
    "and",
    "also",
    "then",
    "next",
    "ok",
    "okay",
    "please",
    "actually",
    "instead",
    "maintenant",
    "et",
    "aussi",
    "puis",
    "ensuite",
}
_FOLLOW_UP_VERBS = {
    # English
    "make",
    "change",
    "open",
    "close",
    "click",
    "type",
    "write",
    "add",
    "remove",
    "delete",
    "save",
    "send",
    "scroll",
    "select",
    "copy",
    "paste",
    "search",
    "find",
    "show",
    "put",
    "move",
    "replace",
    "rename",
    "press",
    "switch",
    "use",
    "set",
    "turn",
    "fix",
    "undo",
    "redo",
    "bold",
    "underline",
    "zoom",
    "minimize",
    "maximize",
    "resize",
    "drag",
    "highlight",
    "translate",
    "summarize",
    "reply",
    "play",
    "pause",
    "mute",
    "refresh",
    "reload",
    "insert",
    "format",
    "sort",
    "fill",
    "erase",
    "clear",
    # French
    "fais",
    "mets",
    "ouvre",
    "ferme",
    "clique",
    "ecris",
    "tape",
    "ajoute",
    "supprime",
    "enregistre",
    "envoie",
    "cherche",
    "rends",
    "montre",
    "annule",
    "copie",
    "colle",
    "selectionne",
    "remplace",
    "renomme",
    "traduis",
    "resume",
    "reponds",
    "efface",
    "deplace",
}
FOLLOW_UP_MAX_WORDS = 15


def _content_words(text: str) -> set[str]:
    return {
        w
        for w in ("".join(ch for ch in t if ch.isalnum()) for t in _norm(text).replace("-", " ").split())
        if len(w) >= 4
    }


def sounds_like_follow_up(text: str, previous: str = "") -> bool:
    words = [w for w in _norm(text).replace("-", " ").split() if w]
    while words and words[0] in _WAKE_LEAD:
        words = words[1:]
    if not words or len(words) > FOLLOW_UP_MAX_WORDS or len(set(words)) == 1 and len(words) > 1:
        return False
    rest = words
    while rest and rest[0] in _FOLLOW_UP_JOINERS:
        rest = rest[1:]
    if not rest:
        return False
    first = "".join(ch for ch in rest[0] if ch.isalnum())
    if first in _FOLLOW_UP_VERBS:
        return True
    # "the title too": not a command, but it names what the last request named.
    shared = _content_words(" ".join(rest)) & _content_words(previous)
    return len(rest) <= 8 and bool(shared) and rest is not words
