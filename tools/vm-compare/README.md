# Boule against CRuby, JRuby and TruffleRuby

Measures speed, start-up and ruby/spec. `setup.sh DIR` downloads the programs. `engines.json` names each implementation:
`{"yjit": {"cmd": ["/path/ruby", "--yjit"], "env": {}, "seconds": 1}}`; `seconds` multiplies the time per benchmark.

- `bench.py engines.json out.jsonl --bench DIR/ruby-bench-... --repo BOULE --lib DIR/gems/a/lib:DIR/gems/b/lib` runs each benchmark of `bench/*.rb`, `threads.rb` and 26 programs of
  ruby-bench in a process of its own, for `--seconds` (`--programs` times as long for ruby-bench). `steady` is the median of the last 40% of that time, `warm` the seconds until a round was within 10% of it.
  A stopped run goes on where it was.
- `settle.py` (same arguments, plus the file of bench.py) runs again, for longer, what had not finished warming up. Needed: YJIT and ZJIT compile a block only after about 30 calls, which slow benchmarks
  do not reach in a few seconds. `--plan` shows what and how long.
- `report.py out.jsonl` makes the tables.
- `startup.py engines.json out.json` times whole processes.
- `spec.py engines.json ENGINE out.json --spec DIR --repo BOULE` runs ruby/spec, `spec.py --report cruby.json other.json...` compares. The denominator is what CRuby passes, as in `test/spec/run.py`.
