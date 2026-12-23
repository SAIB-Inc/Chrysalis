using System.Collections;
using System.Reflection;
using Chrysalis.Tx.Builders;
using Chrysalis.Tx.Providers;
using Xunit;

namespace Chrysalis.Tx.Test;

/// <summary>Pins the typed-id surface of the builders, the providers and the script lookup: no id travels as text or bytes.</summary>
public class TypedIdSurfaceTests
{
    // The assemblies of Chrysalis.Tx and the four providers this project references (UtxoRpc is carried by its own test project).
    private static readonly Assembly[] Surface =
        [typeof(TransactionBuilder).Assembly, typeof(Koios).Assembly, typeof(Blockfrost).Assembly, typeof(Kupmios).Assembly, typeof(Ouroboros).Assembly];

    private static readonly string[] IdNames = ["hash", "txid", "policy", "poolid", "signer", "pkh"];

    // Types and members that keep text or bytes on purpose, one reason each. Types and members by name, never a namespace.
    private static readonly HashSet<string> AllowedTypes =
    [
        "BlockfrostUtxo", // the Blockfrost JSON answer, as the service spells it
        "KupoMatch", "KupoSpentAt", "KupoCreatedAt" // the Kupo JSON answers, as the service spells them
    ];

    private static readonly HashSet<string> AllowedMembers =
    [
        "TransactionTemplateBuilder`1.AddRequiredSigner", // a party name, not an id
        "MultiAssetExtensions.TokenBundleByPolicyId", "MultiAssetExtensions.SignedTokenBundleByPolicyId", // a text view keyed by asset-name hex
        "InputBuilder.PlutusScriptRef" // the one text overload kept for the frozen benchmark line
    ];

    [Fact]
    public void NoIdTravelsAsTextOrBytes()
    {
        string[] hits =
        [
            .. Surface.SelectMany(assembly => assembly.GetExportedTypes())
                .Where(type => !AllowedTypes.Contains(type.Name))
                .SelectMany(Hits)
                .Where(hit => !AllowedMembers.Contains(hit.Split('(')[0]))
                .Distinct()
                .Order(StringComparer.Ordinal)
        ];
        Assert.Empty(hits);
    }

    [Theory]
    [InlineData("Chrysalis.Tx.Builders.TransactionBuilder", "AddInput", "TxId, ulong", "TransactionBuilder", true)]
    [InlineData("Chrysalis.Tx.Builders.TransactionBuilder", "AddCollateral", "TxId, ulong", "TransactionBuilder", true)]
    [InlineData("Chrysalis.Tx.Builders.TransactionBuilder", "AddReferenceInput", "TxId, ulong", "TransactionBuilder", true)]
    [InlineData("Chrysalis.Tx.Builders.TransactionBuilder", "AddRequiredSigner", "KeyHash", "TransactionBuilder", true)]
    [InlineData("Chrysalis.Tx.Builders.TransactionBuilder", "RequiredSigners", "-", "IReadOnlyList<KeyHash>", true)]
    [InlineData("Chrysalis.Tx.Builders.TransactionBuilder", "SetAuxiliaryDataHash", "Hash32?", "TransactionBuilder", true)]
    [InlineData("Chrysalis.Tx.Builders.TransactionBuilder", "SetScriptDataHash", "Hash32?", "TransactionBuilder", true)]
    [InlineData("Chrysalis.Tx.Builders.TransactionBuilder", "AddMint", "PolicyId, string, long", "TransactionBuilder", true)]
    [InlineData("Chrysalis.Tx.Builders.TransactionBuilder", "AddMint", "PolicyId, string, long, Script, PlutusData, KeyHash[]", "TransactionBuilder", true)]
    [InlineData("Chrysalis.Tx.Builders.TransactionBuilder", "AddMint", "MultiAssetMint, Script, PlutusData, KeyHash[]", "TransactionBuilder", true)]
    [InlineData("Chrysalis.Tx.Builders.TransactionBuilder", "AddWithdrawal", "string, ulong, Script, PlutusData, KeyHash[]", "TransactionBuilder", true)]
    [InlineData("Chrysalis.Tx.Builders.TransactionBuilder", "AddCertificate", "Certificate, Script, PlutusData, KeyHash[]", "TransactionBuilder", true)]
    [InlineData("Chrysalis.Tx.Builders.MintBuilder", "AddToken", "PolicyId, string, long", "MintBuilder", true)]
    [InlineData("Chrysalis.Tx.Builders.MintBuilder", "AddToken", "PolicyId, byte[], long", "MintBuilder", true)]
    [InlineData("Chrysalis.Tx.Builders.OutputBuilder", "WithDatumHash", "DatumHash", "OutputBuilder", true)]
    [InlineData("Chrysalis.Tx.Builders.RedeemerBuilder", "AddMint", "PolicyId, PlutusData", "RedeemerBuilder", true)]
    [InlineData("Chrysalis.Tx.Builders.InputBuilder", "PlutusScript", "Script, PlutusData, PlutusData, KeyHash[]", "InputBuilderResult", true)]
    [InlineData("Chrysalis.Tx.Builders.InputBuilder", "PlutusScriptInlineDatum", "Script, PlutusData, KeyHash[]", "InputBuilderResult", true)]
    [InlineData("Chrysalis.Tx.Builders.InputBuilder", "PlutusScriptRef", "ScriptHash, PlutusData, PlutusData?, KeyHash[]", "InputBuilderResult", true)]
    [InlineData("Chrysalis.Tx.Builders.WitnessRequirements", "VKeyHashes", "-", "HashSet<KeyHash>", true)]
    [InlineData("Chrysalis.Tx.Builders.WitnessRequirements", "ScriptHashes", "-", "HashSet<ScriptHash>", true)]
    [InlineData("Chrysalis.Tx.Builders.WitnessRequirements", "ScriptRefHashes", "-", "HashSet<ScriptHash>", true)]
    [InlineData("Chrysalis.Tx.Builders.WitnessRequirements", "RequiredSigners", "-", "List<KeyHash>", true)]
    [InlineData("Chrysalis.Tx.Builders.TxBuilder", "AddMint", "PolicyId, Dictionary<string,long>, Script, ICborType", "TxBuilder", true)]
    [InlineData("Chrysalis.Tx.Builders.TxBuilder", "AddMint", "PolicyId, Dictionary<string,long>, NativeScript", "TxBuilder", true)]
    [InlineData("Chrysalis.Tx.Builders.TxBuilder", "AddMint", "PolicyId, Dictionary<string,long>, ScriptHash, ICborType", "TxBuilder", true)]
    [InlineData("Chrysalis.Tx.Builders.TxBuilder", "AddDelegation", "Credential, PoolId", "TxBuilder", true)]
    [InlineData("Chrysalis.Tx.Builders.TxBuilder", "AddDelegation", "Credential, PoolId, Script, ICborType", "TxBuilder", true)]
    [InlineData("Chrysalis.Tx.Builders.TxBuilder", "AddRetirePool", "PoolId, ulong", "TxBuilder", true)]
    [InlineData("Chrysalis.Tx.Builders.TxBuilder", "AddWithdrawal", "string, ulong, ScriptHash, ICborType", "TxBuilder", true)]
    [InlineData("Chrysalis.Tx.Builders.TxBuilder", "AddRequiredSigner", "KeyHash", "TxBuilder", true)]
    [InlineData("Chrysalis.Tx.Models.MintOptions`1", "Policy", "-", "PolicyId?", true)]
    [InlineData("Chrysalis.Tx.Extensions.ScriptExtensions", "Hash", "Script", "ScriptHash", true)]
    [InlineData("Chrysalis.Tx.Extensions.ScriptExtensions", "Hash", "NativeScript", "ScriptHash", true)]
    [InlineData("Chrysalis.Tx.Extensions.DataLookupTable", "GetScript", "ScriptHash", "ValueTuple<byte[],int>?", true)]
    [InlineData("Chrysalis.Tx.Extensions.DataLookupTable", "GetDatum", "DatumHash", "byte[]", true)]
    [InlineData("Chrysalis.Tx.Models.ICardanoDataProvider", "SubmitTransactionAsync", "Transaction, CancellationToken", "Task<TxId>", true)]
    [InlineData("Chrysalis.Tx.Models.ICardanoDataProvider", "GetUtxoByOutRefAsync", "TxId, ulong, CancellationToken", "Task<ResolvedInput>", true)]
    [InlineData("Chrysalis.Tx.Models.ICardanoDataProvider", "GetTransactionMetadataAsync", "TxId, CancellationToken", "Task<Metadata?>", true)]
    [InlineData("Chrysalis.Tx.Providers.Blockfrost", "GetScriptAsync", "ScriptHash, CancellationToken", "Task<Script>", true)]
    [InlineData("Chrysalis.Tx.Models.SnapshotPoint", "BlockHash", "-", "BlockHash", true)]
    [InlineData("Chrysalis.Tx.Providers.ProviderValues", "RequireScriptHash", "Script, ScriptHash, string, string", "Script", true)]
    [InlineData("Chrysalis.Tx.Providers.Kupmios", "GetUtxosByOutRefsAsync", "List<ValueTuple<string,ulong>>, CancellationToken", "Task<List<ResolvedInput>>", false)]
    public void TypedMemberExists(string typeName, string member, string parameters, string result, bool present)
    {
        Type type = Surface.Select(assembly => assembly.GetType(typeName)).First(found => found is not null)!;
        const BindingFlags flags = BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
        object? found = parameters == "-"
            ? type.GetProperty(member, flags) is { } property && Show(property.PropertyType) == result ? property : null
            : type.GetMethods(flags).FirstOrDefault(method => method.Name == member && Show(method.ReturnType) == result
                && string.Join(", ", method.GetParameters().Select(parameter => Show(parameter.ParameterType))) == parameters);
        if (present)
        {
            Assert.NotNull(found);
        }
        else
        {
            Assert.Null(found);
        }
    }

    private static IEnumerable<string> Hits(Type type)
    {
        const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
        foreach (MethodBase method in type.GetMethods(all).Cast<MethodBase>().Concat(type.GetConstructors(all)))
        {
            if (!(method.IsPublic || method.IsFamily || method.IsFamilyOrAssembly)) { continue; }
            foreach (ParameterInfo parameter in method.GetParameters().Where(parameter => IsId(parameter.Name, parameter.ParameterType)))
            {
                yield return $"{type.Name}.{method.Name}({parameter.Name})";
            }
        }
        foreach (PropertyInfo property in type.GetProperties(all).Where(property => IsId(property.Name, property.PropertyType)))
        {
            MethodInfo? accessor = property.GetMethod ?? property.SetMethod;
            if (accessor is { IsPublic: true } or { IsFamily: true } or { IsFamilyOrAssembly: true }) { yield return $"{type.Name}.{property.Name}"; }
        }
        foreach (FieldInfo field in type.GetFields(all).Where(field => (field.IsPublic || field.IsFamily || field.IsFamilyOrAssembly) && IsId(field.Name, field.FieldType)))
        {
            yield return $"{type.Name}.{field.Name}";
        }
    }

    private static bool IsId(string? name, Type type) =>
        name is not null && IdNames.Any(part => name.Contains(part, StringComparison.OrdinalIgnoreCase)) && IsRaw(type);

    // Text, bytes, or an array, collection or tuple of them.
    private static bool IsRaw(Type type) => type.IsByRef ? IsRaw(type.GetElementType()!)
        : type == typeof(string) || type == typeof(byte[]) || type == typeof(ReadOnlyMemory<byte>)
        || (type.IsArray && IsRaw(type.GetElementType()!))
        || (type.IsGenericType && (typeof(IEnumerable).IsAssignableFrom(type) || type.FullName!.StartsWith("System.ValueTuple", StringComparison.Ordinal))
            && type.GetGenericArguments().Any(IsRaw));

    private static string Show(Type type)
    {
        if (Nullable.GetUnderlyingType(type) is { } inner) { return Show(inner) + "?"; }
        if (type.IsArray) { return Show(type.GetElementType()!) + "[]"; }
        if (type.IsGenericType)
        {
            return type.Name[..type.Name.IndexOf('`', StringComparison.Ordinal)] + "<" + string.Join(",", type.GetGenericArguments().Select(Show)) + ">";
        }
        return type == typeof(string) ? "string" : type == typeof(ulong) ? "ulong" : type == typeof(long) ? "long" : type == typeof(int) ? "int" : type == typeof(byte) ? "byte" : type.Name;
    }
}
