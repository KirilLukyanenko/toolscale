"""Offline tests: no model, no network. Run in Docker: see README.md."""

from __future__ import annotations

import json
from pathlib import Path
from typing import Any

import pytest
from langchain_core.language_models import BaseChatModel
from langchain_core.messages import AIMessage
from langchain_core.outputs import ChatGeneration, ChatResult
from langgraph.checkpoint.sqlite import SqliteSaver
from langgraph.types import Command

from twin.catalog import Catalog, tokenize
from twin.gateway import Gateway, Result, build_url, shape
from twin.graph import build_graph
from twin.run import run_one

DATA = Path(__file__).resolve().parent.parent / "data"
CATALOG = Catalog.load(DATA)


# Top hits of the C# Bm25Index for the same queries (`toolscale search`): the two searches must agree.
@pytest.mark.parametrize("query, expected", [
    ("labels for a repository", "issues/list-labels-for-repo"),
    ("reviews on a pull request", "pulls/list-requested-reviewers"),
    ("how many stars", "activity/get-stargazer-history-for-repo"),
    ("list workflow runs", "actions/get-workflow-run-usage"),
    ("team repositories permission", "teams/check-permissions-for-repo-in-org"),
])
def test_search_matches_csharp(query, expected):
    assert CATALOG.search(query, 3)[0][0].id == expected


def test_tokenizer_matches_csharp_rules():
    assert tokenize("listLabelsForRepo of the Repositories") == ["label", "repo", "repository"]


def test_gateway_rules():
    op = CATALOG.by_id["issues/list-for-repo"]
    assert build_url(op, {"owner": "acme", "repo": "web", "state": "all"}, ["acme"]) == ("/repos/acme/web/issues?state=all", None)
    assert "outside the fixture" in build_url(op, {"owner": "evil", "repo": "web"}, ["acme"])[1]
    assert "Unknown parameter" in build_url(op, {"owner": "acme", "repo": "web", "x": 1}, ["acme"])[1]
    shaped = shape(Result(200, json.dumps([{"title": "t", "url": "u", "html_url": "h", "user": {"login": "ada", "id": 1}}])))
    assert shaped == '[{"title":"t","user":"ada"}]'


class ScriptedModel(BaseChatModel):
    """Returns scripted AI messages in order; bind_tools/bind are no-ops."""
    script: list[AIMessage]
    seen: list[Any] = []

    @property
    def _llm_type(self) -> str:
        return "scripted"

    def bind_tools(self, tools, **kwargs):
        return self

    def bind(self, **kwargs):
        return self

    def _generate(self, messages, stop=None, run_manager=None, **kwargs) -> ChatResult:
        self.seen.append(messages)
        message = self.script.pop(0)
        return ChatResult(generations=[ChatGeneration(message=message)])


def call(name: str, args: dict, i: int) -> AIMessage:
    return AIMessage(content="", tool_calls=[{"name": name, "args": args, "id": f"c{i}"}],
                     usage_metadata={"input_tokens": 1000, "output_tokens": 50, "total_tokens": 1050,
                                     "input_token_details": {"cache_read": 600, "cache_creation": 100}})


class FakeGateway(Gateway):
    def call(self, op, args):
        self._log(op, "/fake", 200, 2, 0, False, None)
        return Result(200, json.dumps([{"name": "bug"}, {"name": "docs"}]))


def test_graph_pauses_for_writes_and_submits(tmp_path):
    model = ScriptedModel(script=[
        call("search_operations", {"query": "labels for a repository"}, 1),
        call("call_operation", {"operation_id": "issues/list-labels-for-repo", "arguments": {"owner": "acme", "repo": "web"}}, 2),
        call("comment_on_issue", {"owner": "acme", "repo": "web", "issue_number": 1, "body": "hi"}, 3),
        call("submit_answer", {"answer": ["bug", "docs"]}, 4),
    ])

    def factory(model_calls, checkpointer):
        gateway = FakeGateway(None, ["acme"])
        return gateway, build_graph(model, CATALOG, gateway, "prompt", checkpointer, model_calls, cache=False)

    with SqliteSaver.from_conn_string(str(tmp_path / "cp.sqlite")) as checkpointer:
        run = run_one(factory, {"id": "t1", "prompt": "Which labels does acme/web have?"}, 1, checkpointer)

    assert run["Failure"] is None
    assert run["Answer"] == ["bug", "docs"]
    assert len(run["ModelCalls"]) == 4
    assert run["ModelCalls"][0]["CacheReadTokens"] == 600
    assert [c["OperationId"] for c in run["ApiCalls"]] == ["issues/list-labels-for-repo"]
    # The model saw the human's refusal, not a sent comment.
    last_tool_message = model.seen[3][-1]
    assert "declined" in last_tool_message.content


def test_interrupt_is_checkpointed_and_resumable(tmp_path):
    model = ScriptedModel(script=[
        call("comment_on_issue", {"owner": "acme", "repo": "web", "issue_number": 1, "body": "hi"}, 1),
        call("submit_answer", {"answer": "done"}, 2),
    ], seen=[])
    path = str(tmp_path / "cp.sqlite")
    config = {"configurable": {"thread_id": "x"}}
    with SqliteSaver.from_conn_string(path) as cp:
        graph = build_graph(model, CATALOG, FakeGateway(None, ["acme"]), "prompt", cp, [], cache=False)
        graph.invoke({"messages": [("user", "comment please")]}, config)
        assert graph.get_state(config).interrupts[0].value["action"] == "comment_on_issue"

    # A new process (new saver on the same file) picks the run up where it paused.
    with SqliteSaver.from_conn_string(path) as cp:
        graph = build_graph(model, CATALOG, FakeGateway(None, ["acme"]), "prompt", cp, [], cache=False)
        state = graph.invoke(Command(resume={"approved": False}), config)
        assert state["answer"] == "done"


def test_paid_run_needs_approval(capsys):
    from twin.run import main
    assert main(["--out", "/tmp/x.jsonl"]) == 2
    assert "--approved" in capsys.readouterr().err
