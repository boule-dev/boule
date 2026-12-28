Each file here lists members that compiled Ruby code uses of the runtime since interface 21; `../interface.txt` has the older ones and does not change.
The number of lines in the `.txt` files, added to 21, is the number of the interface (`CompiledCodeAttribute.Current`).

To add a member, mark it with `[CompiledCode]`, without a number, and write a snippet in `test/differential/cases` that uses it. Then

```sh
UPDATE_INTERFACE=subject dotnet test test/hosting -c Release --filter ListIsUpToDate
```

writes `subject.txt`. Take a name that no other branch would use, build again, and commit the file. Lines are never taken away once they are in main.

Before version 1.0 a member may still go or change; then `CompiledCodeAttribute.Oldest` becomes the new number, so that older DLLs are refused. The test says which number that is, and writes a
line `gone ...` for a member that went or has another signature. If only its meaning changed, the test cannot see that: write such a line yourself, `gone the old meaning of ...`, in a file for your change. More is in
[architecture.md](../../../docs/architecture.md#compatibility-of-compiled-code).
