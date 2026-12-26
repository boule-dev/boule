#!/usr/bin/env python3
"""Drives a real .NET debugger through a Ruby program: breakpoints, stepping, values, Fibers and uncaught errors.

Needs netcoredbg (https://github.com/Samsung/netcoredbg). Set NETCOREDBG to its path, and BOULE to a published build:
stepping into a method only lands in Ruby code when Boule's own symbols are absent.
"""
import os, pathlib, re, sys
HERE = pathlib.Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent))
from common import BOULE
from dap import Dap

program, *prefix = BOULE
adapter = [os.environ.get("NETCOREDBG", "netcoredbg"), "--interpreter=vscode"]
APP, CART = str(HERE / "app.rb"), str(HERE / "cart.rb"); failed = 0

def check(what, got, want):
    global failed
    ok = got == want; failed += not ok
    print("ok  " if ok else "FAIL", what, "" if ok else f"\n       want {want}\n       got  {got}")

def session(breakpoints, exceptions=()):
    d = Dap(adapter)
    d.start(os.path.abspath(program) if os.path.exists(program) else program, [*prefix, "--debug", APP], str(HERE), breakpoints, exceptions)
    return d

def ruby(frames):
    """Ruby frames only: method name and line."""
    return [(f["name"].split(".", 1)[1].split("(Value")[0].removesuffix("()"), f["line"]) for f in frames if (f.get("source") or {}).get("name", "").endswith(".rb")]

def value(d, frame, expression):
    r = d.req("evaluate", expression=expression, frameId=frame["id"], context="watch")
    return r["body"]["result"] if r["success"] else r.get("message")

def step(d, how):
    d.req(how, threadId=d.t); return ruby(d.where(d.wait("stopped")))[0]

d = session({CART: [{"line": 7}]})
f = d.where(d.wait("stopped", "terminated"))
check("breakpoint in a required file", ruby(f), [("Cart#add", 7), ("block in <main>", 6), ("<main>", 5)])
check("arguments", (value(d, f[0], "name.Inspect"), value(d, f[0], "price.Inspect")), ('"\\"tea\\""', '"10"'))
check("self", re.sub("0x[0-9a-f]{16}", "0x", value(d, f[0], "self.Inspect")), '"#<Cart:0x @items=[]>"')
check("step over", step(d, "next"), ("Cart#add", 8))
f = d.where({"body": {"threadId": d.t}}); check("local after assignment", value(d, f[0], "total.Inspect"), '"20"')
check("step out", step(d, "stepOut"), ("block in <main>", 6))
d.req("disconnect", terminateDebuggee=True)

d = session({APP: [{"line": 6, "condition": 'price.Inspect == "25"'}, {"line": 14}]})
f = d.where(d.wait("stopped", "terminated"))
check("conditional breakpoint", (ruby(f)[0], value(d, f[0], "price.Inspect")), (("block in <main>", 6), '"25"'))
check("captured variable", value(d, f[0], "this.e.v_sum.Inspect"), '"20"')
check("step into", step(d, "stepIn"), ("Cart#add", 6))
d.req("continue", threadId=d.t); f = d.where(d.wait("stopped", "terminated"))
check("breakpoint in a Fiber", (ruby(f)[0], value(d, f[0], "square.Inspect")), (("block (2 levels) in <main> (fiber)", 14), '"0"'))
d.req("continue", threadId=d.t); f = d.where(d.wait("stopped", "terminated"))
check("and after it resumes", (ruby(f)[0], value(d, f[0], "square.Inspect")), (("block (2 levels) in <main> (fiber)", 14), '"1"'))
check("output so far", d.out, "70\n")
d.req("disconnect", terminateDebuggee=True)

d = session({}, ["user-unhandled"])
f = d.where(d.wait("stopped", "terminated"))
check("stops at the uncaught error, not the rescued one", ruby(f), [("Cart#fail_with", 13), ("<main>", 24)])
check("output before it", d.out, "70\n1\nhandled\n")
d.req("disconnect", terminateDebuggee=True)
sys.exit(1 if failed else 0)
