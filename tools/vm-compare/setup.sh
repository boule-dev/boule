#!/bin/sh
# Downloads ruby-bench, ruby/spec and the pure Ruby gems that the benchmarks use, into the directory $1.
set -eu
mkdir -p "$1/gems" && cd "$1"
get() { curl -sSfL "$1" | tar xz; }
get https://codeload.github.com/ruby/ruby-bench/tar.gz/ad736c2140ac3baa10b7fab4ed18f760f27a47d9
get https://codeload.github.com/ruby/spec/tar.gz/b53ba1e221b8cfeb047f15ef0e6f2bf58a149364
for g in liquid-5.4.0 base64-0.3.0 erubi-1.13.1 mail-2.7.1 mini_mime-1.1.5 net-smtp-0.2.1 net-protocol-0.2.2 timeout-0.4.3 chunky_png-1.4.0 tinygql-0.3.1 rubyboy-1.7.1 hexapdf-0.16.0 cmdparse-3.0.7 geom2d-0.4.1 victor-0.3.4; do
  mkdir -p gems/$g; curl -sSfL https://rubygems.org/downloads/$g.gem | tar xOf - data.tar.gz | tar xz -C gems/$g
done
curl -sSfL https://codeload.github.com/Shopify/liquid/tar.gz/refs/tags/v5.4.0 | tar xz -C gems liquid-5.4.0/performance
