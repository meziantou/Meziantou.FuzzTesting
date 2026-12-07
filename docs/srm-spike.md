# Replacing Mono.Cecil with System.Reflection.Metadata

Goal: rewrite assemblies with System.Reflection.Metadata (SRM) alone, without Mono.Cecil. The rewriter is a library,
`src/Meziantou.FuzzTesting.Metadata`, tested in `tests/Meziantou.FuzzTesting.Metadata.Tests`.

**Status: done.** It started as a spike. `Meziantou.FuzzTesting.Instrumentation` is now ported to it, and Mono.Cecil
isn't a dependency anymore (see [Port of the instrumenters](#port-of-the-instrumenters)). The test project still
downloads the Mono.Cecil package, but only as one of the assemblies to round-trip.

**Spike verdict: yes.** Every assembly in the test set round-trips with identical metadata, IL bodies and PDB. The copies
load and JIT. They behave like the originals, and ILVerify reports no new errors. Inserting code at every basic
block also works: branches, exception regions, sequence points, local scopes and async/hoisted-scope CDIs are
remapped, and the instrumented code still runs. The tests pass on Windows arm64 for net10.0 and net11.0 with
`dotnet test -c Release` (101 tests per TFM).

## What the library does

| Piece | File | Lines |
|---|---|---|
| Copier: tables, heaps, bodies, field RVA data, resources, debug directory, PE/COR header | `AssemblyRewriter.cs` (including the Portable PDB copier) | 1225 |
| Type resolver: value type, enum underlying type, declaring type of a field | `MetadataTypeResolver.cs` | 328 |
| Extension API: AssemblyRef, TypeRef, MemberRef, MethodSpec, StandAloneSig, CustomAttribute | `RewriteContext.cs` | 137 |
| Win32 resources (`.rsrc`) with relocation | `Win32ResourceSectionBuilder.cs` | 94 |
| IL model: opcode table, instructions, regions, decoding, insertion, added locals | `IL/ILOpCodes.cs`, `IL/ILInstruction.cs`, `IL/ILExceptionRegion.cs`, `IL/ILMethodBody.cs`, `IL/CallSignature.cs` | 732 |
| Encoder: layout and branch relaxation, `InstructionEncoder` + `ControlFlowBuilder`, max stack | `IL/ILMethodBodyEncoder.cs`, `IL/MaxStackCalculator.cs` | 449 |
| **Library total** | | **2965** (about 2400 without blank lines and comments) |
| Tests | 13 files | 1983 |

For comparison, the whole Cecil-based instrumentation project is 2207 lines.

### How the copy works

- **Tables are copied in their original row order, so every token stays valid.** Instrumenters can keep the tokens
  of the original IL as they are, and the PDB rows (keyed by MethodDef row) stay valid too.
- **List columns are rebuilt.** The field, method, param and local-variable lists of SRM's `MetadataBuilder` are
  computed backwards ("first row of the range, else the start of the next range").
- **Sorted tables:**
  - MethodSemantics and FieldMarshal are sorted by their coded index.
  - ClassLayout is read from the raw table through `MetadataReader.MetadataPointer`, because SRM has no row API for it.
  - The other sorted tables are already in the right order in a valid input.
- **Row counts are checked.** `EnsureCount` checks every table: a row that the type-system walk can't reach makes
  the rewrite fail, rather than being dropped.
- **Heaps:**
  - #Strings, #Blob and #GUID values are re-added through the `GetOrAdd*` APIs.
  - `ldstr` operands are decoded to strings and re-encoded, so user-string tokens change.
- **Every method body is decoded into the IL model and re-encoded.** No raw bytes are copied:
  - Branches, switch targets and exception-region boundaries become references to instructions.
  - The encoder lays the code out, widens short branches whose target moved out of range, and emits the code
    through `InstructionEncoder`/`ControlFlowBuilder`.
  - Max stack is recomputed by data flow: catch and filter handlers start at depth 1, and call, newobj and calli
    take their effect from the signature.
- **Field RVA data:**
  - The size comes from the field signature, or from the ClassLayout of the field's type.
  - Otherwise it runs up to the next RVA.
  - Each item is aligned to 8.
- **Other content copied:** managed resources, the entry point, CorFlags, and Win32 resources (relocated).
- **Debug directory:** rebuilt in the original entry order.
  - CodeView points to the new PDB.
  - PdbChecksum is the SHA-256 of the new PDB.
  - The Reproducible entry is kept.
  - An embedded PDB is re-embedded.
- **Deterministic output:** the PE and PDB IDs are content hashes (SHA-256), so running the rewriter twice gives
  identical bytes.
- **Portable PDB:** every table is rewritten:
  - documents;
  - sequence points (offsets remapped; the blob is written directly so hidden points and document changes survive);
  - local scopes;
  - local variables and constants;
  - import scopes (each import kind re-encoded);
  - state machine methods;
  - custom debug information.
- **Custom debug information:**
  - Async-method stepping info and state-machine hoisted-local scopes hold IL offsets, so they are decoded and remapped.
  - Edit-and-continue CDIs are dropped, because they describe the old IL.
  - Other CDIs are copied as is.

### Extension points used by an instrumenter

- `IAssemblyRewriteHandler.OnModule(RewriteContext)` runs after the Module, Assembly and reference tables are
  copied and before TypeDef/MethodDef. New AssemblyRef/TypeRef/MemberRef rows go there; they get tokens after the
  original rows.
- `IAssemblyRewriteHandler.OnMethodBody(RewriteContext, ILMethodBody)` runs for each body. It exposes:
  - `Instructions`;
  - `ExceptionRegions`;
  - `InsertBefore(target, redirectReferences, ...)`: branches, regions and sequence points that pointed to
    `target` now point to the first inserted instruction;
  - `InsertAfter`;
  - `AddLocal(...)`, which returns the new local index;
  - `GetBasicBlockStarts()`;
  - `InitLocals`.
- `MetadataTypeResolver` answers the two questions the instrumenters ask Cecil's `Resolve()`:
  - "is this type a value type, and what is the underlying type of this enum?" (`StackTypeAnalyzer.FromValueType`);
  - "is the declaring type of this field a value type?" (`SymbolicInstrumenter.IsReferenceTypeField`).

  It searches the assembly's folder, the extra folders and the shared framework, and it follows type forwarders.
  During the spike it gave the same answer as Cecil for every TypeDef, TypeRef, generic-instance TypeSpec, FieldDef
  and field MemberRef of every test assembly: about 35,000 types and 56,000 fields, all resolved. Now that Cecil is
  gone, `TypeResolverTests` checks the same questions against `MetadataLoadContext`, searching the same folders.

## Results

### Round-trip (no handler)

For every assembly, all of the following are identical between the original and the copy:
- the metadata (every row of every table, with heap values);
- the decoded bodies;
- flags, entry point and Win32 resources;
- the PDB (every table, with sequence points compared one by one).

In addition, ILVerify reports the same errors, `Assembly.GetTypes()` and member enumeration give the same members,
and `RuntimeHelpers.PrepareMethod` compiles the same methods.

| Assembly | Bodies | PDB | Notes | ILVerify errors (original = copy) | Methods JIT-compiled |
|---|---:|---|---|---:|---:|
| Microsoft.CodeAnalysis.CSharp 5.0.0 | 42120 | external | strong-named | 35 | 13279 |
| Microsoft.CodeAnalysis 5.0.0 | 17331 | external | strong-named | 264 | 12906 |
| FSharp.Core 11.0.100 | 9602 | embedded | strong-named | 32 | 4479 |
| Microsoft.Testing.Platform | 6348 | none | strong-named | 25 | 6048 |
| System.Text.Json 11.0.0 (NuGet) | 4374 | none | strong-named | 3421 | 2993 (102 failures in both) |
| Newtonsoft.Json 13.0.4 | 4107 | none | strong-named | 4 | 3778 |
| Mono.Cecil | 3046 | external | strong-named | 0 | 2928 |
| xunit.v3.core | 2716 | embedded | strong-named | 0 | 1677 |
| System.Collections.Immutable (shared framework) | 2147 | Windows PDB | R2R, made IL-only | 966 | 202 |
| ILVerification | 1845 | none | strong-named | 22 | 1771 |
| System.Text.RegularExpressions (shared framework) | 1523 | Windows PDB | R2R, made IL-only | 1121 | 1217 |
| Meziantou.FuzzTesting.* (13 assemblies, including the test projects) | 4545 | external | | same per assembly | same |
| xunit.v3.assert, Mono.Cecil.Pdb | 933 + 320 | embedded / external | strong-named | 2 / 6 | 556 / 320 |
| Samples.Targets | 102 | external | | 5 | 98 |
| CompiledSample, external and embedded PDB | 65 | both | Debug build, Win32 + managed resources | 10 | 60 |

`CompiledSample` is compiled by Roslyn in the test. It covers:
- async methods, iterators, exception filters, `switch`, `stackalloc`;
- function pointers, varargs, P/Invoke with `MarshalAs`;
- explicit layout, fixed buffers, default interface methods, events;
- a method long enough for long branches.

It is a Debug build, so it also has EnC CDIs and every kind of local scope.

**Behaviour.** The Samples.Targets fuzz targets (except the crash and allocation targets) run on 44 fixed inputs,
and the `InstrumentationSamples`/`SymbolicSamples` methods run on 12 values. The original and the copy give the same
660 results; CompiledSample gives the same 247 results. An exception thrown by the copy has the right
`Sample.cs:line N` in its stack trace, with both the external and the embedded PDB.

**Max stack.** The computed value is never higher than the original header. It is lower in about 70% of the bodies:
compilers often write a larger value than needed (FSharp.Core: 9579 of 9602 bodies). ILVerify and the JIT accept every
computed value. `MaxStackMode.Original`/`Max` exist in case this needs to be byte-identical.

### Insertion (a probe at every basic block start)

The test handler (`ProbeInserter`) inserts one of three kinds of probe before every basic block start (except
right after `tail.`):

- **Nop:** a single `nop`.
- **Call:** `ldc.i4 id; call Probe.Hit`.
- **CallThroughLocal:** `ldc.i4 id; stloc new_local; ldloc new_local; call Probe.Hit`, with long forms. This probe also
  extends the local signature, which tests `AddLocal`.

`InsertionVerifier` then checks, on the rewritten file:
- the probes are in the expected order;
- every branch and switch target, and every region boundary, lands on the probe head;
- every sequence point, local scope and async/hoisted-scope CDI offset is remapped to the new code.

| Assembly | Probes (CallThroughLocal) | Bodies with max stack above the original |
|---|---:|---:|
| Microsoft.CodeAnalysis.CSharp | 155454 | 160 |
| Microsoft.CodeAnalysis | 54896 | 40 |
| FSharp.Core | 32376 | 0 |
| Microsoft.Testing.Platform | 25537 | 7 |
| Newtonsoft.Json | 18224 | 7 |
| System.Text.Json | 16057 | 10 |
| Mono.Cecil | 9919 | 11 |
| System.Text.RegularExpressions (R2R) | 9169 | 7 |
| xunit.v3.core | 8517 | 5 |
| others (20 assemblies) | 33020 | ≤ 6 each |

The max stack is above the original only where the probe pushes 1 slot more than the original peak.

Results:

- **Every assembly:**
  - ILVerify reports no new errors, and the load check gives the same members and compiles the same methods.
  - The only exceptions are the "InitLocals" errors in `SkipLocalsInit` methods. ILVerify reports every `ldloc` in a
    method without InitLocals. The probe stores its local before loading it, so the code is correct. The flag is
    deliberately not forced, because forcing it would zero the `stackalloc` buffers. The test ignores these errors.
- **Samples.Targets and both CompiledSamples, with each probe kind:**
  - The instrumented code gives the same results as the original.
  - The probes are hit.
  - Short branches are widened when needed: 47 in Samples.Targets with CallThroughLocal.
  - Stack traces keep the right line numbers.

## What failed, and why

- **SRM 10.0 bug, worked around.** In `System.Reflection.Metadata` 10.0, `ControlFlowBuilder` corrupts the code when a
  body spans more than one chunk of the `BlobBuilder`. The default chunk size is 256 bytes. The bug shows up as wrong
  branch targets, "unknown opcode" and `ArgumentOutOfRangeException` in `CopyCodeAndFixupBranches`, and it only
  happens on net10.0: SRM 11 is fine. The workaround is to allocate the code `BlobBuilder` with the exact size
  computed by the layout, so there is always one chunk (`ILMethodBodyEncoder.cs`). It's worth reporting upstream.
- **Failures still open:** none in the test set.
- **Bugs found and fixed during the spike (all in my code):**
  - R2R detection ran after the ILOnly check, and R2R images clear ILOnly.
  - The type resolver decoded a nil base type as TypeDef row 0.
  - The test dump read import fields that don't apply to the import kind.

## What is dropped, changed or rejected

**Dropped** (each one is reported in `RewriteResult.Warnings`):
- Edit-and-continue CDIs (EnC local slot map, lambda map, state machine suspension points). They describe the old IL,
  and they only matter for EnC.
- Debug directory entries other than CodeView, PdbChecksum, Reproducible and EmbeddedPortablePdb. None was seen in the
  test set.
- The CodeView entry when there is no portable PDB to rewrite: no PDB on disk, or a Windows PDB (like the shared
  framework, whose CodeView points to the R2R `.ni.pdb`). Cecil can read Windows PDBs through `Mono.Cecil.Pdb`; this
  spike doesn't.
- The strong-name signature. The flag is cleared, the public key is kept, and the signature space is 0. This is what
  the Cecil instrumenter already does: .NET doesn't validate signatures.
- The R2R native code and the managed native header. The copy is IL-only and gets an I386/AnyCPU PE header.

**Changed but equivalent:**
- User-string tokens change (they are re-encoded).
- Max stack is recomputed (see above).
- The tiny/fat header choice and the InitLocals flag of tiny bodies follow SRM rules.
- The PE timestamp, the PDB ID and the CodeView age come from a content hash, as in a deterministic build.
- The MVID is kept. Maybe the instrumenter should change it, so caches keyed by MVID see a different module; the
  Cecil instrumenter keeps it too.

**Lossy in theory, not seen in practice:**
- A #Strings value that isn't valid UTF-8 is re-encoded with U+FFFD, because SRM only exposes strings as `string`.
  Obfuscated assemblies could hit this.

**Rejected** (`NotSupportedException`, the caller copies the assembly unchanged):
- Mixed-mode (C++/CLI) and native-entry-point assemblies.
- WinMD files.
- Uncompressed metadata (`#-` with Ptr tables) and the EnC/OS/processor tables.
- Entry points in another module, and multi-module assemblies in general: ModuleRef rows are copied, but File and
  ExportedType rows that point to other modules aren't resolved by the type resolver.
- EventMap/PropertyMap not in TypeDef order, ImplMap rows on fields, and any table row that the type-system walk can't
  reach. All of these are valid ECMA-335 but never produced by Roslyn, F# or ILAsm in normal use. They fail with a
  clear message instead of being dropped.
- The `no.` prefix (0xFE19). `System.Reflection.Emit.OpCodes`, which the opcode table is built from, doesn't define
  it, and no compiler emits it.

## Port of the instrumenters

`Meziantou.FuzzTesting.Instrumentation` now uses the rewriter: `AssemblyInstrumenter` passes an
`IAssemblyRewriteHandler` to `AssemblyRewriter.Rewrite`. The handler adds the runtime references in `OnModule`, then
instruments each body in `OnMethodBody`. The project is 2814 lines; with Cecil it was 2207.

How the Cecil object model maps to the rewriter:

| Cecil | Now |
|---|---|
| `SimplifyMacros` (`ldarg.0` → `ldarg 0`, `brtrue.s` → `brtrue`) | `ILCode.Canonical` and `GetVariableIndex`; the encoder picks short forms and widens branches |
| `MethodReference`/`FieldReference`/`TypeReference` operands | Tokens, with `SignatureDecoder` providers: `StackTypeProvider` (stack types, enums through `MetadataTypeResolver`) and `TypeNameProvider` (Cecil's `FullName` format) |
| `Instruction.Previous`/`Next` on the original code | `InstrumentedMethod.Original`, a snapshot taken before any insertion |
| `ILProcessor.InsertBefore` with branch redirection | `ILMethodBody.InsertBefore(target, redirectReferences: true, ...)`: like Cecil, a second insertion before the same target goes before the first one |
| `method.DebugInformation.SequencePoints` | `RewriteContext.GetSequencePoints`, from the original PDB reader |
| `GenericInstanceMethod` wrapper references | The called method's signature blob is copied with `!!0` replaced by the type argument's blob (`SignatureBlob.CopyType`) |
| `module.ImportReference` of the runtime hooks | AssemblyRef, TypeRef and MemberRef rows written with hand-made signatures (`RuntimeReferences`, `SymbolicReferences`) |
| `module.GetTypes()` order of the map | The same order is computed from the TypeDef and NestedClass tables, so the `*.fuzzmap.json` files are identical |

### Validation against Cecil

Before Mono.Cecil was removed, the same 8 assemblies were instrumented by both implementations, in coverage mode and in
concolic mode: Samples.Targets, Meziantou.FuzzTesting.Engine, xunit.v3.core, Newtonsoft.Json, FSharp.Core,
System.Text.Json, Mono.Cecil, Microsoft.CodeAnalysis.CSharp. Two comparisons were made:

- **Maps.** Block and comparison ids, methods, IL offsets, kinds, documents, lines and order are identical, except the
  init setter below.
- **IL.** The bodies were decoded, normalized (macros, branch targets as instruction indices, tokens as names) and
  compared method by method. 157,530 of the 157,619 bodies are identical. All the differences are better than Cecil's
  output:
  - **Init setters (88 bodies).** Cecil sees `void modreq(IsExternalInit)` as a return type that isn't `void`. The stack
    analysis of the setter fails, so Cecil skips it in concolic mode (73 setters), and one setter in coverage mode loses
    2 comparisons (`JsonConverter.set_ConverterStrategy`). In the methods that call an init setter, Cecil also counts one
    stack slot too many (15 bodies). SRM decodes the signature correctly.
  - **`unbox.any` of an enum from another assembly (1 body, Roslyn).** A TypeRef token doesn't say if the type is a value
    type. Cecil only knows it if it has read the same TypeRef in a `valuetype` signature before, so the answer depends on
    the reading order. The rewriter resolves the type, sees an enum, and clears the symbolic slot of the integer.
- The Engine assembly can't be instrumented by Cecil without its references next to it (`AssemblyResolutionException`).
  The rewriter only resolves what the analysis needs, and treats the rest as unknown.

Other differences, in the bytes only:

- The TypeDef rows keep their order. Cecil writes the nested types after their enclosing type. Tokens of the original
  code are kept, and the ids don't depend on the row order.
- Max stack is recomputed, short branches are chosen by the encoder, and user-string tokens change (see above).
- The output is deterministic.

Speed is about the same: Microsoft.CodeAnalysis.CSharp takes 2.7 s in coverage mode (Cecil: 2.1 s), FSharp.Core takes 0.9 s (Cecil: 1.5 s).

### Known behaviour change

**Windows PDBs aren't read.** The Mono.Cecil package ships `Mono.Cecil.Pdb`, so Cecil could read Windows (native) PDBs.
The rewriter reads portable and embedded PDBs only. An assembly with a Windows PDB is still instrumented, but its map
has no documents or lines, and no PDB is written next to the copy. .NET (Core) itself can't use Windows PDBs for
stack-trace line numbers, so only the source lines of the map are lost. Modern SDK projects produce portable PDBs by default.

## Running the tests

```powershell
dotnet test --project tests/Meziantou.FuzzTesting.Metadata.Tests -c Release
```

The tests need the NuGet packages listed as `PackageDownload` in the test project. A restore downloads them.
