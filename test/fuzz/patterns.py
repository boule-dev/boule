import random,sys

def generate(seed,n):
    """Returns a Ruby program that matches n random patterns against 12 random strings and prints byte offsets."""
    global N
    random.seed(seed); N=n; out=[]
    emit(out.append)
    return "\n".join(out)+"\n"

A=["a","b","c","ab","é","台","😀","1","_"," ","\\n","."]; C=["\\d","\\w","\\s","\\h","\\W","\\D","\\S","[ab]","[^a]","[a-c&&[^b]]","[[:alpha:]]","[^[:space:]]","[[:upper:]a]","\\p{Alpha}","\\p{^Lower}","[é-ü]","[\\w&&[^\\d]]","\\R","[a\\-c]","[a-c-b]","[-a]","[a-]","[]b]","[b[-1]-2]","[a-[bc]]","\\x61","[\\u{61 62}]","\\u{61 e9}","(?u:\\w)","(?a:[[:alpha:]])","\\X","\\p{L}","\\p{Hiragana}","\\P{Upper}"]
Z=["^","$","\\A","\\z","\\Z","\\b","\\B","\\G"]; Q=["*","+","?","*?","+?","??","*+","++","?+","{2}","{1,2}","{0,2}?","{,2}","{2,}","{2}?","{0}"]
def atom(d,st):
    r=random.random()
    if r<.42: return random.choice(A)
    if r<.6: return random.choice(C)
    if r<.68: return random.choice(Z)
    if d<=0: return random.choice(A)
    if r<.80: st[0]+=1; return "("+alt(d-1,st)+")"
    if r<.85: return "(?:"+alt(d-1,st)+")"
    if r<.88: return "(?=%s)"%alt(d-1,st)
    if r<.91: return "(?!%s)"%alt(d-1,st)
    if r<.93: return "(?>%s)"%alt(d-1,st)
    if r<.945: return random.choice(["(?<=","(?<!"])+random.choice(["a","ab|c","é","\\w","a|b","^"])+")"
    if r<.955: return "(?i:%s)"%alt(d-1,st)
    if r<.965: return "(?m:%s)"%alt(d-1,st)
    if r<.97: return "\\K"
    if r<.975: return "(?~%s)"%random.choice(["a","ab","b1"])
    if r<.98 and st[0]: return "(?(%d)%s|%s)"%(random.randint(1,st[0]),random.choice(A),random.choice(A))
    if st[0]: return "\\%d"%random.randint(1,st[0])
    return "a"
def cat(d,st):
    o=""
    for _ in range(random.randint(1,4)):
        a=atom(d,st); 
        if a not in Z and a!="\\K" and random.random()<.35:
            if len(a)>1 and a[0] not in "([\\": a="(?:%s)"%a
            a+=random.choice(Q)
        o+=a
    return o
def alt(d,st): return "|".join(cat(d,st) for _ in range(random.choice([1,1,1,2,3])))
SU=["a","b","c","A","B","é","É","台","😀","1","2","_"," ","\n","ab"]
def q(s): return '"'+s.replace("\\","\\\\").replace('"','\\"').replace("\n","\\n").replace("#","\\#")+'"'
def emit(put):
    put("P = [")
    for _ in range(N): put(q(alt(2,[0]))+",")
    put("]\nS = [")
    for i in range(12): put(q("".join(random.choice(SU if i%2 else ["a","b","c","A","B","1","_"," ","\n","ab"]) for _ in range(random.randint(0,12))))+",")
    put("""]
Regexp.timeout = 2 if RUBY_ENGINE == "ruby"
P.each_with_index { |p, i|
  begin
    r = Regexp.new(p)
  rescue RegexpError => e
    puts "#{i} ERR"; next
  end
  o = "#{i}"
  S.each { |s| m = begin; r.match(s); rescue Regexp::TimeoutError; o << " T"; next; end; if m then o << " " << (0...m.size).map { |k| m.byteoffset(k).join(",") }.join(";") else o << " -" end }
  puts o
}""")
