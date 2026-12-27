Scripts for a Mac, from the review of PR 122. Run each with CRuby 4.0.10 (`ruby --disable-gems F`) and Boule (`boule run F`, the published build) and compare:
leak, sel, own, reb, fds, data, reopen, perf; `usr1.rb ruby --disable-gems` and `usr1.rb /path/to/boule`; `exitf.rb` the same way (prints what arrives when the program ends).
On Linux Boule gives the same as CRuby in leak, sel, usr1, fds, data, exitf, reb. In own.rb CRuby differs in "close while write" and the two "trap close" lines, which is known.
fds: the first line has to be 0. data: only "true". reopen: no "BBBBBBBBBB" and no EBADF. leak: `late: {}`.
