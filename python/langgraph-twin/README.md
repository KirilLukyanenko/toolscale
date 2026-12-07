# LangGraph twin of variant 2a

The same agent as `src/Toolscale.Agents/Variants/ToolSearchVariant.cs` (search, describe and call GitHub
operations, then `submit_answer`), rebuilt in [LangGraph](https://docs.langchain.com/oss/python/langgraph/) 1.2 with
`langchain-anthropic`, to compare the frameworks on one agent (ADR-0010). It adds what LangGraph is known for:

- **a graph**: `agent → tools | approve | submit`, with conditional edges on the model's tool calls
  ([`twin/graph.py`](twin/graph.py));
- **a checkpointer**: every step is saved to SQLite under a thread id, so a run can stop and resume in another
  process;
- **human approval before any write**: `comment_on_issue` goes through the `approve` node, which calls `interrupt()`
  and waits for `Command(resume={"approved": ...})`. In evals the answer is always no, so the twin stays read-only.

Parity with the C# variant: `toolscale export-twin` writes the same operation texts, system prompt and tasks into
[`data/`](data/). The BM25 search is a port of `Bm25Index` (the tests check that both rank the same operation
first), and the gateway and response shaper follow the same rules and share the C# response cache. Runs are written
as C# `AgentRun` lines, and `toolscale import` scores them with the same scorer, prices and budget log.

```powershell
docker build -t toolscale-twin python/langgraph-twin
docker run --rm --entrypoint python toolscale-twin -m pytest -q -p no:cacheprovider tests   # offline, $0

# A paid run (owner's approval first): ANTHROPIC_API_KEY and a read-only TOOLSCALE_GITHUB_TOKEN.
docker run --rm -e ANTHROPIC_API_KEY -e TOOLSCALE_GITHUB_TOKEN `
  -v "${PWD}/evals:/repo/evals:ro" -v "${PWD}/evals/runs/twin:/out" -v "${PWD}/evals/cache/github:/cache" `
  toolscale-twin --tier common --trials 5 --out /out/agent-runs.jsonl --cache /cache --max-usd 10 --approved 'owner, date, USD 10'
dotnet run --project src/Toolscale.Cli -- import <run-id> evals/runs/twin/agent-runs.jsonl --model claude-opus-5-5 --approved 'owner, date, USD 10'
```
