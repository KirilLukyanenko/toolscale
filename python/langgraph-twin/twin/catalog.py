"""Operation catalog and BM25 search: a port of Toolscale.Core's Bm25Index, fed by `toolscale export-twin`."""

from __future__ import annotations

import gzip
import json
import math
import re
from collections import Counter
from dataclasses import dataclass
from pathlib import Path

K1, B = 1.2, 0.75

STOP_WORDS = {
    "the", "a", "an", "of", "to", "for", "in", "on", "and", "or", "is", "are", "be", "by", "with", "this", "that",
    "it", "as", "at", "from", "can", "you", "your", "if", "will", "use", "using", "which", "when", "all", "any",
    "only", "not", "more", "about", "see", "information", "endpoint", "api", "github", "returns", "return",
    "get", "list", "token", "oauth", "scope", "need", "personal", "access", "classic", "how", "many", "much",
    "doe", "does", "do", "did", "have", "ha", "has", "what", "who", "there", "their", "its", "me", "tell", "show", "give",
}

_CAMEL = re.compile(r"([a-z])([A-Z])")
_WORD = re.compile(r"[a-z0-9]+")


def _stem(word: str) -> str:
    if len(word) > 4 and word.endswith("ies"):
        return word[:-3] + "y"
    if len(word) > 3 and word.endswith("s") and not word.endswith("ss"):
        return word[:-1]
    return word


def tokenize(text: str) -> list[str]:
    spaced = _CAMEL.sub(r"\1 \2", text).lower()
    tokens = []
    for match in _WORD.finditer(spaced):
        token = _stem(match.group(0))
        if len(token) >= 2 and token not in STOP_WORDS:
            tokens.append(token)
    return tokens


@dataclass(frozen=True)
class Operation:
    id: str
    method: str
    path: str
    summary: str
    index: str
    describe: str
    params: tuple[dict, ...]

    @property
    def line(self) -> str:
        return f"{self.id} — {self.method} {self.path} — {self.summary}"


class Catalog:
    def __init__(self, operations: list[Operation]):
        self.operations = operations
        self.by_id = {op.id: op for op in operations}
        self._docs = []
        self._df: Counter[str] = Counter()
        for op in operations:
            tokens = tokenize(op.index)
            terms = Counter(tokens)
            self._df.update(terms.keys())
            self._docs.append((op, terms, len(tokens)))
        self._avg = sum(d[2] for d in self._docs) / len(self._docs) if self._docs else 0

    @staticmethod
    def load(directory: Path) -> "Catalog":
        with gzip.open(directory / "operations.json.gz", "rt", encoding="utf-8") as f:
            raw = json.load(f)
        return Catalog([Operation(r["id"], r["method"], r["path"], r["summary"], r["index"], r["describe"], tuple(r["params"])) for r in raw])

    def search(self, query: str, limit: int) -> list[tuple[Operation, float]]:
        terms = list(dict.fromkeys(tokenize(query)))
        if not terms:
            return []
        n = len(self._docs)
        results = []
        for op, doc_terms, length in self._docs:
            score = 0.0
            for term in terms:
                tf = doc_terms.get(term)
                if not tf:
                    continue
                df = self._df[term]
                idf = math.log(1 + (n - df + 0.5) / (df + 0.5))
                score += idf * tf * (K1 + 1) / (tf + K1 * (1 - B + B * length / self._avg))
            if score > 0:
                results.append((op, score))
        # Stable sort, like the C# OrderByDescending: ties keep catalog order.
        results.sort(key=lambda r: -r[1])
        return results[:limit]
