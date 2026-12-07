"""Variant 2a as a LangGraph graph, plus one write tool behind human approval (ADR-0010).

    START -> agent -> (tool calls?) -> tools   -> agent
                                    -> approve -> agent      approve pauses on interrupt() for every write
                                    -> submit  -> END        submit_answer ends the run
                   -> (no tool calls) -> END
"""

from __future__ import annotations

import json
import time
from typing import Any

from langchain_core.language_models import BaseChatModel
from langchain_core.messages import AIMessage, SystemMessage, ToolMessage
from langchain_core.tools import tool
from langgraph.graph import END, START, MessagesState, StateGraph
from langgraph.types import interrupt

from .catalog import Catalog
from .gateway import Gateway, shape

TOOL_GUIDE_WRITE = """
One more tool, comment_on_issue, posts a comment. It needs a human's approval first; if the human declines,
do not try again. None of the questions here need it."""


class State(MessagesState):
    answer: Any
    notes: str | None


def build_tools(catalog: Catalog, gateway: Gateway):
    @tool
    def search_operations(query: str, limit: int | None = None) -> str:
        """Search the GitHub REST API GET operations. Returns operation ids with method, path and summary.

        Args:
            query: What the operation should do, in a few words, e.g. 'list pull request reviews'.
            limit: How many results to return (default 8, max 20).
        """
        hits = catalog.search(query, max(1, min(limit or 8, 20)))
        return "\n".join(op.line for op, _ in hits) if hits else "No operations matched. Try other words."

    @tool
    def describe_operation(operation_id: str) -> str:
        """Describe one operation: its parameters (path and query) and response fields.

        Args:
            operation_id: An operation id from search_operations, e.g. 'issues/list-for-repo'.
        """
        op = catalog.by_id.get(operation_id)
        return op.describe if op else f"Unknown operation id '{operation_id}'. Use search_operations."

    @tool
    def call_operation(operation_id: str, arguments: dict) -> str:
        """Call one GitHub REST API GET operation and return its (shortened) JSON response.

        Args:
            operation_id: The operation id.
            arguments: Path and query parameters as a JSON object, e.g. {"owner":"o","repo":"r","state":"all"}.
        """
        op = catalog.by_id.get(operation_id)
        if op is None:
            return f"ERROR: Unknown operation id '{operation_id}'. Use search_operations."
        return shape(gateway.call(op, arguments or {}))

    @tool
    def comment_on_issue(owner: str, repo: str, issue_number: int, body: str) -> str:
        """Post a comment on an issue or pull request. A human must approve it first.

        Args:
            owner: Repository owner.
            repo: Repository name.
            issue_number: Issue or pull request number.
            body: The comment text.
        """
        # Runs only from the approve node, after a human said yes. This build never sends writes.
        return "Not sent: writes are disabled in the evaluation build."

    @tool
    def submit_answer(answer: Any, notes: str | None = None) -> str:
        """Submit the final answer. Call once, when you have it.

        Args:
            answer: The answer: a JSON array for lists, a number for counts, a boolean for yes/no, else a string.
            notes: Optional short explanation.
        """
        return "Answer recorded."

    return [search_operations, describe_operation, call_operation], comment_on_issue, submit_answer


def build_graph(model: BaseChatModel, catalog: Catalog, gateway: Gateway, prompt: str, checkpointer, model_calls: list[dict],
                cache: bool = True):
    read_tools, write_tool, submit_tool = build_tools(catalog, gateway)
    by_name = {t.name: t for t in read_tools + [write_tool]}
    bound = model.bind_tools(read_tools + [write_tool, submit_tool])
    if cache:
        # Top-level breakpoint on the last message: tools, system prompt and the conversation so far are cached.
        bound = bound.bind(cache_control={"type": "ephemeral"})
    system = SystemMessage(prompt + TOOL_GUIDE_WRITE)

    def agent(state: State):
        started = time.perf_counter()
        response: AIMessage = bound.invoke([system, *state["messages"]])
        usage = response.usage_metadata or {}
        details = usage.get("input_token_details") or {}
        # Same shape as C# ModelCall; input_tokens already includes cache reads and writes here, as there.
        model_calls.append({
            "Agent": "main",
            "InputTokens": usage.get("input_tokens", 0),
            "CacheReadTokens": details.get("cache_read") or 0,
            "CacheWriteTokens": details.get("cache_creation") or 0,
            "OutputTokens": usage.get("output_tokens", 0),
            "Milliseconds": (time.perf_counter() - started) * 1000,
            "ToolCalls": len(response.tool_calls),
            "FinishReason": (response.response_metadata or {}).get("stop_reason"),
        })
        return {"messages": [response]}

    def route(state: State) -> str:
        calls = state["messages"][-1].tool_calls if isinstance(state["messages"][-1], AIMessage) else []
        names = {c["name"] for c in calls}
        if not names:
            return END
        if submit_tool.name in names:
            return "submit"
        if write_tool.name in names:
            return "approve"
        return "tools"

    def run_tools(state: State):
        return {"messages": [ToolMessage(by_name[c["name"]].invoke(c["args"]), tool_call_id=c["id"])
                             for c in state["messages"][-1].tool_calls]}

    def approve(state: State):
        calls = state["messages"][-1].tool_calls
        # Ask first, act after: on resume LangGraph re-runs this node, and interrupt() returns the human's answer.
        decisions = {c["id"]: interrupt({"action": c["name"], "args": c["args"]})
                     for c in calls if c["name"] == write_tool.name}
        messages = []
        for c in calls:
            if c["id"] in decisions and not (decisions[c["id"]] or {}).get("approved"):
                messages.append(ToolMessage("The human declined this action. Do not try it again.", tool_call_id=c["id"]))
            else:
                messages.append(ToolMessage(by_name[c["name"]].invoke(c["args"]), tool_call_id=c["id"]))
        return {"messages": messages}

    def submit(state: State):
        call = next(c for c in state["messages"][-1].tool_calls if c["name"] == submit_tool.name)
        return {"answer": call["args"].get("answer"), "notes": call["args"].get("notes")}

    graph = StateGraph(State)
    graph.add_node("agent", agent)
    graph.add_node("tools", run_tools)
    graph.add_node("approve", approve)
    graph.add_node("submit", submit)
    graph.add_edge(START, "agent")
    graph.add_conditional_edges("agent", route, ["tools", "approve", "submit", END])
    graph.add_edge("tools", "agent")
    graph.add_edge("approve", "agent")
    graph.add_edge("submit", END)
    return graph.compile(checkpointer=checkpointer)


def dumps(value: Any) -> str:
    return json.dumps(value, ensure_ascii=False)
