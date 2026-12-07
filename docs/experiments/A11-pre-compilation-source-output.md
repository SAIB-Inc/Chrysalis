# Experiment A11: pre-compilation source output for the blueprint generator

Run on 7 December 2026 at commit `d69ba0de` of `release/2.0.0-alpha`, with SDK 11.0.100 (compiler 5.12.0-1.26529.118; `Microsoft.CodeAnalysis.CSharp` 5.12.0) on a Linux build machine. The experiment was a throwaway change that was never committed. This note is the only thing kept. Nothing of it is in the repository, and no file under `src` names the experimental API.

## The question

The blueprint generator makes C# types from blueprint JSON. The main generator (`CborSerializerCodeGen`) cannot see another generator's output, so the blueprint generator also writes the serialisers itself, through a second path into the emitter (`MetadataConverter`, 219 lines). Roslyn 5.12 adds `RegisterPreCompilationSourceOutput`, whose output other generators can see; it is experimental (`RSEXPERIMENTAL007`). If the types are emitted that way, does the main generator write the same serialisers, so that the second path could go, and what would that cost a consumer?

## What was tried

In the blueprint generator only: (1) emit the types and validator files through the new call; (2) remove the call to `MetadataConverter.EmitSerializers`; (3) report `BLUEPRINT001` from a normal-phase output, because the new context cannot report diagnostics (`BLUEPRINT002` was removed with the serialiser call). About 100 changed lines, no test or project file edited.

```csharp
#pragma warning disable RSEXPERIMENTAL007
context.RegisterPreCompilationSourceOutput(generated, static (ctx, output) =>
{
    ctx.AddSource(output.TypesHint, SourceText.From(output.Types, Encoding.UTF8));
    // shortened: null checks, and the validators file the same way
});
#pragma warning restore RSEXPERIMENTAL007
```

## Results

| Measure | Result |
|---|---|
| Build, and does the main generator see the types? (measured) | Base: Release `-warnaserror` build of the blueprint test project is clean. Experiment: red, 19 errors, all CS0234, all in files of one blueprint (`CborVectors.CborVectors.Blueprint`). The main generator did see the types: it wrote 126 serialiser and metadata files with the same names the blueprint path wrote, plus its registration file. |
| Cause of the errors (measured) | The main generator writes a type as `CborVectors.CborVectors.Blueprint.Address` without `global::`; inside that namespace the nested `CborVectors.CborVectors` hides the first name. |
| Probe fix, not part of A11 (measured) | Writing `global::` names in the main generator's emitter (2 files, 5 changed lines, four tries before the build was clean) makes the build clean. |
| Same behaviour? (measured) | Blueprint tests, probe tree: 35 of 36 pass. Failing: a null optional credential, which the main generator leaves out where the blueprint path wrote CBOR null (by source reading the generated types carry no `[CborNullable]`; not measured). Not run on the experiment itself (red build). Focused generator facts of the main test project: experiment 214 of 215 pass (the one failure drives the blueprint generator alone, which no longer writes serialisers); probe 169 of 215 pass: the experiment's one failure plus 45 rows the emitter change breaks (snapshots, and look-ups by type name, diagnostic locations included). |
| Same generated code? (measured) | Files 139 base, 135 experiment. Types and validators identical (8 files). Experiment: 127 differ, 4 registration files fold into the main one. Probe: 54 identical, 81 differ (type names written in full, and null handling). |
| Cost to a consumer (partly measured) | No warning and no `RSEXPERIMENTAL007` reaches the consuming build; the call sits inside the generator. The generator already references Roslyn 5.12.0, so the compiler floor does not change; an older compiler was not measured. |
| Size (measured) | Experiment 1 file, 48 added and 51 removed lines; probe 2 files, 4 added and 1 removed. On adoption `MetadataConverter.cs` (219 lines), its call block (19 lines) and one unused emitter wrapper (6 lines) would leave. |
| Incremental reuse (not measured) | Not observable with the existing test harness: it tracks only the main generator's steps, and the blueprint generator names none. |

## What did not work, and what follows

As the main generator stands, the second path cannot go. The pre-compilation step works and the main generator does write serialisers for the blueprint types, but (1) its output does not compile for a blueprint whose namespace repeats its first name, (2) a `global::` fix in the emitter is needed, which is a candidate real fix outside this experiment's scope and was not done in the repository, and changes the main generator's own snapshots, and (3) the main generator leaves out a null optional field that the blueprint path writes as CBOR null, a wire difference the blueprint tests catch (by source reading the generated types lack `[CborNullable]`, so that fix may belong in the blueprint type emitter; not measured). Not measured: timing, allocation, older compilers, packed-consumer builds, the full main test project (922 rows) on either tree (only its 215 focused generator facts ran), and those 215 facts at the base.

Look again when the API becomes stable in a released Roslyn version that the pinned SDK carries, as the Roslyn row of the watch list in `docs/MANIFEST.md` section 4 says. Until then the blueprint generator keeps its own serialiser path.
