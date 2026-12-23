using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Xml.Linq;
using Chrysalis.Codec;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Test;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core;
using Chrysalis.Codec.Types.Cardano.Core.Certificates;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types.Cardano.Core.Governance;
using Chrysalis.Codec.Types.Cardano.Core.Protocol;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Codec.Types.Cardano.Core.TransactionWitness;
using Chrysalis.Plutus.Types;
using Chrysalis.Tx.Builders;
using Chrysalis.Tx.Extensions;
using Chrysalis.Tx.Fees;
using Chrysalis.Tx.Models;
using Chrysalis.Tx.Models.Cbor;
using Chrysalis.Tx.Providers;
using Chrysalis.Tx.Test.Cli;
using Chrysalis.Tx.Test.Providers;
using Chrysalis.Wallet.Models.Keys;
using SAIB.Cbor.Serialization;
using Xunit;
using CodecPlutusData = Chrysalis.Codec.Types.Cardano.Core.Common.PlutusData;

namespace Chrysalis.Tx.Test;

public sealed class OfficialUnionTxTests
{
    [Fact]
    public void OptionalBuilderOutputsKeepPresenceSeparateFromTheirStorage()
    {
        TransactionBuilder builder = new();
        Assert.Null(builder.ChangeOutput);
        Assert.Null(builder.CollateralReturn);
        Assert.DoesNotContain(16, Keys(builder.Build().Body));

        TransactionOutput output = Funds.Output;
        _ = builder.AddOutput(output, isChange: true);
        _ = builder.SetCollateralReturn(output);
        Assert.Equal(output, Assert.NotNull(builder.ChangeOutput));
        Assert.Equal(output, Assert.NotNull(builder.CollateralReturn));
        Assert.Contains(16, Keys(builder.Build().Body));

        builder.ChangeOutputIndex = null;
        _ = builder.ClearCollateralReturn();
        Assert.Null(builder.ChangeOutput);
        Assert.Null(builder.CollateralReturn);
        Assert.DoesNotContain(16, Keys(builder.Build().Body));

        static int[] Keys(TransactionBody body)
        {
            CborReader reader = new(body.Raw.Span);
            reader.ReadBeginMap();
            int[] keys = new int[reader.ReadSize()];
            for (int i = 0; i < keys.Length; i++)
            {
                keys[i] = reader.ReadInt32();
                reader.SkipDataItem();
            }
            return keys;
        }
    }

    [Fact]
    public async Task LazyUnionCallersKeepTheirExceptionContracts()
    {
        PrivateKey key = new(new byte[32], new byte[32]);
        PrivateKey[] keys = [key];
        List<VKeyWitness> witnesses = [];
        Transaction missing = default;
        Transaction shelley = Transaction.Read(Convert.FromHexString("83A3008001800200A0F6"), Era.Shelley);
        _ = Assert.Throws<CborValidationException>(() => missing.Sign(key));
        _ = Assert.Throws<CborValidationException>(() => missing.Sign(keys));
        _ = Assert.Throws<CborValidationException>(() => missing.Sign([]));
        _ = Assert.Throws<CborValidationException>(() => missing.AddWitnesses(witnesses));
        string[] refusals = [Assert.Throws<InvalidOperationException>(() => shelley.Sign(key)).Message, Assert.Throws<InvalidOperationException>(() => shelley.Sign(keys)).Message, Assert.Throws<InvalidOperationException>(() => shelley.AddWitnesses(witnesses)).Message];
        Assert.All(refusals, text =>
        {
            Assert.StartsWith("Transaction type not supported: ", text, StringComparison.Ordinal);
            Assert.Contains("Shelley", text, StringComparison.Ordinal);
        });
        Assert.Equal(shelley, shelley.Sign([]));

        ProtocolParams pp = CliVectors.Load(CliVectors.Root).Parameters(CliVectors.G1);
        _ = Assert.Throws<ArgumentException>("tx", () => FeeEngine.MinFee(missing, pp));
        _ = Assert.Throws<CborValidationException>(() => FeeEngine.MinLovelace(default, 1));
        _ = Assert.Throws<CborValidationException>(() => FeeEngine.LeastValidCoin(default, 1));
        TransactionBuilder low = new();
        _ = low.AddOutput(default(TransactionOutput));
        _ = Assert.Throws<CborValidationException>(() => low.Build());
        TxBuilder high = new TxBuilder(new CliSnapshotProvider(pp, [Funds])).AddInput(Funds)
            .SetChangeAddress(CliSnapshotProvider.Bech32(Funds.Output));
        _ = high.AddOutput(default);
        _ = await Assert.ThrowsAsync<CborValidationException>(() => high.CompleteAsync(TestContext.Current.CancellationToken));

        _ = Assert.Throws<CborValidationException>(() => ProviderValues.CheckedOutput(default));
        ProviderException translated = Assert.Throws<ProviderException>(() => ProviderHttp.Map(
            default(TransactionOutput), ProviderValues.CheckedOutput, "Ouroboros", "GetUtxosAsync"));
        Assert.Equal("Ouroboros GetUtxosAsync: unusable response: CborValidationException", translated.Message);

        using StubHttpHandler stub = new(_ => StubHttpHandler.Json("unexpected request"));
        using Blockfrost provider = new("CANARY-test-project", NetworkType.Preview, url: "https://blockfrost.test/", handler: stub);
        using CancellationTokenSource cancellation = new();
        _ = await Assert.ThrowsAsync<CborValidationException>(() => provider.SubmitTransactionAsync(missing, cancellation.Token));
        Assert.Empty(stub.Requests);
        await cancellation.CancelAsync();
        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => provider.SubmitTransactionAsync(missing, cancellation.Token));
        Assert.Empty(stub.Requests);
    }

    private static readonly byte[] AddressBytes = [0x60, .. new byte[28]];
    private static readonly ResolvedInput Funds = new(
        TransactionInput.Create(new TxId(new byte[32]), 0),
        PostAlonzoTransactionOutput.Create(new AddressBytes(AddressBytes), Lovelace.Create(5_000_000)));

    [Fact]
    public void ToPlutusDataPreservesBoxedUnionAndReadsBoxedCases()
    {
        PlutusConstr constructor = PlutusConstr.Read(Convert.FromHexString("D8799F0102FF"));
        CodecPlutusData held = constructor;
        Assert.Same(held.Value, TxBuilder.ToPlutusData(held).Value);
        Assert.Equal(constructor.Raw.ToArray(), TxBuilder.ToPlutusData(constructor).Raw.ToArray());
        PlutusInt integer = PlutusInt.Create(5);
        CodecPlutusData reread = TxBuilder.ToPlutusData(integer);
        _ = Assert.IsType<PlutusUint64>(reread.Value);
        Assert.Equal(integer.Raw.ToArray(), reread.Raw.ToArray());
    }

    [Fact]
    public void DefaultPlutusDataCannotConvertToVm() =>
        Assert.Throws<CborValidationException>(() => ScriptContextBuilder.CodecPlutusDataToVm(default));

    [Fact]
    public async Task TemplateRejectsInvalidUnionAndUndecodableRedeemer()
    {
        ProtocolParams pp = CliVectors.Load(CliVectors.Root).Parameters(CliVectors.G1);
        TransactionTemplate<int> Template(ICborType data) => TransactionTemplateBuilder.Create<int>(new CliSnapshotProvider(pp, [Funds]))
            .SetChangeAddress(CliSnapshotProvider.Bech32(Funds.Output))
            .AddMint((options, ignored) =>
            {
                options.Policy = PolicyId.Parse(new string('1', 56));
                options.Assets["01"] = 1;
                _ = options.SetRedeemerBuilder(_ => data);
            })
            .Build(eval: false);
        _ = await Assert.ThrowsAsync<CborValidationException>(() => Template(default(CodecPlutusData))(0, TestContext.Current.CancellationToken));
        _ = await Assert.ThrowsAsync<CborDecodeException>(() => Template(CborString.Create("not Plutus data"))(0, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task TxBuilderAddVoteDelegationAndScriptContextDRepToPlutusDataCoverAllCases()
    {
        KeyHash keyHash = new([.. Enumerable.Repeat((byte)0x11, 28)]);
        ScriptHash scriptHash = new([.. Enumerable.Repeat((byte)0x22, 28)]);
        Credential delegator = Credential.Create(0, new Hash28(keyHash.AsSpan()));

        (DRep Union, string ExpectedLabel, long[] ExpectedTags)[] cases =
        [
            (DRepAddrKeyHash.Create(keyHash), "addr", [0, 0]),
            (DRepScriptHash.Create(scriptHash), "script", [0, 1]),
            (Abstain.Create(), "abstain", [1]),
            (DRepNoConfidence.Create(), "noconf", [2])
        ];

        ProtocolParams pp = new(
            44, 155381, null, 16384, null, null, null, null, null, null, null, null, null, null,
            4310, null, ExUnitPrices.Create(new CborRationalNumber(577, 10000), new CborRationalNumber(721, 10000000)),
            null, null, null, 150, 3, null, null, null, null, null, null, null, null, new CborRationalNumber(15, 1));
        string changeAddr = CliSnapshotProvider.Bech32(Funds.Output);

        foreach ((DRep drep, string label, long[] expectedTags) in cases)
        {
            Transaction built = await new TxBuilder(new CliSnapshotProvider(pp, [Funds]))
                .AddInput(Funds)
                .AddVoteDelegation(delegator, drep)
                .PayLovelace(changeAddr, 2_000_000)
                .SetChangeAddress(changeAddr)
                .CompleteAsync(TestContext.Current.CancellationToken);
            ConwayTransactionBody body = Assert.IsType<ConwayTransactionBody>(built.Body.Value);
            VoteDelegCert cert = Assert.IsType<VoteDelegCert>(Assert.Single(body.Certificates!.Value).Value);
            Assert.Equal(drep.Raw.ToArray(), cert.DRep.Raw.ToArray());
            Assert.True(cert.DRep.Equals(cert.DRep));

            UplcDataConstr txInfo = Assert.IsType<UplcDataConstr>(
                ScriptContextBuilder.BuildTxInfoV3(body, Assert.IsType<PostAlonzoTransactionWitnessSet>(built.Witnesses.Value), [Funds], SlotNetworkConfig.Preprod));
            UplcDataList certs = Assert.IsType<UplcDataList>(txInfo.Fields[5]);
            UplcDataConstr txCert = Assert.IsType<UplcDataConstr>(Assert.Single(certs.Values));
            Assert.Equal(2, (long)txCert.Tag);
            UplcDataConstr delegatee = Assert.IsType<UplcDataConstr>(txCert.Fields[1]);
            Assert.Equal(1, (long)delegatee.Tag);
            UplcDataConstr drepData = Assert.IsType<UplcDataConstr>(Assert.Single(delegatee.Fields));
            Assert.Equal(expectedTags[0], (long)drepData.Tag);
            if (expectedTags.Length == 2)
            {
                UplcDataConstr inner = Assert.IsType<UplcDataConstr>(Assert.Single(drepData.Fields));
                Assert.Equal(expectedTags[1], (long)inner.Tag);
            }
            else
            {
                Assert.Empty(drepData.Fields);
            }
            _ = label;
        }

        // Verify implicit conversion overload directly on TxBuilder.AddVoteDelegation and default(DRep) rejection in DRepToPlutusData.
        TxBuilder direct = new TxBuilder(new CliSnapshotProvider(pp, [Funds]))
            .AddVoteDelegation(delegator, Abstain.Create());
        Assert.NotNull(direct);

        // A wrongly built case keeps its stored bytes through CborSerializer.Serialize and is refused where its parent writes it.
        DRep wrong = new(Abstain.Read(Convert.FromHexString("8103")));
        Assert.Equal(Convert.FromHexString("8103"), CborSerializer.Serialize(wrong));
        _ = Assert.Throws<CborValidationException>(() => new TxBuilder(new CliSnapshotProvider(pp, [Funds])).AddVoteDelegation(delegator, wrong));

        AddressBytes address = new(AddressBytes);
        DatumHashOption wrongDatumCase = DatumHashOption.Read(Convert.FromHexString("82015820" + new string('0', 64)));
        DatumOption wrongDatum = wrongDatumCase;
        Assert.Equal(wrongDatumCase.Raw.ToArray(), CborSerializer.Serialize(wrongDatum));
        _ = Assert.Throws<CborValidationException>(() => PostAlonzoTransactionOutput.Create(address, Lovelace.Create(1), wrongDatum));
        _ = Assert.Throws<CborValidationException>(() => PostAlonzoTransactionOutput.Create(address, new OutputValue(default(Lovelace))));
        _ = Assert.Throws<CborValidationException>(() => AlonzoTransactionOutput.Create(address, default));
        Assert.Null(PostAlonzoTransactionOutput.Create(address, Lovelace.Create(1), new DatumOption?(default)).Datum);
        Assert.Null(PostAlonzoTransactionWitnessSet.Create(redeemers: new Redeemers?(default)).Redeemers);
        _ = Assert.Throws<CborValidationException>(() => PostAlonzoTransactionWitnessSet.Create(redeemers: new Redeemers(default(RedeemerList))));
        _ = Assert.Throws<CborValidationException>(() => MultiAssetExtensions.PolicyIds(default));
        _ = Assert.Throws<CborValidationException>(() => MultiAssetExtensions.TokenBundleByPolicyId(default, new string('a', 56)));
        _ = Assert.Throws<CborValidationException>(() => ScriptContextBuilder.ExtractRedeemers(new Redeemers?(default)));
        _ = Assert.Throws<CborValidationException>(() => FeeEngine.ScriptFee(new Redeemers?(default), pp));

        MethodInfo drepToPlutus = typeof(ScriptContextBuilder).GetMethod("DRepToPlutusData", BindingFlags.Static | BindingFlags.NonPublic)!;
        TargetInvocationException tie = Assert.Throws<TargetInvocationException>(() => drepToPlutus.Invoke(null, [default(DRep)]));
        _ = Assert.IsType<CborValidationException>(tie.InnerException);
        _ = await Assert.ThrowsAsync<CborValidationException>(() => new TxBuilder(new CliSnapshotProvider(pp, [Funds]))
            .AddInput(Funds).DeployScript(default).SetChangeAddress(changeAddr).CompleteAsync(TestContext.Current.CancellationToken));
        _ = Assert.Throws<CborValidationException>(() => ScriptExtensions.Version(default));
    }

    [Fact]
    public void SolutionHasZeroUnionBoxingAndOneCaseReadAcrossAll14Assemblies()
    {
        string repoRoot = FindRepoRoot();
        string config = ResolveBuildConfiguration();
        List<string> dllPaths = DiscoverShippedAssemblies(repoRoot, config);
        Assert.Equal(14, dllPaths.Count);

        foreach (string dllPath in dllPaths)
        {
            Assert.True(File.Exists(dllPath), $"Expected compiled assembly missing: {dllPath}");
        }

        HashSet<(string AssemblyName, string FullName)> unionTypes = CollectUnionTypes(dllPaths);
        Assert.Contains(("Chrysalis.Codec", "Chrysalis.Codec.Types.Cardano.Core.Governance.DRep"), unionTypes);
        Assert.Contains(("Chrysalis.Codec", "Chrysalis.Codec.Types.Cardano.Core.Block"), unionTypes);
        Assert.Contains(("Chrysalis.Codec", "Chrysalis.Codec.Types.Cardano.Core.Header.BlockHeaderBody"), unionTypes);
        Assert.Contains(("Chrysalis.Codec", "Chrysalis.Codec.Types.Cardano.Core.Transaction.Transaction"), unionTypes);
        Assert.Contains(("Chrysalis.Codec", "Chrysalis.Codec.Types.Cardano.Core.Transaction.TransactionBody"), unionTypes);
        Assert.Contains(("Chrysalis.Codec", "Chrysalis.Codec.Types.Cardano.Core.Transaction.TransactionOutput"), unionTypes);
        Assert.Contains(("Chrysalis.Codec", "Chrysalis.Codec.Types.Cardano.Core.TransactionWitness.TransactionWitnessSet"), unionTypes);
        Assert.Contains(("Chrysalis.Codec", "Chrysalis.Codec.Types.Cardano.Core.Protocol.Nonce"), unionTypes);
        Assert.Contains(("Chrysalis.Codec", "Chrysalis.Codec.Types.Cardano.Core.Certificates.Relay"), unionTypes);
        Assert.Contains(("Chrysalis.Codec", "Chrysalis.Codec.Types.Cardano.Core.Certificates.Target"), unionTypes);
        Assert.Contains(("Chrysalis.Codec", "Chrysalis.Codec.Types.Cardano.Core.Protocol.ProtocolParamUpdate"), unionTypes);
        Assert.Contains(("Chrysalis.Codec", "Chrysalis.Codec.Types.Cardano.Core.Certificates.Certificate"), unionTypes);
        Assert.Contains(("Chrysalis.Codec", "Chrysalis.Codec.Types.Cardano.Core.Governance.GovAction"), unionTypes);
        Assert.Contains(("Chrysalis.Codec", "Chrysalis.Codec.Types.Cardano.Core.Scripts.Script"), unionTypes);
        Assert.Contains(("Chrysalis.Codec", "Chrysalis.Codec.Types.Cardano.Core.Scripts.NativeScript"), unionTypes);
        Assert.Contains(("Chrysalis.Codec", "Chrysalis.Codec.Types.Cardano.Core.Transaction.TransactionMetadatum"), unionTypes);
        Assert.Contains(("Chrysalis.Codec", "Chrysalis.Codec.Types.Cardano.Core.AuxiliaryData"), unionTypes);
        Assert.Contains(("Chrysalis.Codec", "Chrysalis.Codec.Types.Cardano.Core.Common.OutputValue"), unionTypes);
        Assert.Contains(("Chrysalis.Codec", "Chrysalis.Codec.Types.Cardano.Core.Common.MultiAsset"), unionTypes);
        Assert.Contains(("Chrysalis.Codec", "Chrysalis.Codec.Types.Cardano.Core.Common.DatumOption"), unionTypes);
        Assert.Contains(("Chrysalis.Codec", "Chrysalis.Codec.Types.Cardano.Core.TransactionWitness.Redeemers"), unionTypes);
        Assert.Contains(("Chrysalis.Codec", "Chrysalis.Codec.Types.Cardano.Core.Common.PlutusData"), unionTypes);
        Assert.Contains(("Chrysalis.Codec", "Chrysalis.Codec.Types.Cardano.Core.Common.PlutusBigInt"), unionTypes);
        Assert.Contains(("Chrysalis.Codec", "Chrysalis.Codec.Types.Cardano.Core.Common.PlutusBool"), unionTypes);
        Assert.Contains(("Chrysalis.Codec", "Chrysalis.Codec.Types.CborPrimitive"), unionTypes);
        Assert.Contains(("Chrysalis.Codec", "Chrysalis.Codec.Types.Plutus.Address.PlutusCredential"), unionTypes);
        Assert.Contains(("Chrysalis.Codec", "Chrysalis.Codec.Types.Plutus.Address.Referenced`1"), unionTypes);
        Assert.Contains(("Chrysalis.Codec", "Chrysalis.Codec.Types.CborOption`1"), unionTypes);

        List<string> violations = [];
        foreach (string dllPath in dllPaths)
        {
            using FileStream fs = File.OpenRead(dllPath);
            using PEReader pe = new(fs);
            violations.AddRange(ScanAssembly(pe, unionTypes, Path.GetFileName(dllPath)));
        }

        Assert.True(violations.Count == 0,
            "Found forbidden union boxing or a second case read in shipped IL:" + Environment.NewLine + string.Join(Environment.NewLine, violations));
    }

    private static string FindRepoRoot()
    {
        for (DirectoryInfo? dir = new(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Chrysalis.slnx")))
            {
                return dir.FullName;
            }
        }
        throw new DirectoryNotFoundException("Could not locate Chrysalis.slnx from AppContext.BaseDirectory.");
    }

    private static string ResolveBuildConfiguration()
    {
        string baseDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string? parentName = new DirectoryInfo(baseDir).Parent?.Name;
        if (parentName is "Debug" or "Release")
        {
            return parentName;
        }
#if DEBUG
        return "Debug";
#else
        return "Release";
#endif
    }

    private static List<string> DiscoverShippedAssemblies(string repoRoot, string config)
    {
        XDocument slnx = XDocument.Load(Path.Combine(repoRoot, "Chrysalis.slnx"));
        List<string> results = [];
        foreach (XElement projectEl in slnx.Descendants("Project"))
        {
            string? relPath = projectEl.Attribute("Path")?.Value;
            if (string.IsNullOrEmpty(relPath) || !relPath.StartsWith("src/", StringComparison.Ordinal))
            {
                continue;
            }
            string fileStem = Path.GetFileNameWithoutExtension(relPath);
            if (fileStem.EndsWith(".Test", StringComparison.Ordinal)
                || fileStem.EndsWith("Tests", StringComparison.Ordinal)
                || fileStem == "Chrysalis.Codec.CodeGen")
            {
                continue;
            }
            string csprojPath = Path.Combine(repoRoot, relPath);
            XDocument csproj = XDocument.Load(csprojPath);
            string assemblyName = csproj.Descendants("AssemblyName").FirstOrDefault()?.Value ?? fileStem;
            string tfm = csproj.Descendants("TargetFramework").FirstOrDefault()?.Value ?? "net11.0";
            string projDir = Path.GetDirectoryName(csprojPath)!;
            results.Add(Path.Combine(projDir, "bin", config, tfm, assemblyName + ".dll"));
        }
        results.Sort(StringComparer.Ordinal);
        return results;
    }

    private static HashSet<(string AssemblyName, string FullName)> CollectUnionTypes(IEnumerable<string> dllPaths)
    {
        HashSet<(string AssemblyName, string FullName)> unions = [];
        foreach (string dllPath in dllPaths)
        {
            using FileStream fs = File.OpenRead(dllPath);
            using PEReader pe = new(fs);
            MetadataReader mr = pe.GetMetadataReader();
            string asmName = IlScanner.AssemblyNameOf(mr);
            foreach (TypeDefinitionHandle tdHandle in mr.TypeDefinitions)
            {
                TypeDefinition td = mr.GetTypeDefinition(tdHandle);
                foreach (CustomAttributeHandle caHandle in td.GetCustomAttributes())
                {
                    CustomAttribute ca = mr.GetCustomAttribute(caHandle);
                    string? attrTypeName = ResolveAttributeTypeFullName(mr, ca.Constructor);
                    if (attrTypeName == "System.Runtime.CompilerServices.UnionAttribute")
                    {
                        _ = unions.Add((asmName, IlScanner.GetTypeDefFullName(mr, tdHandle)));
                    }
                }
            }
        }
        return unions;
    }

    private static List<string> ScanAssembly(PEReader pe, HashSet<(string AssemblyName, string FullName)> unionTypes, string assemblyLabel)
    {
        MetadataReader mr = pe.GetMetadataReader();
        IlScanner.SignatureTypeProvider provider = new(IlScanner.AssemblyNameOf(mr), unionTypes);
        List<string> violations = [];

        foreach (IlScanner.Method method in IlScanner.Methods(pe, assemblyLabel))
        {
            // A union's Read, like ProtocolUpdateWire's, reads each case once: the case's own Read is the only walk of its bytes.
            string declaringName = method.Context.TypeName;
            bool readsEachCaseOnce = method.Context.MethodName == "Read"
                && (unionTypes.Contains((method.Context.AssemblyName, declaringName)) || declaringName == "Chrysalis.Codec.Types.Cardano.Core.Protocol.ProtocolUpdateWire");
            HashSet<string> casesRead = [];

            foreach (IlScanner.Instruction instruction in IlScanner.Instructions(method))
            {
                if (instruction.Op.Value == OpCodes.Call.Value)
                {
                    if (readsEachCaseOnce
                        && IlScanner.TryResolveMethodTarget(mr, MetadataTokens.EntityHandle(instruction.Token), provider, method.Context,
                            out IlScanner.TypeShape targetType, out string targetMethod)
                        && targetMethod == "Read"
                        && targetType.FullName != declaringName
                        && !casesRead.Add(targetType.FullName))
                    {
                        violations.Add($"{method.Label} IL_{instruction.Offset:X4}: second {targetType.FullName}::{targetMethod}");
                    }
                }
                else if (instruction.Op.Value == OpCodes.Box.Value)
                {
                    IlScanner.TypeShape boxedType = IlScanner.ResolveTypeHandle(mr, MetadataTokens.EntityHandle(instruction.Token), provider, method.Context);
                    if (boxedType.IsNullableUnion
                        || (boxedType.IsUnion && !IsSwitchExpressionExceptionTail(mr, method, instruction.Next, provider)))
                    {
                        violations.Add($"{method.Label} IL_{instruction.Offset:X4}: box {boxedType.FullName}");
                    }
                }
            }
        }
        return violations;
    }

    private static bool IsSwitchExpressionExceptionTail(MetadataReader mr, IlScanner.Method method, int nextIp, IlScanner.SignatureTypeProvider provider)
    {
        if (nextIp >= method.Il.Length)
        {
            return false;
        }

        IlScanner.Instruction next = IlScanner.DecodeInstruction(method.Il, nextIp, method.Label);
        if (next.Op.Value == OpCodes.Call.Value
            && IlScanner.TryResolveMethodTarget(mr, MetadataTokens.EntityHandle(next.Token), provider, method.Context, out IlScanner.TypeShape targetType, out string methodName)
            && targetType.FullName == "<PrivateImplementationDetails>"
            && methodName == "ThrowSwitchExpressionException")
        {
            return true;
        }

        if (next.Op.Value == OpCodes.Newobj.Value
            && IlScanner.TryResolveMethodTarget(mr, MetadataTokens.EntityHandle(next.Token), provider, method.Context, out IlScanner.TypeShape ctorType, out string ctorName)
            && ctorType.FullName == "System.Runtime.CompilerServices.SwitchExpressionException"
            && ctorName == ".ctor"
            && next.Next < method.Il.Length)
        {
            return IlScanner.DecodeInstruction(method.Il, next.Next, method.Label).Op.Value == OpCodes.Throw.Value;
        }

        return false;
    }

    private static string? ResolveAttributeTypeFullName(MetadataReader mr, EntityHandle ctorHandle)
    {
        if (ctorHandle.Kind == HandleKind.MemberReference)
        {
            EntityHandle parent = mr.GetMemberReference((MemberReferenceHandle)ctorHandle).Parent;
            if (parent.Kind == HandleKind.TypeReference)
            {
                return IlScanner.GetTypeRefFullName(mr, (TypeReferenceHandle)parent);
            }
            if (parent.Kind == HandleKind.TypeDefinition)
            {
                return IlScanner.GetTypeDefFullName(mr, (TypeDefinitionHandle)parent);
            }
        }
        else if (ctorHandle.Kind == HandleKind.MethodDefinition)
        {
            TypeDefinitionHandle td = mr.GetMethodDefinition((MethodDefinitionHandle)ctorHandle).GetDeclaringType();
            return IlScanner.GetTypeDefFullName(mr, td);
        }
        return null;
    }
}
