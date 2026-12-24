using Chrysalis.Codec.CodeGen.Blueprint.Analysis;
using Chrysalis.Codec.CodeGen.Blueprint.Generation;
using Chrysalis.Codec.CodeGen.Blueprint.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace Chrysalis.Codec.CodeGen.Blueprint;

/// <summary>
/// Incremental source generator that reads CIP-0057 blueprint JSON files
/// (added as AdditionalFiles) and generates C# types with Chrysalis CBOR attributes.
/// </summary>
[Generator]
public sealed class BlueprintSourceGenerator : IIncrementalGenerator
{
    /// <summary>
    /// Registers the generator pipeline to process blueprint JSON files.
    /// </summary>
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        IncrementalValuesProvider<AdditionalText> blueprintFiles = context.AdditionalTextsProvider
            .Where(static file => file.Path.EndsWith(".json", StringComparison.OrdinalIgnoreCase));

        IncrementalValuesProvider<(string Path, string Json)> blueprints = blueprintFiles
            .Select(static (file, ct) => (file.Path, Json: file.GetText(ct)?.ToString() ?? ""))
            .Where(static blueprint => blueprint.Json.Contains("\"preamble\""));

        IncrementalValueProvider<(bool HasTx, bool HasWallet)> references = context.CompilationProvider
            .Select(static (compilation, _) => (
                compilation.GetTypeByMetadataName("Chrysalis.Tx.Extensions.ScriptExtensions") is not null,
                compilation.GetTypeByMetadataName("Chrysalis.Wallet.Models.Addresses.Address") is not null));

        context.RegisterSourceOutput(blueprints.Collect().Combine(references), static (ctx, input) =>
        {
            DiagnosticDescriptor failed = new(
                "BLUEPRINT001",
                "Blueprint generation failed",
                "Failed to generate types from blueprint: {0}",
                "Chrysalis.Blueprint",
                DiagnosticSeverity.Warning,
                isEnabledByDefault: true);

            List<(string Path, BlueprintFile Blueprint)> parsed = [];
            foreach ((string path, string json) in input.Left)
            {
                try
                {
                    parsed.Add((path, BlueprintParser.Parse(json)));
                }
                catch (Exception ex)
                {
                    ctx.ReportDiagnostic(Diagnostic.Create(failed, Location.Create(path, default, default), ex.Message));
                }
            }

            foreach (IGrouping<string, (string Path, BlueprintFile Blueprint)> sameNamespace in parsed.GroupBy(static file => NamingConventions.NamespaceFromTitle(file.Blueprint.Preamble?.Title), StringComparer.OrdinalIgnoreCase))
            {
                (string Path, BlueprintFile Blueprint)[] files = [.. sameNamespace];
                if (files.Length > 1)
                {
                    ctx.ReportDiagnostic(Diagnostic.Create(
                        new DiagnosticDescriptor(
                            "BLUEPRINT005",
                            "Blueprints share a namespace",
                            "Blueprints {0} give the namespace '{1}' (equal ignoring case), so none of them is generated; give each blueprint a preamble.title of its own",
                            "Chrysalis.Blueprint",
                            DiagnosticSeverity.Warning,
                            isEnabledByDefault: true),
                        Location.None,
                        string.Join(", ", files.Select(static file => file.Path)),
                        sameNamespace.Key));
                    continue;
                }

                try
                {
                    GenerateSource(ctx, files[0].Path, files[0].Blueprint, input.Right.HasTx, input.Right.HasWallet);
                }
                catch (Exception ex)
                {
                    ctx.ReportDiagnostic(Diagnostic.Create(failed, Location.Create(files[0].Path, default, default), ex.Message));
                }
            }
        });
    }

    // Returns every type and case name written, which a validator class may not take.
    private static HashSet<string> ResolveNameCollisions(Dictionary<string, ResolvedType> resolvedTypes)
    {
        // Phase 1: Resolve type-level name collisions
        ResolveTypeCollisions(resolvedTypes);

        // Phase 2: Resolve constructor name collisions within one union or across unions
        HashSet<string> names = ResolveConstructorCollisions(resolvedTypes);

        // Phase 3: Fix fields where name matches enclosing record name (CS0542) or a member the generated code gives it
        FixFieldNameCollisions(resolvedTypes);

        return names;
    }

    private static void ResolveTypeCollisions(Dictionary<string, ResolvedType> resolvedTypes)
    {
        // Only a type that is written can collide.
        KeyValuePair<string, ResolvedType>[] emitted = [.. resolvedTypes.Where(static kv => kv.Value.Category is TypeCategory.SingleConstructor or TypeCategory.Tuple or TypeCategory.Union)];
        Dictionary<string, List<string>> nameToKeys = [with(StringComparer.OrdinalIgnoreCase)];
        foreach (KeyValuePair<string, ResolvedType> kv in emitted)
        {
            string name = kv.Value.TypeName;
            if (!nameToKeys.TryGetValue(name, out List<string>? list))
            {
                list = [];
                nameToKeys[name] = list;
            }

            list.Add(kv.Key);
        }

        foreach (KeyValuePair<string, List<string>> kv in nameToKeys)
        {
            if (kv.Value.Count <= 1)
            {
                continue;
            }

            // Disambiguate using sanitized definition key
            foreach (string defKey in kv.Value)
            {
                ResolvedType type = resolvedTypes[defKey];
                string sanitizedKey = SanitizeDefinitionKey(defKey);
                type.TypeName = sanitizedKey;
            }
        }

        // Handle remaining collisions with numeric suffix, after a record named like a method of its own takes the suffix a field takes
        Dictionary<string, int> seen = [with(StringComparer.OrdinalIgnoreCase)];
        foreach (KeyValuePair<string, ResolvedType> kv in emitted)
        {
            if (kv.Value.Category is not TypeCategory.Union && IsGeneratedMethodName(kv.Value.TypeName))
            {
                kv.Value.TypeName += "Value";
            }

            string name = kv.Value.TypeName;
            if (seen.TryGetValue(name, out int count))
            {
                kv.Value.TypeName = name + (count + 1);
                seen[name] = count + 1;
            }
            else
            {
                seen[name] = 1;
            }
        }
    }

    private static HashSet<string> ResolveConstructorCollisions(Dictionary<string, ResolvedType> resolvedTypes)
    {
        // Collect all emitted names: type names, interface names, constructor names
        Dictionary<string, List<(string DefKey, ResolvedType Parent, ResolvedConstructor Ctor)>> ctorNameToSources = [with(StringComparer.OrdinalIgnoreCase)];

        foreach (KeyValuePair<string, ResolvedType> kv in resolvedTypes)
        {
            ResolvedType type = kv.Value;
            if (type.Constructors == null)
            {
                continue;
            }

            foreach (ResolvedConstructor ctor in type.Constructors)
            {
                if (!ctorNameToSources.TryGetValue(ctor.Name, out List<(string, ResolvedType, ResolvedConstructor)>? list))
                {
                    list = [];
                    ctorNameToSources[ctor.Name] = list;
                }

                list.Add((kv.Key, type, ctor));
            }
        }

        // Also collect all type/interface names to detect ctor-vs-type collisions
        HashSet<string> emittedTypeNames = [with(StringComparer.OrdinalIgnoreCase)];
        foreach (KeyValuePair<string, ResolvedType> kv in resolvedTypes)
        {
            ResolvedType type = kv.Value;
            switch (type.Category)
            {
                case TypeCategory.PrimitiveBytes:
                case TypeCategory.PrimitiveInteger:
                case TypeCategory.PrimitiveBool:
                case TypeCategory.PrimitiveData:
                case TypeCategory.Option:
                case TypeCategory.List:
                case TypeCategory.Map:
                case TypeCategory.Ref:
                    break;
                case TypeCategory.SingleConstructor:
                case TypeCategory.Tuple:
                    _ = emittedTypeNames.Add(type.TypeName);
                    break;
                case TypeCategory.Union:
                    _ = emittedTypeNames.Add("I" + type.TypeName);
                    break;
                default:
                    break;
            }
        }

        foreach (KeyValuePair<string, List<(string DefKey, ResolvedType Parent, ResolvedConstructor Ctor)>> kv in ctorNameToSources)
        {
            bool hasCtorCollision = kv.Value.Count > 1;
            bool hasTypeCollision = emittedTypeNames.Contains(kv.Key) || IsGeneratedMethodName(kv.Key);

            if (!hasCtorCollision && !hasTypeCollision)
            {
                continue;
            }

            // Prefix colliding constructors with their parent union's TypeName
            Dictionary<ResolvedType, int> prefixed = [];
            foreach ((string _, ResolvedType parent, ResolvedConstructor ctor) in kv.Value)
            {
                _ = prefixed.TryGetValue(parent, out int earlier);
                prefixed[parent] = earlier + 1;
                ctor.Name = earlier == 0 ? parent.TypeName + ctor.Name : parent.TypeName + ctor.Name + (earlier + 1);
            }
        }

        // A prefixed name may meet a type or another case again: the later case takes a number, as types do.
        foreach (ResolvedConstructor ctor in resolvedTypes.Values.Where(static type => type.Category is TypeCategory.Union).SelectMany(static type => type.Constructors!))
        {
            string name = ctor.Name;
            for (int suffix = 2; !emittedTypeNames.Add(ctor.Name); suffix++)
            {
                ctor.Name = name + suffix;
            }
        }

        return emittedTypeNames;
    }

    private static void FixFieldNameCollisions(Dictionary<string, ResolvedType> resolvedTypes)
    {
        foreach (KeyValuePair<string, ResolvedType> kv in resolvedTypes)
        {
            ResolvedType type = kv.Value;

            if (type.Constructors != null)
            {
                foreach (ResolvedConstructor ctor in type.Constructors)
                {
                    string recordName = type.Category == TypeCategory.Union ? ctor.Name : type.TypeName;
                    FixFieldNames(ctor.Fields, recordName);
                }
            }

            if (type.TupleFields != null)
            {
                FixFieldNames(type.TupleFields, type.TypeName);
            }
        }
    }

    // Read sets Raw and IsIndefinite on the record it makes, which a field of that name would hide (CS8852), C# bars a record member named Clone (CS8859), and a suffixed name may not meet another field (CS0100).
    private static void FixFieldNames(List<ResolvedField> fields, string enclosingName)
    {
        foreach (ResolvedField field in fields)
        {
            while (field.Name == enclosingName || IsGeneratedMethodName(field.Name) || field.Name is "Raw" or "IsIndefinite" or "Clone" || fields.Any(other => other != field && other.Name == field.Name))
            {
                field.Name += "Value";
            }
        }
    }

    // The generated code gives every record the static methods Create, Read and Write, so a record or field of one of these names does not compile (CS0542, CS0102); C# compares names with case.
    private static bool IsGeneratedMethodName(string name) => name is "Create" or "Read" or "Write";

    /// <summary>
    /// Converts a definition key like "Tuple$ByteArray_ByteArray" into a valid
    /// PascalCase C# identifier like "TupleByteArrayByteArray".
    /// </summary>
    private static string SanitizeDefinitionKey(string defKey)
    {
        // Replace all separators with spaces so ToPascalCase can capitalize each segment
        string normalized = defKey
            .Replace("/", " ")
            .Replace("$", " ")
            .Replace("<", " ")
            .Replace(">", "")
            .Replace(",", " ")
            .Replace("_", " ");

        return NamingConventions.SanitizeIdentifier(NamingConventions.ToPascalCase(normalized));
    }

    private static void GenerateSource(SourceProductionContext context, string path, BlueprintFile blueprint, bool hasTx, bool hasWallet)
    {
        string ns = NamingConventions.NamespaceFromTitle(blueprint.Preamble?.Title);
        string plutusVersion = blueprint.Preamble?.PlutusVersion ?? "";

        SchemaResolver resolver = new(blueprint.Definitions);
        Dictionary<string, ResolvedType> resolvedTypes = resolver.ResolveAll();

        // Resolve name collisions (e.g., two different Tuple definitions)
        HashSet<string> typeNames = ResolveNameCollisions(resolvedTypes);

        CSharpEmitter typeEmitter = new(ns);
        string typesSource = typeEmitter.EmitAllTypes(resolvedTypes);

        context.AddSource($"{ns}.Types.g.cs", SourceText.From(typesSource, System.Text.Encoding.UTF8));

        // Emit CBOR serializers for the generated types
        try
        {
            MetadataConverter.EmitSerializers(context, ns, resolvedTypes);
        }
        catch (Exception serEx)
        {
            context.ReportDiagnostic(Diagnostic.Create(
                new DiagnosticDescriptor(
                    "BLUEPRINT002",
                    "Blueprint serializer generation failed",
                    "Failed to generate serializers: {0}",
                    "Chrysalis.Blueprint",
                    DiagnosticSeverity.Warning,
                    isEnabledByDefault: true),
                Location.Create(path, default, default),
                serEx.Message));
        }

        if (blueprint.Validators.Count > 0)
        {
            foreach (BlueprintValidator validator in blueprint.Validators)
            {
                if (!hasTx && validator.Parameters is { Count: > 0 })
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        new DiagnosticDescriptor(
                            "BLUEPRINT003",
                            "Blueprint validator with parameters needs Chrysalis.Tx",
                            "Validator '{0}' takes parameters, which must be applied before it has a script or an address; reference Chrysalis.Tx (or the Chrysalis package) to generate a constructor that takes them",
                            "Chrysalis.Blueprint",
                            DiagnosticSeverity.Warning,
                            isEnabledByDefault: true),
                        Location.Create(path, default, default),
                        validator.Title));
                }
            }

            ValidatorEmitter validatorEmitter = new(ns, plutusVersion, resolver, hasTx, hasWallet, typeNames);
            string validatorsSource = validatorEmitter.EmitAllValidators(blueprint.Validators);

            if (!validatorEmitter.HasScript)
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    new DiagnosticDescriptor(
                        "BLUEPRINT004",
                        "Blueprint without a Plutus version",
                        "Blueprint '{0}' has plutusVersion '{1}', not v1, v2 or v3, so its validators get no Script member and no constructor that applies parameters; set preamble.plutusVersion to the version its code was compiled for",
                        "Chrysalis.Blueprint",
                        DiagnosticSeverity.Warning,
                        isEnabledByDefault: true),
                    Location.Create(path, default, default),
                    blueprint.Preamble?.Title,
                    plutusVersion));
            }

            foreach (BlueprintValidator validator in blueprint.Validators)
            {
                if (!Blake2b.IsHex(validator.CompiledCode) || !Blake2b.IsHex(validator.Hash))
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        new DiagnosticDescriptor(
                            "BLUEPRINT006",
                            "Blueprint validator with a compiledCode or hash that is not hex",
                            "Validator '{0}' has a compiledCode or a hash that is not whole bytes of hex, so its generated class leaves out the one that is not (a hash that is not hex takes the addresses with it); correct it in the blueprint",
                            "Chrysalis.Blueprint",
                            DiagnosticSeverity.Warning,
                            isEnabledByDefault: true),
                        Location.Create(path, default, default),
                        validator.Title));
                }
            }

            context.AddSource($"{ns}.Validators.g.cs", SourceText.From(validatorsSource, System.Text.Encoding.UTF8));
        }
    }
}
