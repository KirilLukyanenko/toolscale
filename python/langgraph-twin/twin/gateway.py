"""Read-only GitHub gateway with the same rules as Toolscale.Core's HttpGitHubGateway and ResponseShaper."""

from __future__ import annotations

import hashlib
import json
import re
import time
import urllib.parse
from dataclasses import dataclass, field
from pathlib import Path
from typing import Any

import httpx

from .catalog import Operation

API_VERSION = "2026-03-10"
MAX_CHARS = 16_000
USER_KEYS = {"owner", "user", "author", "committer", "assignee", "creator", "merged_by", "closed_by", "actor",
             "triggering_actor", "uploader", "requested_reviewer"}


@dataclass
class Result:
    status: int
    body: str
    next_page_hint: str | None = None
    error: str | None = None

    @property
    def ok(self) -> bool:
        return self.error is None and 200 <= self.status < 300


def _text(value: Any) -> str | None:
    if isinstance(value, bool):
        return "true" if value else "false"
    if isinstance(value, (int, float, str)):
        return str(value)
    return None


def build_url(op: Operation, args: dict[str, Any], allowed_owners: list[str]) -> tuple[str | None, str | None]:
    if op.method != "GET":
        return None, f"{op.id} is {op.method}; this agent may only read (GET)."
    known = {p["name"]: p for p in op.params}
    unknown = [k for k in args if k not in known]
    if unknown:
        return None, f"Unknown parameter(s) for {op.id}: {', '.join(unknown)}. Allowed: {', '.join(known)}."
    path = op.path
    for p in (p for p in op.params if p["in"] == "path"):
        text = _text(args.get(p["name"]))
        if not text:
            return None, f"Missing required path parameter '{p['name']}' for {op.id}."
        path = path.replace("{" + p["name"] + "}", urllib.parse.quote(text, safe=""))
    allowed = {o.lower() for o in allowed_owners}
    for key, what in (("owner", "Owner"), ("org", "Organization")):
        if allowed and key in args and (_text(args[key]) or "").lower() not in allowed:
            return None, f"{what} '{_text(args[key])}' is outside the fixture. Allowed: {', '.join(allowed_owners)}."
    query = []
    for p in (p for p in op.params if p["in"] == "query"):
        value = args.get(p["name"])
        if value is None:
            continue
        text = ",".join(_text(v) or "" for v in value) if isinstance(value, list) else _text(value)
        if text:
            query.append(f"{urllib.parse.quote(p['name'], safe='')}={urllib.parse.quote(text, safe='')}")
    for p in (p for p in op.params if p["in"] == "query" and p["required"]):
        if p["name"] not in args:
            return None, f"Missing required query parameter '{p['name']}' for {op.id}."
    return (path + "?" + "&".join(query)) if query else path, None


def _slim(node: Any) -> Any:
    if isinstance(node, list):
        return [_slim(x) for x in node]
    if isinstance(node, dict):
        out = {}
        for key, value in node.items():
            if key == "url" or key.endswith("_url") or key in ("node_id", "_links"):
                continue
            if key in USER_KEYS and isinstance(value, dict) and "login" in value:
                out[key] = value["login"]
                continue
            out[key] = _slim(value)
        return out
    return node


def shape(result: Result, max_chars: int = MAX_CHARS) -> str:
    if result.error is not None:
        return "ERROR: " + result.error
    try:
        text = json.dumps(_slim(json.loads(result.body)), ensure_ascii=False, separators=(",", ":"))
    except (json.JSONDecodeError, ValueError):
        text = result.body
    if not result.ok:
        text = f"HTTP {result.status}: {text}"
    if len(text) > max_chars:
        text = text[:max_chars] + f"… [truncated, {len(text) - max_chars} more characters; narrow the query or use per_page/page]"
    if result.next_page_hint:
        text += "\n" + result.next_page_hint
    return text


_NEXT = re.compile(r'<([^>]+)>;\s*rel="next"')
_PAGE = re.compile(r"[?&]page=(\d+)")


@dataclass
class Gateway:
    token: str | None
    allowed_owners: list[str]
    cache_dir: Path | None = None
    client: httpx.Client = field(default_factory=lambda: httpx.Client(timeout=60))
    calls: list[dict] = field(default_factory=list)

    def call(self, op: Operation, args: dict[str, Any]) -> Result:
        started = time.perf_counter()
        url, error = build_url(op, args, self.allowed_owners)
        if error:
            self._log(op, url or "", 0, 0, started, False, error)
            return Result(0, "", None, error)
        cached = self._read_cache(url)
        if cached:
            self._log(op, url, cached.status, len(cached.body), started, True, cached.error)
            return cached
        headers = {"Accept": "application/vnd.github+json", "X-GitHub-Api-Version": API_VERSION, "User-Agent": "toolscale-twin"}
        if self.token:
            headers["Authorization"] = f"Bearer {self.token}"
        response = self.client.get("https://api.github.com" + url, headers=headers)
        hint = None
        if (m := _NEXT.search(response.headers.get("link", ""))) is not None:
            page = _PAGE.search(m.group(1))
            hint = f"More results exist: call again with page={page.group(1)}." if page else "More results exist on the next page."
        result = Result(response.status_code, response.text, hint, None)
        if response.status_code in (200, 404):
            self._write_cache(url, result)
        self._log(op, url, result.status, len(result.body), started, False, None)
        return result

    def _log(self, op, url, status, size, started, cached, error):
        # Same shape as C# CallRecord, so `toolscale import` scores tool selection the same way.
        self.calls.append({"OperationId": op.id, "Url": url, "Status": status, "Bytes": size,
                           "Milliseconds": (time.perf_counter() - started) * 1000, "FromCache": cached, "Error": error})

    def _cache_file(self, url: str) -> Path:
        # Same key and format as the C# gateway: the two share evals/cache/github.
        return self.cache_dir / (hashlib.sha256(f"{API_VERSION} {url}".encode()).hexdigest() + ".json")

    def _read_cache(self, url: str) -> Result | None:
        if not self.cache_dir or not self._cache_file(url).exists():
            return None
        d = json.loads(self._cache_file(url).read_text(encoding="utf-8"))
        return Result(d["Status"], d["Body"], d.get("NextPageHint"), d.get("Error"))

    def _write_cache(self, url: str, r: Result) -> None:
        if not self.cache_dir:
            return
        self.cache_dir.mkdir(parents=True, exist_ok=True)
        self._cache_file(url).write_text(json.dumps({"Status": r.status, "Body": r.body, "NextPageHint": r.next_page_hint, "Error": r.error}), encoding="utf-8")
