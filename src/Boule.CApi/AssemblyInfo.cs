// The type `long` of C, which has 32 bits in machine code on Windows, where a VALUE has 64: tools/generate-native-api.py wants to know which of them it is
global using c_long = long;
using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("Boule.CApi.Tests")]
