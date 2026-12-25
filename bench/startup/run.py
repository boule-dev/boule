#!/usr/bin/env python3
"""Whole-process start-up time. usage: run.py  (set BOULE / RUBY as in test/common.py; BOULE_CACHE enables the compile cache)"""
import pathlib, statistics, subprocess, sys, time
HERE = pathlib.Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent.parent / "test"))
from common import ARTIFACTS, BOULE, RUBY

# 400 classes re-opened, 400 methods, 1200 blocks: shows per-method compile cost that small scripts hide
big = ARTIFACTS / "startup_large.rb"; big.parent.mkdir(exist_ok=True)
big.write_text("".join(f"class Big{i%40}\n  def m{i}(a, b = 2, *r, k: 1)\n    x = a + b\n    r.each {{ |z| x += z if z > {i} }}\n    begin; h = {{ a: x, b: [a, b, k] }}; h[:a] > 3 ? h.map {{ |q, w| \"#{{q}}=#{{w}}\" }}.join(\",\") : nil\n    rescue ArgumentError => e then e.message; end\n  end\nend\n" for i in range(400)) + "puts Big0.new.m0(1), Big1.new.m1(2, 3, 9)\n")

for script in (HERE / "one_line.rb", HERE / "small.rb", big):
    for label, cmd in (("ruby", RUBY), ("boule", BOULE)):
        subprocess.run(cmd + [str(script)], stdout=subprocess.DEVNULL, check=True); t = []
        for _ in range(15):
            a = time.perf_counter(); subprocess.run(cmd + [str(script)], stdout=subprocess.DEVNULL, check=True); t.append((time.perf_counter() - a) * 1000)
        print(f"{script.name:20} {label:6} min {min(t):7.1f}  median {statistics.median(t):7.1f} ms")
