// toolscale code-mode runtime (ADR-0005). Runs inside the sandbox with no network and no Deno permissions.
// Protocol, one JSON object per line:
//   host -> sandbox  first line: {"code": "<script>"}; then answers {"id", "status", "data"?, "error"?}
//   sandbox -> host  {"type":"call","id","ns","method","args"} | {"type":"log","text"} | {"type":"done","result"} | {"type":"error","message"}

const encoder = new TextEncoder();
const send = (msg: unknown) => Deno.stdout.writeSync(encoder.encode(JSON.stringify(msg) + "\n"));

const lines = (async function* () {
  const decoder = new TextDecoder();
  let buffer = "";
  for await (const chunk of Deno.stdin.readable) {
    buffer += decoder.decode(chunk, { stream: true });
    let nl;
    while ((nl = buffer.indexOf("\n")) >= 0) {
      yield buffer.slice(0, nl);
      buffer = buffer.slice(nl + 1);
    }
  }
})();

async function nextLine(): Promise<string> {
  const { value, done } = await lines.next();
  if (done) throw new Error("host closed the channel");
  return value;
}

let nextId = 0;
let pending = Promise.resolve();

class GitHubError extends Error {
  constructor(public status: number, message: string) {
    super(message);
  }
}

// Calls are serialized: the host answers in order, one at a time.
function call(ns: string, method: string, args: Record<string, unknown> = {}): Promise<unknown> {
  const run = pending.then(async () => {
    const id = ++nextId;
    send({ type: "call", id, ns, method, args });
    const answer = JSON.parse(await nextLine());
    if (answer.id !== id) throw new Error(`protocol error: expected answer ${id}, got ${answer.id}`);
    if (answer.error) throw new GitHubError(answer.status, answer.error);
    return answer.data;
  });
  pending = run.then(() => {}, () => {});
  return run;
}

const github: any = new Proxy({}, {
  get: (_t, ns: string) =>
    ns === "paginate" ? paginate : new Proxy({}, { get: (_t2, method: string) => (args?: Record<string, unknown>) => call(ns, method, args) }),
});

/** Calls a list method page by page (per_page 100) and concatenates the results. */
async function paginate(method: (args: Record<string, unknown>) => Promise<unknown>, args: Record<string, unknown> = {}, maxPages = 10) {
  const all: unknown[] = [];
  for (let page = 1; page <= maxPages; page++) {
    const result = await method({ ...args, per_page: 100, page });
    const items = Array.isArray(result) ? result : Object.values(result as object).find(Array.isArray) ?? [];
    all.push(...items);
    if (items.length < 100) break;
  }
  return all;
}

const format = (args: unknown[]) => args.map((a) => typeof a === "string" ? a : JSON.stringify(a, null, 0)).join(" ");
const sandboxConsole = {
  log: (...a: unknown[]) => send({ type: "log", text: format(a) }),
  info: (...a: unknown[]) => send({ type: "log", text: format(a) }),
  warn: (...a: unknown[]) => send({ type: "log", text: format(a) }),
  error: (...a: unknown[]) => send({ type: "log", text: format(a) }),
};

try {
  const { code } = JSON.parse(await nextLine());
  // The script is the body of an async function with `github` and `console` in scope.
  const module = `export default async function (github: any, console: any) {\n${code}\n}`;
  const url = "data:application/typescript;base64," + btoa(String.fromCharCode(...encoder.encode(module)));
  const { default: script } = await import(url);
  const result = await script(github, sandboxConsole);
  send({ type: "done", result: result === undefined ? null : result });
} catch (e) {
  send({ type: "error", message: e instanceof Error ? `${e.name}: ${e.message}` : String(e) });
}
