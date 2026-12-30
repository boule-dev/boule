# In place of the C extension of the gem bootsnap, which each new Rails app loads. The gem requires it in every Ruby but JRuby, but only uses it in CRuby and
# TruffleRuby, where it caches compiled files and what is in $LOAD_PATH. Boule has caches of its own for both.
