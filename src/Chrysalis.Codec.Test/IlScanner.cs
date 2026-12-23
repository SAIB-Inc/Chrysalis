using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

namespace Chrysalis.Codec.Test;

/// <summary>Reads compiled IL: the method bodies of an assembly, their instructions, and the full names of the types and methods the instructions name.</summary>
internal static class IlScanner
{
    internal readonly record struct GenericContext(string AssemblyName, string TypeName, string MethodName);

    internal readonly record struct TypeShape(string FullName, bool IsUnion, bool IsNullableUnion)
    {
        internal static TypeShape Unknown => new(string.Empty, false, false);
    }

    internal readonly record struct Instruction(OpCode Op, int Offset, int Next, int Token);

    internal sealed record Method(string Label, GenericContext Context, byte[] Il);

    internal static string AssemblyNameOf(MetadataReader mr) => mr.GetString(mr.GetAssemblyDefinition().Name);

    /// <summary>Every method of the assembly that has an IL body, labelled "assembly: Type.Method".</summary>
    /// <param name="pe">The assembly image.</param>
    /// <param name="assemblyLabel">The assembly's name in a label.</param>
    /// <returns>The methods in metadata order.</returns>
    internal static IEnumerable<Method> Methods(PEReader pe, string assemblyLabel)
    {
        MetadataReader mr = pe.GetMetadataReader();
        string thisAsm = AssemblyNameOf(mr);
        foreach (MethodDefinitionHandle handle in mr.MethodDefinitions)
        {
            MethodDefinition md = mr.GetMethodDefinition(handle);
            if (md.RelativeVirtualAddress == 0) { continue; }
            byte[]? il = pe.GetMethodBody(md.RelativeVirtualAddress).GetILBytes();
            if (il is null || il.Length == 0) { continue; }
            string declaringName = GetTypeDefFullName(mr, md.GetDeclaringType());
            string methodName = mr.GetString(md.Name);
            yield return new Method($"{assemblyLabel}: {declaringName}.{methodName}", new GenericContext(thisAsm, declaringName, methodName), il);
        }
    }

    /// <summary>The instructions of one method body, in order.</summary>
    /// <param name="method">The method body.</param>
    /// <returns>Each instruction with its offset, the offset after it and its metadata token.</returns>
    internal static IEnumerable<Instruction> Instructions(Method method)
    {
        int ip = 0;
        while (ip < method.Il.Length)
        {
            Instruction instruction = DecodeInstruction(method.Il, ip, method.Label);
            yield return instruction;
            ip = instruction.Next;
        }
    }

    internal static Instruction DecodeInstruction(ReadOnlySpan<byte> il, int ip, string ownerLabel)
    {
        int instrOffset = ip;
        bool isTwoByte = il[ip] == 0xFE;
        OpCode op = isTwoByte
            ? (++ip < il.Length ? CilOpcodeTable.TwoByte[il[ip++]] : throw new InvalidOperationException($"Truncated 0xFE opcode in {ownerLabel}"))
            : CilOpcodeTable.OneByte[il[ip++]];
        if (op.Name is null) { throw new InvalidOperationException($"Unknown CIL opcode at IL_{instrOffset:X4} in {ownerLabel}"); }

        int operandBytes;
        int token = 0;
        if (op.OperandType == OperandType.InlineNone) { operandBytes = 0; }
        else if (op.OperandType is OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar) { operandBytes = 1; }
        else if (op.OperandType == OperandType.InlineVar) { operandBytes = 2; }
        else if (op.OperandType is OperandType.InlineI or OperandType.InlineBrTarget or OperandType.ShortInlineR) { operandBytes = 4; }
        else if (op.OperandType is OperandType.InlineField or OperandType.InlineMethod or OperandType.InlineSig
            or OperandType.InlineString or OperandType.InlineTok or OperandType.InlineType)
        {
            operandBytes = 4;
            token = BinaryPrimitives.ReadInt32LittleEndian(il.Slice(ip, 4));
        }
        else if (op.OperandType is OperandType.InlineI8 or OperandType.InlineR) { operandBytes = 8; }
        else if (op.OperandType == OperandType.InlineSwitch)
        {
            int count = BinaryPrimitives.ReadInt32LittleEndian(il.Slice(ip, 4));
            operandBytes = checked(4 + (count * 4));
        }
        else { throw new NotSupportedException($"Unsupported operand type {op.OperandType} at IL_{instrOffset:X4} in {ownerLabel}"); }

        return new Instruction(op, instrOffset, ip + operandBytes, token);
    }

    internal static string GetTypeDefFullName(MetadataReader mr, TypeDefinitionHandle handle)
    {
        TypeDefinition td = mr.GetTypeDefinition(handle);
        string name = mr.GetString(td.Name);
        if (td.IsNested) { return GetTypeDefFullName(mr, td.GetDeclaringType()) + "+" + name; }
        string ns = mr.GetString(td.Namespace);
        return string.IsNullOrEmpty(ns) ? name : ns + "." + name;
    }

    internal static string GetTypeRefFullName(MetadataReader mr, TypeReferenceHandle handle)
    {
        TypeReference tr = mr.GetTypeReference(handle);
        string name = mr.GetString(tr.Name);
        if (tr.ResolutionScope.Kind == HandleKind.TypeReference) { return GetTypeRefFullName(mr, (TypeReferenceHandle)tr.ResolutionScope) + "+" + name; }
        string ns = mr.GetString(tr.Namespace);
        return string.IsNullOrEmpty(ns) ? name : ns + "." + name;
    }

    internal static TypeShape ResolveTypeHandle(MetadataReader mr, EntityHandle handle, SignatureTypeProvider provider, GenericContext gctx)
    {
        if (handle.Kind == HandleKind.TypeDefinition) { return provider.GetTypeFromDefinition(mr, (TypeDefinitionHandle)handle, 0); }
        if (handle.Kind == HandleKind.TypeReference) { return provider.GetTypeFromReference(mr, (TypeReferenceHandle)handle, 0); }
        return handle.Kind == HandleKind.TypeSpecification ? provider.GetTypeFromSpecification(mr, gctx, (TypeSpecificationHandle)handle, 0) : TypeShape.Unknown;
    }

    internal static bool TryResolveMethodTarget(
        MetadataReader mr, EntityHandle handle, SignatureTypeProvider provider, GenericContext gctx,
        out TypeShape declaringType, out string methodName)
    {
        if (handle.Kind == HandleKind.MethodDefinition)
        {
            MethodDefinition md = mr.GetMethodDefinition((MethodDefinitionHandle)handle);
            declaringType = provider.GetTypeFromDefinition(mr, md.GetDeclaringType(), 0);
            methodName = mr.GetString(md.Name);
            return true;
        }
        if (handle.Kind == HandleKind.MemberReference)
        {
            MemberReference mref = mr.GetMemberReference((MemberReferenceHandle)handle);
            declaringType = ResolveTypeHandle(mr, mref.Parent, provider, gctx);
            methodName = mr.GetString(mref.Name);
            return true;
        }
        if (handle.Kind == HandleKind.MethodSpecification)
        {
            MethodSpecification mspec = mr.GetMethodSpecification((MethodSpecificationHandle)handle);
            return TryResolveMethodTarget(mr, mspec.Method, provider, gctx, out declaringType, out methodName);
        }
        declaringType = TypeShape.Unknown;
        methodName = string.Empty;
        return false;
    }

    private static string GetTypeRefAssemblyName(MetadataReader mr, TypeReferenceHandle handle, string thisAssembly)
    {
        TypeReferenceHandle current = handle;
        while (true)
        {
            EntityHandle scope = mr.GetTypeReference(current).ResolutionScope;
            if (scope.Kind == HandleKind.AssemblyReference) { return mr.GetString(mr.GetAssemblyReference((AssemblyReferenceHandle)scope).Name); }
            if (scope.Kind != HandleKind.TypeReference) { return thisAssembly; }
            current = (TypeReferenceHandle)scope;
        }
    }

    /// <summary>Names each type by its full name and marks the types listed as unions, and a Nullable of one.</summary>
    /// <param name="thisAssembly">The assembly whose own types the unions list names under that assembly.</param>
    /// <param name="unionTypes">The assembly and full name of each union type.</param>
    internal sealed class SignatureTypeProvider(string thisAssembly, HashSet<(string AssemblyName, string FullName)> unionTypes)
        : ISignatureTypeProvider<TypeShape, GenericContext>
    {
        public TypeShape GetPrimitiveType(PrimitiveTypeCode typeCode) => new(typeCode.ToString(), false, false);

        public TypeShape GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind)
        {
            string fullName = GetTypeDefFullName(reader, handle);
            return new(fullName, unionTypes.Contains((thisAssembly, fullName)), false);
        }

        public TypeShape GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind)
        {
            string asmName = GetTypeRefAssemblyName(reader, handle, thisAssembly);
            string fullName = GetTypeRefFullName(reader, handle);
            return new(fullName, unionTypes.Contains((asmName, fullName)), false);
        }

        public TypeShape GetSZArrayType(TypeShape elementType) => new(elementType.FullName + "[]", false, false);

        public TypeShape GetArrayType(TypeShape elementType, ArrayShape shape) =>
            new($"{elementType.FullName}[{new string(',', Math.Max(0, shape.Rank - 1))}]", false, false);

        public TypeShape GetByReferenceType(TypeShape elementType) => new(elementType.FullName + "&", false, false);

        public TypeShape GetGenericInstantiation(TypeShape genericType, ImmutableArray<TypeShape> typeArguments)
        {
            string args = string.Join(", ", typeArguments.Select(static a => a.FullName));
            bool isNullableUnion = genericType.FullName == "System.Nullable`1" && typeArguments.Length == 1 && typeArguments[0].IsUnion;
            return new($"{genericType.FullName}<{args}>", genericType.IsUnion, isNullableUnion);
        }

        public TypeShape GetPointerType(TypeShape elementType) => new(elementType.FullName + "*", false, false);

        public TypeShape GetFunctionPointerType(MethodSignature<TypeShape> signature) => new("fn*", false, false);

        public TypeShape GetGenericMethodParameter(GenericContext genericContext, int index) => new($"!!{index}", false, false);

        public TypeShape GetGenericTypeParameter(GenericContext genericContext, int index) => new($"!{index}", false, false);

        public TypeShape GetModifiedType(TypeShape modifier, TypeShape unmodifiedType, bool isRequired) => unmodifiedType;

        public TypeShape GetPinnedType(TypeShape elementType) => elementType;

        public TypeShape GetTypeFromSpecification(MetadataReader reader, GenericContext genericContext, TypeSpecificationHandle handle, byte rawTypeKind) =>
            reader.GetTypeSpecification(handle).DecodeSignature(this, genericContext);
    }

    private static class CilOpcodeTable
    {
        internal static readonly OpCode[] OneByte = new OpCode[256];
        internal static readonly OpCode[] TwoByte = new OpCode[256];

        static CilOpcodeTable()
        {
            foreach (FieldInfo field in typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
            {
                if (field.GetValue(null) is OpCode op)
                {
                    ushort raw = unchecked((ushort)op.Value);
                    if (op.Size == 1) { OneByte[raw] = op; }
                    else if (op.Size == 2 && (raw >> 8) == 0xFE) { TwoByte[raw & 0xFF] = op; }
                }
            }
        }
    }
}
