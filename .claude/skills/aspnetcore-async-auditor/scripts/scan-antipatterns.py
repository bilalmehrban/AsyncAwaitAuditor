#!/usr/bin/env python3
"""Candidate discovery for async/await problems in C# code (aspnetcore-async-auditor).

Discovery only: output is an UNVERIFIED candidate list. Verification (callers, awaiting,
exceptions, cancellation, DI lifetime, lifecycle) is done by the skill's tracing step.

Strategy: blank comments/strings (offsets and line numbers preserved), recover type and method
scopes with a brace/paren scanner, index method signatures across all scanned files (so a
dropped CancellationToken can be pinned to the callee signature), then apply per-rule detectors.
Standard library only.
"""
import argparse
import bisect
import json
import os
import re
import sys
from dataclasses import dataclass, field

RULES = {
    "BLK001": ("Task.Result access", "Thread Pool", "Resolve receiver type; skip completed tasks; trace root."),
    "BLK002": ("Blocking .Wait()", "Thread Pool", "Task or semaphore/handle? Check hosting model and root."),
    "BLK003": ("Task.WaitAll/WaitAny", "Thread Pool", "Blocking wait on multiple tasks."),
    "BLK004": ("GetAwaiter().GetResult()", "Thread Pool", "Sync-over-async; exception shape differs from .Result."),
    "ASY001": ("async void", "Async/Await", "Legit only for void-delegate event handlers with guarded bodies."),
    "ASY002": ("async method without await", "Async/Await", "Async-over-sync? or interface-dictated signature?"),
    "ASY003": ("trivial 'return await' (state machine)", "Async/Await", "Informational; only on hot paths."),
    "ASY004": ("call result dropped (missing await)", "Async/Await", "Follow the task: who observes it?"),
    "ASY005": ("Task<Task> / StartNew(async)", "Async/Await", "Use Task.Run(async ...) or Unwrap()."),
    "ASY006": ("ContinueWith", "Async/Await", "Prefer await; check scheduler and exception shape."),
    "ASY007": ("async lambda bound to void delegate", "Async/Await", "Implicit async void; process-crash risk."),
    "ASY008": ("Task returned from using/try scope", "Resource Management", "Resource disposed / catch bypassed before the task completes."),
    "ASY009": ("TaskCompletionSource without RunContinuationsAsynchronously", "Async/Await", "Inline continuations on SetResult."),
    "FF001": ("discarded task (_ = ...)", "Async/Await", "Fire-and-forget: exceptions, scope, shutdown."),
    "FF002": ("Task.Run / StartNew result dropped", "Async/Await", "Fire-and-forget: exceptions, scope, shutdown."),
    "FF003": ("ThreadPool/Thread/StartNew background start", "Async/Await", "Untracked background work."),
    "FF004": ("background work captures request state", "Async/Await", "Request/scoped state used after the request ends."),
    "CAN001": ("CancellationToken not forwarded", "Cancellation", "Does the callee accept a token? Is non-cancellation intentional?"),
    "CAN002": ("async endpoint without CancellationToken", "Cancellation", "Bind RequestAborted via a CancellationToken parameter."),
    "CAN003": ("CancellationTokenSource possibly not disposed", "Resource Management", "using/Dispose for timeout or linked sources."),
    "CAN004": ("CancellationToken.None/default with token in scope", "Cancellation", "Forward the real token or document why not."),
    "CAN005": ("catch-all around await may swallow cancellation", "Cancellation", "Add OperationCanceledException handling/filter."),
    "CAN006": ("loop ignores available token", "Cancellation", "Check/forward the token inside the loop."),
    "CON001": ("unbounded Task.WhenAll fan-out", "Concurrency", "Bound with Parallel.ForEachAsync/SemaphoreSlim/Channel."),
    "CON002": ("sequential independent awaits", "Concurrency", "Optimization only; check independence, shared DbContext, rate limits."),
    "CON003": ("SemaphoreSlim usage defect", "Concurrency", "Release in finally; wait outside try; shared instance; async wait."),
    "CON004": ("async/blocking call inside lock", "Concurrency", "Lock held across blocking wait."),
    "CON005": ("thread-affine primitive in async method", "Concurrency", "Monitor/Mutex across await."),
    "CON006": ("Parallel.For/ForEach with I/O or blocking", "Concurrency", "Use Parallel.ForEachAsync or bounded WhenAll."),
    "CON007": ("static mutable collection", "Concurrency", "Verify concurrent mutation; use concurrent type or immutability."),
    "CON008": ("GetOrAdd with async/blocking factory", "Concurrency", "Blocks or caches faulted tasks; use Lazy/HybridCache."),
    "CON009": ("Task.WhenAny usage", "Concurrency", "Losers observed? timers cancelled? prefer WaitAsync."),
    "POOL001": ("Task.Run awaited/returned", "Thread Pool", "Pointless offloading in request handlers; ok for bounded CPU work."),
    "POOL002": ("Task.Run around trivial expression", "Thread Pool", "Use Task.FromResult/ValueTask."),
    "POOL004": ("LongRunning with async delegate", "Thread Pool", "Dedicated thread ends at first await."),
    "POOL005": ("Task.Run parks pool thread on blocking loop", "Thread Pool", "Dedicated thread or Channel + BackgroundService."),
    "IO001": ("synchronous file/stream/web I/O", "Thread Pool", "Async alternative exists? Is this a request/worker path?"),
    "IO002": ("Thread.Sleep", "Thread Pool", "Use await Task.Delay(ms, ct) in async code."),
    "IO003": ("synchronous EF/ADO.NET call", "Thread Pool", "Use ...Async(ct) on request paths."),
    "IO004": ("synchronous request body/form access", "Thread Pool", "ReadFormAsync; AllowSynchronousIO."),
    "IO005": ("new HttpClient() inside method", "Resource Management", "Use IHttpClientFactory or a shared client."),
    "IO006": ("request body buffered fully into memory", "Thread Pool", "Stream (e.g. System.Text.Json async deserialize) instead of ReadToEnd/CopyTo to memory."),
    "RES004": ("async delegate passed to WindowsIdentity.RunImpersonated", "Resource Management", "Impersonation is thread-affine: use the RunImpersonatedAsync overload."),
    "RES001": ("using over awaited initializer", "Resource Management", "If the type is IAsyncDisposable use await using."),
    "RES002": ("using on writer in async method", "Resource Management", "await using or FlushAsync before dispose."),
    "RES003": ("IAsyncDisposable implementation defect", "Resource Management", "ValueTask DisposeAsync; no async void; dispose members asynchronously."),
    "ENU001": ("IAsyncEnumerable without [EnumeratorCancellation]", "Cancellation", "Token passed via WithCancellation is ignored."),
    "ENU002": ("sync foreach over async source", "Async/Await", "Use await foreach."),
    "ENU003": ("materialize then filter in memory", "Thread Pool", "Push Where/Count/Any into the query."),
    "ENU004": ("await foreach without token", "Cancellation", "WithCancellation(ct) or pass ct to the source."),
    "LIFE002": ("BackgroundService.ExecuteAsync shape", "Async/Await", "Blocks host start / loop without catch."),
    "LIFE003": ("HttpContext stored from IHttpContextAccessor", "Async/Await", "Read at use time and null-check."),
    "LIFE004": ("response header set after response write", "Async/Await", "Check HasStarted or use OnStarting."),
    "LIFE005": ("blocking call in constructor", "Async/Await", "Constructors cannot be async: use an async factory or lazy initialization."),
    "LIFE006": ("AsyncLocal<T> declared", "Concurrency", "Advisory: values flow with ExecutionContext; do not leak or set outside async methods."),
}

SKIP_DIRS = {"bin", "obj", ".git", ".vs", "node_modules", "packages", ".idea", ".claude", "Migrations"}
SKIP_SUFFIXES = (".g.cs", ".Designer.cs", ".generated.cs", ".g.i.cs", "AssemblyInfo.cs")
CTRL = {"if", "for", "foreach", "while", "switch", "using", "lock", "catch", "fixed", "when", "return", "new",
        "typeof", "nameof", "await", "else", "do", "try", "finally", "checked", "unchecked", "unsafe", "get",
        "set", "init", "add", "remove", "sizeof", "default", "throw", "yield", "base", "this", "stackalloc"}
MODIFIERS = r"(?:public|private|protected|internal|static|virtual|override|abstract|async|sealed|extern|unsafe|new|partial|readonly)"
DB_RECEIVER = re.compile(r"(?i)db|context|ctx|transaction|\btx\b|uow|unitofwork")
WRITE_VERB = re.compile(r"^(?:Save|Update|Delete|Insert|Add|Create|Post|Put|Send|Publish|Commit|Write|Remove|Set|Begin)")
NON_TOKEN_CALLS = re.compile(r"(?:^|\.)(?:FromResult|WhenAll|WhenAny|ConfigureAwait|GetAwaiter|GetResult|Yield|FromException|FromCanceled|WaitAsync)$")


@dataclass
class Method:
    name: str
    cls: str
    start: int
    end: int
    body_start: int
    prefix: str
    attrs: str
    params: list
    is_async: bool
    ret: str
    has_body: bool
    expr_body: bool
    is_ctor: bool
    parent_is_method: bool = False

    @property
    def ct_names(self):
        return {n for t, n in self.params if "CancellationToken" in t}

    @property
    def has_ct(self):
        return bool(self.ct_names)


@dataclass
class TypeScope:
    name: str
    kind: str
    start: int
    end: int
    bases: str


@dataclass
class FileCtx:
    path: str
    rel: str
    src: str
    text: str
    line_starts: list
    is_test: bool
    methods: list = field(default_factory=list)
    types: list = field(default_factory=list)

    def line_of(self, pos):
        return bisect.bisect_right(self.line_starts, pos)

    def snippet(self, pos):
        ln = self.line_of(pos)
        start = self.line_starts[ln - 1]
        end = self.src.find("\n", start)
        return self.src[start: end if end >= 0 else len(self.src)].strip()[:160]

    def method_at(self, pos):
        best = None
        for m in self.methods:
            if m.has_body and m.start <= pos < m.end and (best is None or (m.end - m.start) < (best.end - best.start)):
                best = m
        return best

    def type_at(self, pos):
        best = None
        for t in self.types:
            if t.start <= pos < t.end and (best is None or (t.end - t.start) < (best.end - best.start)):
                best = t
        return best


def relative_display(path, root):
    # relpath raises across Windows drives; show the absolute path then
    try:
        return os.path.relpath(path, root).replace("\\", "/")
    except ValueError:
        return str(path).replace("\\", "/")


def blank(src):
    out = list(src)
    n = len(src)

    def fill(i, j):
        for k in range(i, min(j, n)):
            if out[k] != "\n":
                out[k] = " "

    i = 0
    while i < n:
        c = src[i]
        d = src[i + 1] if i + 1 < n else ""
        if c == "/" and d == "/":
            j = src.find("\n", i)
            j = n if j < 0 else j
            fill(i, j)
            i = j
        elif c == "/" and d == "*":
            j = src.find("*/", i + 2)
            j = n if j < 0 else j + 2
            fill(i, j)
            i = j
        elif c == '"':
            q = i
            while q < n and src[q] == '"':
                q += 1
            quotes = q - i
            prefix = src[max(0, i - 3): i]
            if quotes >= 3:
                closing = '"' * quotes
                j = src.find(closing, q)
                j = n if j < 0 else j + quotes
                fill(i + quotes, j - quotes)
                i = j
            elif quotes == 2 and "@" not in prefix:
                i = q
            else:
                verbatim = "@" in prefix
                j = i + 1
                while j < n:
                    if verbatim:
                        if src[j] == '"':
                            if j + 1 < n and src[j + 1] == '"':
                                j += 2
                                continue
                            break
                    else:
                        if src[j] == "\\":
                            j += 2
                            continue
                        if src[j] == '"' or src[j] == "\n":
                            break
                    j += 1
                fill(i + 1, j)
                i = j + 1
        elif c == "'":
            if d == "\\":
                j = src.find("'", i + 2)
                j = i + 3 if j < 0 else j
                fill(i + 1, j)
                i = j + 1
            elif i + 2 < n and src[i + 2] == "'":
                fill(i + 1, i + 2)
                i += 3
            else:
                i += 1
        else:
            i += 1
    return "".join(out)


def balanced(s, i, open_ch="(", close_ch=")"):
    depth = 0
    for k in range(i, len(s)):
        if s[k] == open_ch:
            depth += 1
        elif s[k] == close_ch:
            depth -= 1
            if depth == 0:
                return k
    return -1


def split_params(raw):
    parts, depth, cur = [], 0, ""
    for ch in raw:
        if ch in "<([":
            depth += 1
        elif ch in ">)]":
            depth -= 1
        if ch == "," and depth == 0:
            parts.append(cur)
            cur = ""
        else:
            cur += ch
    if cur.strip():
        parts.append(cur)
    result = []
    for p in parts:
        p = re.sub(r"\[[^\]]*\]", "", p).split("=")[0].strip()
        m = re.search(r"(.*?)(\w+)\s*$", p)
        if m:
            result.append((m.group(1).strip(), m.group(2)))
    return result


def parse_method_header(h):
    m = re.match(r"\s*((?:\[[^\]]*\]\s*)*)", h)
    attrs, rest = m.group(1), h[m.end():]
    p = rest.find("(")
    if p < 0:
        return None
    pre = rest[:p]
    nm = re.search(r"(\w+)\s*(?:<[^<>]*(?:<[^<>]*>[^<>]*)*>)?\s*$", pre)
    if not nm:
        return None
    name, prefix = nm.group(1), pre[: nm.start()]
    if name in CTRL or "=" in prefix or "(" in prefix or re.search(r"\b(new|return|await|throw|in|delegate|event)\b", prefix):
        return None
    close = balanced(rest, p)
    if close < 0:
        return None
    tail = rest[close + 1:]
    if tail.strip() and not re.match(r"\s*(where\b|:\s*(base|this)\b)", tail):
        return None
    return {"name": name, "prefix": prefix, "attrs": attrs, "params": split_params(rest[p + 1: close])}


def parse_type_header(h):
    m = re.search(r"\b(class|struct|interface|record|enum)\b(?:\s+(?:class|struct))?\s+(\w+)", h)
    if not m:
        return None
    before = h[: m.start()]
    if "(" in before or "=" in before:
        return None
    rest = h[m.end():]
    if "(" in rest.split(":")[0]:
        i = rest.find("(")
        j = balanced(rest, i)
        rest = rest[:i] + rest[j + 1:] if j >= 0 else rest[:i]
    bases = rest.split(":", 1)[1] if ":" in rest else ""
    bases = re.split(r"\bwhere\b", bases)[0]
    return m.group(2), m.group(1), bases.strip()


def scan_scopes(ctx):
    t = ctx.text
    stack = []  # (kind, obj, saved_paren, saved_stmt_start)
    paren, stmt = 0, 0
    methods, types = [], []

    def enclosing_type_name():
        for kind, obj, _, _ in reversed(stack):
            if kind == "type":
                return obj.name
        return ""

    def parent_kind():
        return stack[-1][0] if stack else "root"

    def make_method(info, start, end, body_start, has_body, expr):
        prefix_clean = re.sub(r"\b" + MODIFIERS + r"\b", "", info["prefix"]).strip()
        cls = enclosing_type_name()
        return Method(
            name=info["name"], cls=cls, start=start, end=end, body_start=body_start, prefix=info["prefix"],
            attrs=info["attrs"], params=info["params"], is_async=bool(re.search(r"\basync\b", info["prefix"])),
            ret=prefix_clean, has_body=has_body, expr_body=expr, is_ctor=(info["name"] == cls and not prefix_clean),
            parent_is_method=any(k == "method" for k, _, _, _ in stack))

    for i, ch in enumerate(t):
        if ch == "(":
            paren += 1
        elif ch == ")":
            paren = max(0, paren - 1)
        elif ch == "{":
            header = t[stmt:i]
            kind, obj = "other", None
            if "=>" not in header:
                ti = parse_type_header(header)
                if ti:
                    obj = TypeScope(ti[0], ti[1], i, len(t), ti[2])
                    types.append(obj)
                    kind = "type"
                else:
                    info = parse_method_header(header)
                    if info:
                        obj = make_method(info, i, len(t), i + 1, True, False)
                        methods.append(obj)
                        kind = "method"
            stack.append((kind, obj, paren, stmt))
            paren, stmt = 0, i + 1
        elif ch == "}":
            if stack:
                kind, obj, saved_paren, saved_stmt = stack.pop()
                if obj is not None:
                    obj.end = i + 1
                paren = saved_paren
                stmt = saved_stmt if saved_paren > 0 else i + 1
        elif ch == ";" and paren == 0:
            if parent_kind() == "type":
                header = t[stmt:i]
                head, expr = (header.split("=>", 1) + [""])[:2] if "=>" in header else (header, None)
                info = parse_method_header(head)
                if info and "=" not in info["prefix"]:
                    if expr is not None:
                        m = make_method(info, stmt, i + 1, stmt + len(head) + 2, True, True)
                    else:
                        m = make_method(info, stmt, i + 1, i, False, False)
                    methods.append(m)
            stmt = i + 1
    ctx.methods, ctx.types = methods, types


def is_test_path(path, src):
    parts = re.split(r"[\\/]", path)
    if any(re.search(r"(?i)(^|\.)tests?$|\.tests?\.|^tests?$|unittests|integrationtests", p) for p in parts[:-1]):
        return True
    return bool(re.search(r"\[(Fact|Theory|Test|TestMethod|TestCase)\b", src)) or path.endswith(("Tests.cs", "Test.cs"))


def load(path, root, exts):
    with open(path, encoding="utf-8-sig", errors="replace") as f:
        src = f.read()
    starts = [0] + [m.end() for m in re.finditer("\n", src)]
    if re.search(r"<auto-generated", src[:600]):
        return None
    ctx = FileCtx(path=path, rel=relative_display(path, root), src=src, text=blank(src),
                  line_starts=starts, is_test=is_test_path(path, src))
    scan_scopes(ctx)
    return ctx


def collect_files(paths, exts):
    files = []
    for p in paths:
        if os.path.isfile(p):
            files.append(p)
            continue
        for d, dirs, names in os.walk(p):
            dirs[:] = [x for x in dirs if x not in SKIP_DIRS]
            for n in names:
                if n.endswith(exts) and not n.endswith(SKIP_SUFFIXES):
                    files.append(os.path.join(d, n))
    return sorted(set(files))


class Scanner:
    def __init__(self, files, root, exts, rule_filter, exclude_tests):
        self.root, self.exts = root, exts
        self.rule_filter = rule_filter
        self.candidates = []
        self.ctxs = [c for c in (load(f, root, exts) for f in files) if c and not (exclude_tests and c.is_test)]
        self.index = {}
        for c in self.ctxs:
            for m in c.methods:
                self.index.setdefault(m.name, []).append(m)

    def want(self, rule):
        return not self.rule_filter or any(rule.startswith(p) for p in self.rule_filter)

    def add(self, ctx, rule, pos, note="", flags=None):
        if not self.want(rule):
            return
        m = ctx.method_at(pos)
        t = ctx.type_at(pos)
        self.candidates.append({
            "rule": rule, "title": RULES[rule][0], "category": RULES[rule][1], "file": ctx.rel,
            "line": ctx.line_of(pos), "class": t.name if t else "", "method": m.name if m else "",
            "snippet": ctx.snippet(pos), "note": note, "hint": RULES[rule][2], "test_file": ctx.is_test,
            **({"flags": flags} if flags else {})})

    def run(self):
        for c in self.ctxs:
            for det in (self.blocking, self.async_shape, self.fire_forget, self.cancellation, self.concurrency,
                        self.pool, self.resources, self.enumeration, self.lifecycle):
                det(c)
        self.candidates.sort(key=lambda x: (x["file"], x["line"], x["rule"]))
        for n, cand in enumerate(self.candidates, 1):
            cand["id"] = f"C{n:03d}"
        return self.candidates

    def each(self, ctx, pattern, flags=0):
        return re.finditer(pattern, ctx.text, flags)

    def request_like(self, ctx, pos):
        t, m = ctx.type_at(pos), ctx.method_at(pos)
        if t and re.search(r"(Controller|Middleware|Endpoint|Handler|Filter|Hub|PageModel)$|\b(ControllerBase|Controller|PageModel|Hub)\b", t.name + " " + t.bases):
            return True
        if m and m.name in ("Invoke", "InvokeAsync"):
            return True
        for mm in re.finditer(r"\.Map(?:Get|Post|Put|Delete|Patch|Group)?\s*\(", ctx.text):
            close = balanced(ctx.text, ctx.text.find("(", mm.start()))
            if mm.start() < pos < close:
                return True
        return False

    def blocking(self, ctx):
        t = ctx.text
        for m in self.each(ctx, r"(\w+)?\s*\.\s*Result\b(?!\s*\()"):
            ident = m.group(1) or ""
            meth = ctx.method_at(m.start())
            note, flags = "receiver type unresolved", None
            if meth and ident:
                before = t[meth.start: m.start()]
                if re.search(r"\bawait\s+" + re.escape(ident) + r"\b", before) or re.search(
                        r"Task\s*\.\s*When(?:All|Any)\s*\([^;]*\b" + re.escape(ident) + r"\b", before):
                    note, flags = "receiver likely completed (awaited/WhenAll earlier) - probably safe", ["likely_safe"]
            self.add(ctx, "BLK001", m.start(), note, flags)
        for m in self.each(ctx, r"(\w+)\s*\.\s*Wait\s*\("):
            ident = m.group(1)
            note = "semaphore/handle-like receiver: blocking primitive" if re.search(r"(?i)sem|gate|lock|mutex|event|handle|signal", ident) else "receiver type unresolved (Task?)"
            self.add(ctx, "BLK002", m.start(), note)
        for m in self.each(ctx, r"\bTask\s*\.\s*Wait(?:All|Any)\s*\("):
            self.add(ctx, "BLK003", m.start())
        for m in self.each(ctx, r"GetAwaiter\s*\(\s*\)\s*\.\s*GetResult\s*\("):
            self.add(ctx, "BLK004", m.start())
        for m in self.each(ctx, r"\bFile\s*\.\s*(?:ReadAllText|ReadAllBytes|ReadAllLines|WriteAllText|WriteAllBytes|WriteAllLines|AppendAllText|ReadLines)\s*\(|\.\s*ReadToEnd\s*\(\s*\)|new\s+WebClient\s*\(|\.\s*(?:DownloadString|UploadString)\s*\(|\.\s*GetResponse\s*\(\s*\)"):
            meth = ctx.method_at(m.start())
            self.add(ctx, "IO001", m.start(), "inside async method" if meth and meth.is_async else "sync method (check callers)")
        for m in self.each(ctx, r"\bThread\s*\.\s*Sleep\s*\("):
            meth = ctx.method_at(m.start())
            self.add(ctx, "IO002", m.start(), "inside async method" if meth and meth.is_async else "sync method (check callers)")
        for m in self.each(ctx, r"\.\s*(?:SaveChanges|ExecuteNonQuery|ExecuteReader|ExecuteScalar|ExecuteSqlRaw|ExecuteSqlInterpolated)\s*\("):
            meth = ctx.method_at(m.start())
            self.add(ctx, "IO003", m.start(), "inside async method" if meth and meth.is_async else "sync method (check callers)")
        for m in self.each(ctx, r"\b[Rr]equest\s*\.\s*Form\b|AllowSynchronousIO\s*=\s*true"):
            self.add(ctx, "IO004", m.start(), "Request.Form is sync-over-async unless already read" if "Form" in m.group(0) else "sync IO re-enabled")
        for m in self.each(ctx, r"\bnew\s+HttpClient\s*\("):
            meth = ctx.method_at(m.start())
            if meth and not meth.is_ctor and meth.name != "Main":
                self.add(ctx, "IO005", m.start())

    def async_shape(self, ctx):
        t = ctx.text
        for m in ctx.methods:
            if not m.has_body or not m.is_async:
                continue
            body = t[m.body_start: m.end]
            if re.fullmatch(r"\s*void\s*", m.ret) or m.ret.strip() == "void":
                sig = " ".join(x for _, x in m.params)
                handler = bool(re.search(r"EventArgs|\bsender\b", " ".join(tp for tp, _ in m.params) + " " + sig))
                self.add(ctx, "ASY001", m.start, "event-handler signature: probably legitimate if body is guarded" if handler else "not an event handler", ["event_handler"] if handler else None)
            if not re.search(r"\bawait\b", body):
                self.add(ctx, "ASY002", m.start, "no await in body")
            elif m.name != "DisposeAsync" and not m.expr_body and re.fullmatch(r"\s*return\s+await\s+[^;]*;\s*\}?\s*", body):
                self.add(ctx, "ASY003", m.start, "single 'return await' statement")
            elif m.name != "DisposeAsync" and m.expr_body and re.match(r"\s*await\b", body):
                self.add(ctx, "ASY003", m.start, "expression body is a bare await")
        for m in self.each(ctx, r"(?:(?<=[;{}])|^)\s*((?:[A-Za-z_][\w]*(?:\?)?\s*\.\s*)*[A-Za-z_]\w*Async)\s*\("):
            if ctx.method_at(m.start(1)) and self.ends_statement(ctx, m.end() - 1):
                self.add(ctx, "ASY004", m.start(1), f"result of {m.group(1).split('.')[-1].strip()}() is dropped")
        for m in self.each(ctx, r"(?:(?<=[;{}])|^)\s*(Task\s*\.\s*(?:Delay|WhenAll|WhenAny))\s*\("):
            if ctx.method_at(m.start(1)) and self.ends_statement(ctx, m.end() - 1):
                self.add(ctx, "ASY004", m.start(1), "task-returning combinator dropped")
        for m in self.each(ctx, r"Task\s*\.\s*Factory\s*\.\s*StartNew\s*\(\s*async\b|Task\s*<\s*Task\s*[<>]"):
            self.add(ctx, "ASY005", m.start())
        for m in self.each(ctx, r"\.\s*ContinueWith\s*\("):
            self.add(ctx, "ASY006", m.start())
        for m in self.each(ctx, r"\.\s*ForEach\s*\(\s*async\b|QueueUserWorkItem\s*\(\s*async\b|new\s+(?:System\.Threading\.)?Timer\s*\(\s*async\b|\.\s*Subscribe\s*\(\s*async\b|\bParallel\s*\.\s*(?:For|ForEach)\s*\((?:[^;{}]|\n){0,300}?\basync\b"):
            self.add(ctx, "ASY007", m.start())
        for m in ctx.methods:
            if not m.has_body or m.is_async or m.expr_body or not re.search(r"Task|ValueTask", m.ret):
                continue
            body = t[m.body_start: m.end]
            scope = re.search(r"\busing\s*(?:\(|var\b)", body) or re.search(r"\btry\s*\{", body)
            ret = re.search(r"\breturn\s+(?!Task\s*\.\s*(?:FromResult|CompletedTask|FromException|FromCanceled)|await\b|null)[^;]*\(", body)
            if scope and ret:
                self.add(ctx, "ASY008", m.body_start + ret.start(), "returned task escapes using/try scope")
        for m in self.each(ctx, r"new\s+TaskCompletionSource\s*(?:<[^()]*>)?\s*\("):
            close = balanced(t, m.end() - 1)
            args = t[m.end(): close]
            if "RunContinuationsAsynchronously" not in args:
                self.add(ctx, "ASY009", m.start(), "TaskContinuationOptions passed (wrong enum)" if "TaskContinuationOptions" in args else "no RunContinuationsAsynchronously")

    def ends_statement(self, ctx, open_paren):
        close = balanced(ctx.text, open_paren)
        return close > 0 and bool(re.match(r"\s*(?:\.\s*ConfigureAwait\s*\([^)]*\)\s*)?;", ctx.text[close + 1:]))

    def lambda_body(self, ctx, call_open):
        close = balanced(ctx.text, call_open)
        return ctx.text[call_open + 1: close] if close > 0 else ""

    def fire_forget(self, ctx):
        t = ctx.text
        for m in self.each(ctx, r"(?:(?<=[;{}])|^)\s*_\s*=\s*(?!await\b)([^;]*)"):
            rhs = m.group(1)
            if re.search(r"\w+Async\s*\(|Task\s*\.\s*(?:Run|Factory)", rhs):
                self.add(ctx, "FF001", m.start(), "RHS: " + " ".join(rhs.split())[:80])
        starts = []
        for m in self.each(ctx, r"(?:(?<=[;{}])|^)\s*(Task\s*\.\s*(?:Run|Factory\s*\.\s*StartNew))\s*\("):
            if self.ends_statement(ctx, m.end() - 1):
                self.add(ctx, "FF002", m.start(1), "bare statement: result dropped")
            starts.append(t.find("(", m.start(1)))
        for m in self.each(ctx, r"\b_\s*=\s*Task\s*\.\s*Run\s*\(|ThreadPool\s*\.\s*(?:Unsafe)?QueueUserWorkItem\s*\(|\bnew\s+Thread\s*\(|Task\s*\.\s*Factory\s*\.\s*StartNew\s*\("):
            kind = m.group(0)
            if not kind.startswith("_"):
                self.add(ctx, "FF003", m.start(), "request-path start" if self.request_like(ctx, m.start()) else "check lifecycle")
            starts.append(t.find("(", m.start()))
        for open_pos in set(starts):
            body = self.lambda_body(ctx, open_pos)
            meth = ctx.method_at(open_pos)
            hits = set(re.findall(r"\bHttpContext\b|\bRequest\s*\.|\bResponse\s*\.|\b_?(?:db|dbContext|context|ctx)\b", body))
            if meth:
                for tp, nm in meth.params:
                    if re.search(r"DbContext|FromServices", tp + " " + meth.attrs) and re.search(r"\b" + re.escape(nm) + r"\b", body):
                        hits.add(nm)
            if hits:
                self.add(ctx, "FF004", open_pos, "captures: " + ", ".join(sorted(h.strip() for h in hits)))

    def callee_note(self, name):
        defs = [m for m in self.index.get(name, [])]
        if not defs:
            return None, "callee not in scanned code (external): verify a token overload exists"
        if any(d.has_ct for d in defs):
            return True, f"callee '{name}' accepts a token ({defs[0].cls}.{name})"
        return False, f"callee '{name}' has NO token parameter ({defs[0].cls}.{name}): propagation breaks at its signature"

    def cancellation(self, ctx):
        t = ctx.text
        for m in ctx.methods:
            if not m.has_body:
                continue
            body = t[m.body_start: m.end]
            cts = m.ct_names
            if cts:
                for c in re.finditer(r"((?:[A-Za-z_]\w*(?:\?)?\s*\.\s*)*([A-Za-z_]\w*))\s*(?:<[^()<>]*>)?\s*\(", body):
                    callee, name = " ".join(c.group(1).split()), c.group(2)
                    if name in CTRL or name == m.name or NON_TOKEN_CALLS.search(callee):
                        continue
                    pre = body[max(0, c.start() - 12): c.start()]
                    if re.search(r"\bnew\s*$|\bnameof\s*$", pre):
                        continue
                    known, note = self.callee_note(name)
                    if not (name.endswith("Async") or known or callee.endswith("Task.Delay")):
                        continue
                    close = balanced(body, c.end() - 1)
                    args = body[c.end(): close]
                    if re.search(r"CancellationToken\s*\.\s*None|default\s*\(\s*CancellationToken\s*\)", args):
                        continue
                    if any(re.search(r"\b" + re.escape(x) + r"\b", args) for x in cts) or re.search(r"\bct\b|[Tt]oken\b", args):
                        continue
                    self.add(ctx, "CAN001", m.body_start + c.start(), f"token '{sorted(cts)[0]}' not passed to {name}(); {note}")
                for n in re.finditer(r"CancellationToken\s*\.\s*None|default\s*\(\s*CancellationToken\s*\)", body):
                    self.add(ctx, "CAN004", m.body_start + n.start(), f"None/default used while '{sorted(cts)[0]}' is in scope; document if intentional")
                for w in re.finditer(r"\bwhile\s*\(\s*true\s*\)\s*\{|\bfor\s*\(\s*;\s*;\s*\)\s*\{", body):
                    ob = body.find("{", w.start())
                    cb = balanced(body, ob, "{", "}")
                    loop = body[ob: cb]
                    if not any(re.search(r"\b" + re.escape(x) + r"\b", loop) for x in cts):
                        self.add(ctx, "CAN006", m.body_start + w.start(), "infinite loop never references " + sorted(cts)[0])
            if re.search(r"Controller|PageModel", m.cls + " " + (ctx.type_at(m.start).bases if ctx.type_at(m.start) else "")) and m.is_async \
                    and re.search(r"\bpublic\b", m.prefix) and not m.has_ct and re.search(r"\bawait\b[^;]*\w+Async\s*\(", body):
                self.add(ctx, "CAN002", m.start, "controller action awaits async work but has no CancellationToken parameter")
        for m in self.each(ctx, r"\.Map(?:Get|Post|Put|Delete|Patch)\s*\(\s*\"[^\"]*\"\s*,\s*(?:static\s+)?async\s*\(([^)]*)\)\s*=>"):
            if "CancellationToken" not in m.group(1):
                self.add(ctx, "CAN002", m.start(), "minimal API async handler without CancellationToken parameter")
        for m in self.each(ctx, r"new\s+CancellationTokenSource\s*\(|CancellationTokenSource\s*\.\s*CreateLinkedTokenSource\s*\("):
            stmt_start = max(t.rfind(";", 0, m.start()), t.rfind("{", 0, m.start()), t.rfind("}", 0, m.start())) + 1
            stmt = t[stmt_start: m.start()]
            meth = ctx.method_at(m.start())
            var = re.search(r"(\w+)\s*=\s*$", stmt.strip() + " ")
            if re.search(r"\busing\b", stmt) or re.search(r"\bnew\s*$", stmt) and False:
                continue
            scope = t[meth.start: meth.end] if meth else (t[ctx.type_at(m.start()).start: ctx.type_at(m.start()).end] if ctx.type_at(m.start()) else t)
            if var and re.search(r"\b" + re.escape(var.group(1)) + r"\s*\.\s*Dispose(?:Async)?\s*\(|using\s*\(\s*" + re.escape(var.group(1)), scope):
                continue
            if re.search(r"\(\s*$", stmt.strip()) or re.search(r"\bnew\s+\w+\s*\([^)]*$", stmt):
                continue
            self.add(ctx, "CAN003", m.start(), "created in method" if meth else "field/property initializer")
        for m in self.each(ctx, r"\bcatch\s*(\(([^)]*)\))?\s*(when\s*\([^)]*\))?\s*\{"):
            typ = (m.group(2) or "").strip()
            if typ and not re.match(r"Exception\b", typ):
                continue
            if m.group(3) and "OperationCanceled" in m.group(3):
                continue
            ob = m.end() - 1
            cb = balanced(t, ob, "{", "}")
            if re.search(r"\bthrow\b", t[ob: cb]):
                continue
            tries = [x.start() for x in re.finditer(r"\btry\s*\{", t[: m.start()])]
            if not tries:
                continue
            block = t[tries[-1]: m.start()]
            if re.search(r"\bawait\b", block) and not re.search(r"catch\s*\(\s*(?:System\.)?(?:OperationCanceledException|TaskCanceledException)", block):
                self.add(ctx, "CAN005", m.start(), "catch-all around await without cancellation handling")

    def concurrency(self, ctx):
        t = ctx.text
        for m in self.each(ctx, r"Task\s*\.\s*WhenAll\s*\("):
            close = balanced(t, m.end() - 1)
            args = t[m.end(): close]
            meth = ctx.method_at(m.start())
            body = t[meth.start: meth.end] if meth else t
            ident = re.fullmatch(r"\s*(\w+)\s*", args)
            fanout = ".Select(" in args or bool(ident and re.search(r"\b" + ident.group(1) + r"\s*=\s*[^;]*\.Select\s*\(", body))
            if fanout and not re.search(r"SemaphoreSlim|ForEachAsync|\.Chunk\s*\(|MaxDegree|RateLimit|Throttl|Channel", body):
                self.add(ctx, "CON001", m.start(), "WhenAll over a Select with no visible bound")
        for meth in ctx.methods:
            if not (meth.has_body and meth.is_async):
                continue
            body = t[meth.body_start: meth.end]
            runs, last_end = [], -1
            for a in re.finditer(r"(?:var|[\w<>\[\],\.\?]+)\s+(\w+)\s*=\s*await\s+([^;]+);", body):
                if runs and body[last_end: a.start()].strip() == "":
                    runs[-1].append(a)
                else:
                    runs.append([a])
                last_end = a.end()
            for run in runs:
                if len(run) < 2:
                    continue
                calls = [(a.group(1), a.group(2)) for a in run]
                if any(c[1].lstrip().startswith("Task.") for c in calls):
                    continue
                if any(WRITE_VERB.match(re.sub(r"^.*\.", "", re.split(r"\(", c[1])[0].strip())) for c in calls[:-1]):
                    continue
                vars_ = [c[0] for c in calls]
                dependent = any(re.search(r"\b" + re.escape(v) + r"\b", calls[j][1]) for j in range(1, len(calls)) for v in vars_[:j])
                receivers = [re.split(r"[.(]", c[1].strip())[0] for c in calls]
                shared_db = any(DB_RECEIVER.search(r) and receivers.count(r) > 1 for r in receivers)
                if not dependent and not shared_db:
                    lines = ", ".join(str(ctx.line_of(meth.body_start + a.start())) for a in run)
                    self.add(ctx, "CON002", meth.body_start + run[0].start(), f"{len(run)} consecutive independent-looking awaits (lines {lines}); verify independence, shared DbContext, rate limits")
        for m in self.each(ctx, r"(\w+)\s*\.\s*WaitAsync\s*\("):
            sem = m.group(1)
            meth = ctx.method_at(m.start())
            body = t[meth.start: meth.end] if meth else ""
            if not re.search(r"finally\s*\{[^}]*\b" + re.escape(sem) + r"\s*\.\s*Release\s*\(", body):
                self.add(ctx, "CON003", m.start(), f"{sem}.WaitAsync without Release() in a finally block")
            elif re.search(r"try\s*\{\s*await\s+" + re.escape(sem) + r"\s*\.\s*WaitAsync\s*\(", body):
                self.add(ctx, "CON003", m.start(), f"{sem}.WaitAsync is inside the try whose finally releases: a cancelled wait releases a permit it never took")
        for m in self.each(ctx, r"(\w+)\s*\.\s*Wait\s*\(\s*\)"):
            meth = ctx.method_at(m.start())
            if meth and meth.is_async and re.search(r"(?i)sem|gate|lock", m.group(1)):
                self.add(ctx, "CON003", m.start(), "synchronous Wait() on semaphore in async method")
        for m in self.each(ctx, r"\bnew\s+SemaphoreSlim\s*\("):
            meth = ctx.method_at(m.start())
            if meth and not meth.is_ctor:
                self.add(ctx, "CON003", m.start(), "semaphore created per call inside a method protects nothing")
        for m in self.each(ctx, r"\block\s*\("):
            close = balanced(t, m.end() - 1)
            ob = t.find("{", close)
            if ob < 0 or t[close + 1: ob].strip():
                continue
            cb = balanced(t, ob, "{", "}")
            body = t[ob: cb]
            bad = re.search(r"\w+Async\s*\(|\.\s*Result\b|\.\s*Wait\s*\(|GetResult\s*\(", body)
            if bad:
                self.add(ctx, "CON004", m.start(), f"lock body contains {bad.group(0).strip()}")
        for meth in ctx.methods:
            if meth.has_body and meth.is_async:
                body = t[meth.body_start: meth.end]
                mm = re.search(r"\bMonitor\s*\.\s*Enter\s*\(|\.\s*WaitOne\s*\(|\bnew\s+Mutex\s*\(", body)
                if mm and re.search(r"\bawait\b", body):
                    self.add(ctx, "CON005", meth.body_start + mm.start(), "thread-affine primitive in a method that awaits")
        for m in self.each(ctx, r"\bParallel\s*\.\s*(?:For|ForEach)\s*\("):
            close = balanced(t, m.end() - 1)
            body = t[m.end(): close]
            if re.search(r"\.\s*Wait\s*\(|\.\s*Result\b|GetResult\s*\(|\w+Async\s*\(", body):
                self.add(ctx, "CON006", m.start(), "I/O or blocking inside Parallel.For/ForEach body")
        for m in self.each(ctx, r"\bstatic\s+(?:readonly\s+)?(?:System\.Collections\.Generic\.)?(?:Dictionary|List|HashSet|Queue|Stack|SortedDictionary)\s*<"):
            if not ctx.method_at(m.start()):
                self.add(ctx, "CON007", m.start(), "static mutable collection: verify concurrent writers")
        for m in self.each(ctx, r"\.\s*GetOrAdd\s*\("):
            close = balanced(t, m.end() - 1)
            if re.search(r"\w+Async\s*\(|\.\s*Result\b|\.\s*Wait\s*\(|GetResult\s*\(", t[m.end(): close]):
                self.add(ctx, "CON008", m.start())
        for m in self.each(ctx, r"Task\s*\.\s*WhenAny\s*\("):
            self.add(ctx, "CON009", m.start())

    def pool(self, ctx):
        t = ctx.text
        for m in self.each(ctx, r"(?:\bawait\s+|\breturn\s+)Task\s*\.\s*Run\s*\("):
            close = balanced(t, m.end() - 1)
            body = t[m.end(): close]
            rl = self.request_like(ctx, m.start())
            self.add(ctx, "POOL001", m.start(), ("request-path context; " if rl else "") + ("sync-over-async inside" if re.search(r"\.\s*Result\b|\.\s*Wait\s*\(|GetResult", body) else "check whether work is CPU-bound and bounded"))
        for m in self.each(ctx, r"Task\s*\.\s*Run\s*\(\s*\(\s*\)\s*=>\s*([^;{()]+)\)"):
            self.add(ctx, "POOL002", m.start(), "lambda body: " + m.group(1).strip()[:50])
        for m in self.each(ctx, r"StartNew\s*\("):
            close = balanced(t, m.end() - 1)
            args = t[m.end(): close]
            if "LongRunning" in args and re.search(r"\basync\b", args):
                self.add(ctx, "POOL004", m.start())
        for m in self.each(ctx, r"Task\s*\.\s*(?:Run|Factory\s*\.\s*StartNew)\s*\(\s*(?:this\s*\.\s*)?(\w+)\s*[,)]"):
            target = [x for x in ctx.methods if x.name == m.group(1) and x.has_body]
            if target and re.search(r"GetConsumingEnumerable|while\s*\(\s*true\s*\)", t[target[0].body_start: target[0].end]) and not re.search(r"\bawait\b", t[target[0].body_start: target[0].end]):
                self.add(ctx, "POOL005", m.start(), f"{m.group(1)}() blocks in a loop on a pool thread")

    def resources(self, ctx):
        t = ctx.text
        for m in self.each(ctx, r"\busing\s*(?:\(\s*)?(?:var|[\w<>\.\?]+)\s+\w+\s*=\s*await\b"):
            if t[max(0, m.start() - 6): m.start()].strip().endswith("await"):
                continue
            self.add(ctx, "RES001", m.start(), "initializer is awaited; if the type is IAsyncDisposable use 'await using'")
        for m in self.each(ctx, r"\busing\s*(?:\(\s*)?(?:var\s+)?\w+\s*=\s*new\s+(?:StreamWriter|Utf8JsonWriter|BinaryWriter)\s*\("):
            if t[max(0, m.start() - 6): m.start()].strip().endswith("await"):
                continue
            meth = ctx.method_at(m.start())
            if meth and (meth.is_async or re.search(r"=>\s*$", t[max(0, m.start() - 20): m.start()]) or re.search(r"\basync\b", t[max(0, m.start() - 200): m.start()])):
                self.add(ctx, "RES002", m.start(), "sync Dispose flushes synchronously; use await using or FlushAsync first")
        for ty in ctx.types:
            if "IAsyncDisposable" not in ty.bases:
                continue
            for meth in ctx.methods:
                if meth.name != "DisposeAsync" or not (ty.start <= meth.start < ty.end):
                    continue
                body = t[meth.body_start: meth.end] if meth.has_body else ""
                if re.search(r"\bvoid\b", meth.ret):
                    self.add(ctx, "RES003", meth.start, "async void DisposeAsync cannot be awaited and crashes on failure")
                elif re.fullmatch(r"\s*Task\s*", meth.ret):
                    self.add(ctx, "RES003", meth.start, "DisposeAsync must return ValueTask")
                elif re.search(r"\.\s*Dispose\s*\(\s*\)", body) and not re.search(r"DisposeAsync\s*\(", body):
                    self.add(ctx, "RES003", meth.start, "DisposeAsync disposes members synchronously (no DisposeAsync call)")
                elif re.search(r"\.\s*Result\b|\.\s*Wait\s*\(|GetResult\s*\(", body):
                    self.add(ctx, "RES003", meth.start, "blocking wait inside DisposeAsync")

    def enumeration(self, ctx):
        t = ctx.text
        for m in ctx.methods:
            if "IAsyncEnumerable" in m.ret and m.has_ct and m.is_async and m.has_body and re.search(r"\byield\b", t[m.body_start: m.end]):
                if "EnumeratorCancellation" not in ctx.src[max(0, m.start - 300): m.body_start]:
                    self.add(ctx, "ENU001", m.start, "token parameter lacks [EnumeratorCancellation]")
        for m in self.each(ctx, r"\bforeach\s*\("):
            if t[max(0, m.start() - 8): m.start()].strip().endswith("await"):
                continue
            close = balanced(t, m.end() - 1)
            if re.search(r"\bin\b[^;]*(?:AsAsyncEnumerable\s*\(|\.\s*Result\b)", t[m.end(): close]):
                self.add(ctx, "ENU002", m.start())
        for m in self.each(ctx, r"\bawait\s+foreach\s*\("):
            close = balanced(t, m.end() - 1)
            head = t[m.end(): close]
            meth = ctx.method_at(m.start())
            if meth and meth.has_ct and "WithCancellation" not in head and not any(re.search(r"\b" + re.escape(x) + r"\b", head) for x in meth.ct_names):
                self.add(ctx, "ENU004", m.start(), f"token '{sorted(meth.ct_names)[0]}' not applied to enumeration")
        for m in self.each(ctx, r"\(\s*await\s+[^;]*?ToListAsync\s*\([^)]*\)\s*\)\s*\.\s*(?:Count\b|Any\s*\(|First|Single|Where\s*\(|Select\s*\()"):
            self.add(ctx, "ENU003", m.start(), "filtering/counting after materialization")
        for m in self.each(ctx, r"(\w+)\s*=\s*await\s+[^;]*?ToListAsync\s*\([^)]*\)\s*;"):
            meth = ctx.method_at(m.start())
            rest = t[m.end(): meth.end] if meth else ""
            if re.search(r"\b" + re.escape(m.group(1)) + r"\s*\.\s*(?:Count\s*\(|Any\s*\(|Where\s*\(|FirstOrDefault\s*\(|First\s*\()", rest):
                self.add(ctx, "ENU003", m.start(), f"'{m.group(1)}' is materialized then filtered/counted in memory")

    def lifecycle(self, ctx):
        t = ctx.text
        for meth in ctx.methods:
            if meth.name == "ExecuteAsync" and meth.has_body and meth.has_ct:
                body = t[meth.body_start: meth.end]
                if not re.search(r"\bawait\b", body):
                    self.add(ctx, "LIFE002", meth.start, "ExecuteAsync has no await: runs synchronously and delays host start")
                for w in re.finditer(r"\bwhile\s*\([^)]*\)\s*\{", body):
                    ob = body.find("{", w.start())
                    loop = body[ob: balanced(body, ob, "{", "}")]
                    if not re.search(r"\btry\s*\{", loop) and re.search(r"\bawait\b", loop):
                        self.add(ctx, "LIFE002", meth.body_start + w.start(), "loop without per-iteration try/catch: one exception stops the host (.NET 6+ default)")
        for meth in ctx.methods:
            if meth.is_ctor and meth.has_body:
                for b in re.finditer(r"\.\s*Result\b(?!\s*\()|\.\s*Wait\s*\(|GetAwaiter\s*\(\s*\)\s*\.\s*GetResult\s*\(", t[meth.body_start: meth.end]):
                    self.add(ctx, "LIFE005", meth.body_start + b.start(), "blocks inside a constructor (DI resolution runs it on the request path)")
        for m in self.each(ctx, r"\bAsyncLocal\s*<"):
            self.add(ctx, "LIFE006", m.start())
        for m in self.each(ctx, r"(?:\bStreamReader\s*\(\s*[\w.]*\b[Rr]equest\s*\.\s*Body\b|\b[Rr]equest\s*\.\s*Body\s*\.\s*CopyTo(?:Async)?\s*\(\s*(?:new\s+)?\w*[Mm]emory)"):
            self.add(ctx, "IO006", m.start())
        for m in self.each(ctx, r"\bWindowsIdentity\s*\.\s*RunImpersonated\s*\("):
            close = balanced(t, t.find("(", m.start()))
            if re.search(r"\basync\b|\bTask\b", t[m.start(): close]):
                self.add(ctx, "RES004", m.start())
        for m in self.each(ctx, r"(?:\b_\w+|\bthis\s*\.\s*\w+)\s*=\s*\w*[aA]ccessor\s*(?:\?)?\s*\.\s*HttpContext\b"):
            meth = ctx.method_at(m.start())
            if meth is None or meth.is_ctor:
                self.add(ctx, "LIFE003", m.start())
        for meth in ctx.methods:
            if not meth.has_body:
                continue
            body = t[meth.body_start: meth.end]
            w = re.search(r"Response\s*\.\s*(?:Body\s*\.\s*)?WriteAsync\s*\(|\bawait\s+_?next\s*\(", body)
            if w:
                h = re.search(r"Response\s*\.\s*Headers\s*(?:\[[^\]]*\]\s*=|\.\s*Add\s*\()", body[w.end():])
                if h and "HasStarted" not in body and "OnStarting" not in body:
                    self.add(ctx, "LIFE004", meth.body_start + w.end() + h.start(), "header set after a response write / next()")


def scan_di(ctxs):
    out = []
    pat = re.compile(r"\.\s*(AddScoped|AddSingleton|AddTransient|TryAddScoped|TryAddSingleton|TryAddTransient|AddHostedService|AddDbContext|AddDbContextPool|AddDbContextFactory|AddHttpClient|AddMemoryCache)\s*(?:<([^>]*)>)?\s*\(")
    for c in ctxs:
        for m in pat.finditer(c.text):
            out.append({"file": c.rel, "line": c.line_of(m.start()), "registration": m.group(1), "types": " ".join((m.group(2) or "").split())})
    return out


def render_md(result):
    lines = ["# Scanner candidates (UNVERIFIED)", "", f"Files scanned: {result['files_scanned']}  |  Candidates: {len(result['candidates'])}", "",
             "| Rule | Count | Meaning |", "|---|---|---|"]
    for r, n in sorted(result["counts"].items()):
        lines.append(f"| {r} | {n} | {RULES[r][0]} |")
    lines += ["", "| ID | Rule | File:Line | Method | Note |", "|---|---|---|---|---|"]
    for c in result["candidates"]:
        meth = (c["class"] + "." if c["class"] else "") + (c["method"] or "<top-level>")
        lines.append(f"| {c['id']} | {c['rule']} | `{c['file']}:{c['line']}` | {meth} | {c['note'] or c['snippet'][:70]} |")
    if result.get("di"):
        lines += ["", "## DI registrations", "", "| File:Line | Registration | Types |", "|---|---|---|"]
        lines += [f"| `{d['file']}:{d['line']}` | {d['registration']} | {d['types']} |" for d in result["di"]]
    return "\n".join(lines)


def main(argv=None):
    ap = argparse.ArgumentParser(description="Async/await candidate discovery for C# code (discovery only; verify by tracing).")
    ap.add_argument("paths", nargs="*", help="files or directories")
    ap.add_argument("--root", default=os.getcwd(), help="base for relative paths in output")
    ap.add_argument("--format", choices=["json", "md"], default="json")
    ap.add_argument("--rules", default="", help="comma-separated rule IDs or prefixes (e.g. BLK,CAN001)")
    ap.add_argument("--exclude-tests", action="store_true")
    ap.add_argument("--ext", default=".cs", help="comma-separated file extensions to scan (default .cs)")
    ap.add_argument("--di", action="store_true", help="also list DI registrations")
    ap.add_argument("--list-rules", action="store_true")
    a = ap.parse_args(argv)
    if a.list_rules:
        for r, (title, cat, hint) in RULES.items():
            print(f"{r}\t{cat}\t{title}")
        return 0
    if not a.paths:
        ap.error("at least one path is required")
    for p in a.paths:
        if not os.path.exists(p):
            print(f"error: path not found: {p}", file=sys.stderr)
            return 2
    exts = tuple(x.strip() for x in a.ext.split(",") if x.strip())
    files = collect_files(a.paths, exts)
    unknown = [r for r in (x.strip() for x in a.rules.split(",") if x.strip()) if not any(k.startswith(r) for k in RULES)]
    if unknown:
        print(f"error: unknown rule filter(s): {', '.join(unknown)}", file=sys.stderr)
        return 2
    sc = Scanner(files, a.root, exts, [x.strip() for x in a.rules.split(",") if x.strip()], a.exclude_tests)
    cands = sc.run()
    counts = {}
    for c in cands:
        counts[c["rule"]] = counts.get(c["rule"], 0) + 1
    result = {"tool": "scan-antipatterns", "verified": False, "files_scanned": len(sc.ctxs), "counts": counts, "candidates": cands}
    if a.di:
        result["di"] = scan_di(sc.ctxs)
    print(render_md(result) if a.format == "md" else json.dumps(result, indent=2))
    return 0


if __name__ == "__main__":
    sys.exit(main())
