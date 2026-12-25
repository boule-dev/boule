"""Minimal Debug Adapter Protocol client: the protocol VS Code speaks to a debugger."""
import json, queue, subprocess, threading, sys
class Dap:
    def __init__(s, adapter, log=False):
        s.p = subprocess.Popen(adapter, stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL); s.seq = 0; s.q = queue.Queue(); s.ev = []; s.out = ""; s.log = log
        threading.Thread(target=s.read, daemon=True).start()
    def read(s):
        while True:
            n = 0
            while (l := s.p.stdout.readline().strip()):
                if l.lower().startswith(b"content-length:"): n = int(l.split(b":")[1])
            if not n: s.q.put(None); return
            m = json.loads(s.p.stdout.read(n))
            if s.log: print("<<", json.dumps(m)[:300], file=sys.stderr)
            s.q.put(m)
    def take(s, timeout=20):
        m = s.q.get(timeout=timeout)
        if m is None: raise EOFError
        if m["type"] == "event" and m["event"] == "output": s.out += m["body"].get("output", "") if m["body"].get("category") == "stdout" else ""
        return m
    def req(s, cmd, **a):
        s.seq += 1; me = s.seq; b = json.dumps({"seq": me, "type": "request", "command": cmd, "arguments": a}).encode()
        s.p.stdin.write(b"Content-Length: %d\r\n\r\n" % len(b) + b); s.p.stdin.flush()
        while True:
            m = s.take()
            if m["type"] == "response" and m["request_seq"] == me: return m
            s.ev.append(m)
    def wait(s, *names):
        for i, m in enumerate(s.ev):
            if m["type"] == "event" and m["event"] in names: s.ev = s.ev[i+1:]; return m
        s.ev = []
        while True:
            m = s.take()
            if m["type"] == "event" and m["event"] in names: return m
    def start(s, program, args, cwd, bps, exceptions=(), just_my_code=True):
        s.req("initialize", clientID="t", adapterID="coreclr", linesStartAt1=True, columnsStartAt1=True, pathFormat="path")
        r = s.req("launch", program=program, args=args, cwd=cwd, stopAtEntry=False, justMyCode=just_my_code, env={})
        if not r["success"]: print("launch failed", r)
        s.wait("initialized") if not any(e.get("event") == "initialized" for e in s.ev) else None
        s.bp = {f: s.req("setBreakpoints", source={"path": f}, breakpoints=b)["body"]["breakpoints"] for f, b in bps.items()}
        s.req("setExceptionBreakpoints", filters=list(exceptions)); s.req("configurationDone")
    def where(s, ev):
        s.t = ev["body"]["threadId"]; return s.req("stackTrace", threadId=s.t, startFrame=0, levels=30)["body"]["stackFrames"]
    def variables(s, frame):
        o = {}
        for sc in s.req("scopes", frameId=frame["id"])["body"]["scopes"]:
            for v in s.req("variables", variablesReference=sc["variablesReference"])["body"]["variables"]: o[v["name"]] = v
        return o
