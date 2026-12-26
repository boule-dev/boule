#!/usr/bin/env python3
"""Checks the RBS declarations of .NET types with the tools they are for: rbs must accept them, Steep must accept the example that
uses them and find the mistakes in a program that has some. Needs "gem install steep"."""
import pathlib
import re
import subprocess
import sys
import tempfile

ROOT = pathlib.Path(__file__).resolve().parents[2]
BOULE = ROOT / "src/Boule.Cli/bin/Release/net11.0/boule.dll"
# types of many kinds; what they mention makes this about 500
MANY = """DateTimeOffset TimeZoneInfo Uri Guid Random Math Environment Type Convert Decimal Object Array Console Nullable Char String
IDisposable AggregateException Int128 Half Range IO::File IO::MemoryStream Net::Http::HttpClient Net::Sockets::Socket
Text::Json::Nodes::JsonObject Text::Json::Nodes::JsonArray Text::RegularExpressions::Regex Collections::ArrayList Collections::Hashtable
Collections::Specialized::OrderedDictionary Diagnostics::Process Xml::Linq::XDocument Xml::XmlDocument Security::Cryptography::SHA256
Threading::Tasks::Task Data::DataTable Globalization::CultureInfo Linq::Enumerable Linq::Expressions::Expression Numerics::Vector3
Collections::IList Collections::Generic::HashSet[String] Collections::Generic::SortedDictionary[String,Integer]
Collections::Generic::IReadOnlyDictionary[String,Integer] Collections::Generic::IList[Integer] Func[Integer,String] Action[Integer]
Collections::ObjectModel::ObservableCollection[Integer] Collections::Concurrent::ConcurrentDictionary[String,Integer]
Collections::Immutable::ImmutableArray[Integer] Threading::Tasks::ValueTask[Integer] ValueTuple[Integer,String]
Linq::IGrouping[String,Integer] ComponentModel::BindingList[String]""".split()
# "error" marks the lines where Steep must find a mistake
PROGRAM = """module Program
  Generic = DotNet::System::Collections::Generic #: module-alias
  #: (DotNet::System::DateTime, Generic::List[Integer], Generic::Dictionary[String, Integer], Generic::IEnumerable[String]) -> Integer
  def self.good(date, list, stock, names)
    stock.each { |name, n| puts name.upcase, n.succ }
    list.add_range([1, 2])
    list.map { |x| x.succ }.sum + names.map(&:size).sum + date.add_days(1.5).time_of_day.minutes + stock.fetch("a") + list.Count
  end
  #: (DotNet::System::DateTime, Generic::List[Integer], Generic::Dictionary[String, Integer]) -> void
  def self.bad(date, list, stock)
    date.add_dayz(1) # error
    date.add_days("x") # error
    date.year.upcase # error
    list.add("x") # error
    list.each { |x| x.upcase } # error
    stock.each { |name, n| n.upcase } # error
    DotNet::System::DateTime.is_leap_year("2026") # error
  end
end
"""
failed = 0


def check(name, ok, detail=""):
    global failed
    failed += not ok
    print(("ok   " if ok else "FAIL ") + name + ("" if ok else "\n" + detail))


def run(*command, cwd=ROOT):
    r = subprocess.run([str(c) for c in command], cwd=cwd, capture_output=True, text=True)
    return r.returncode, r.stdout + r.stderr


with tempfile.TemporaryDirectory(prefix="boule-steep-") as directory:
    directory = pathlib.Path(directory)

    def declare(source):
        (directory / "lib.rb").write_text(source)
        code, output = run("dotnet", BOULE, "build", "--library", "-o", "Lib.dll", "--net-rbs", "sig/net.rbs", "lib.rb", cwd=directory)
        if code:
            sys.exit(output)

    declare("".join(f"# DotNet::System::{name}\n" for name in MANY))
    count = len(re.findall("^(?:class|module) ", (directory / "sig/net.rbs").read_text(), re.M))
    code, output = run("rbs", "-I", "sig", "validate", cwd=directory)
    check(f"rbs accepts {count} types", code == 0 and count > 300, output)

    declare(PROGRAM)
    (directory / "Steepfile").write_text('target :lib do\n  check "lib.rb", inline: true\n  signature "sig"\nend\n')
    code, output = run("steep", "check", cwd=directory)
    found = {int(n) for n in re.findall(r"^lib\.rb:(\d+):", output, re.M)}
    expected = {n for n, line in enumerate(PROGRAM.splitlines(), 1) if line.endswith("# error")}
    check("Steep finds the mistakes and nothing else", found == expected, output)

code, output = run("dotnet", "build", "examples/calendar/Calendar", "-c", "Release")
code, output = run("steep", "check", cwd=ROOT / "examples/calendar/Calendar") if code == 0 else (code, output)
check("Steep accepts examples/calendar", code == 0, output)
sys.exit(failed > 0)
