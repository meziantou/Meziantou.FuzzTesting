Z3 is an SMT solver from Microsoft Research. This package contains the unmodified binaries of the [official releases](https://github.com/Z3Prover/z3/releases), because `Microsoft.Z3` is not updated on nuget.org since 4.12.2.

- `Microsoft.Z3.dll` (AnyCPU, .NET Standard 2.0)
- `libz3` for `win-x64`, `win-arm64`, `osx-x64`, `osx-arm64`, `linux-x64` (glibc 2.26 or later) and `linux-arm64` (glibc 2.38 or later)

This package is not published by Microsoft. Don't reference it together with `Microsoft.Z3`: both contain `Microsoft.Z3.dll`.
