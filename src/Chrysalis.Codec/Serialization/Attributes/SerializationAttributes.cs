using System.Globalization;

namespace Chrysalis.Codec.Serialization.Attributes;

/// <summary>
/// Marks a type for CBOR serialization code generation. Required on all types that participate
/// in CBOR serialization. Combine with <see cref="CborConstrAttribute"/>, <see cref="CborMapAttribute"/>,
/// <see cref="CborListAttribute"/>, or <see cref="CborUnionAttribute"/> to specify the encoding format.
/// A settable property the generator neither writes nor reads, such as one in the body of a record without
/// <see cref="CborOrderAttribute"/> or <see cref="CborPropertyAttribute"/>, or one inherited from a base type, is named by warning CHCB019;
/// a <see cref="CborListAttribute"/>, <see cref="CborMapAttribute"/> or <see cref="CborConstrAttribute"/> record or struct that declares settable properties but writes no field fails with error CHCB028.
/// A decoded value that keeps the bytes it was read from in <c>Raw</c> writes them again, even when a <c>List</c>, <c>Dictionary</c>, <c>byte[]</c> or settable
/// object inside it was changed in place: that change is not seen, and no error says so. To write it, replace the member by <c>with</c>, or build a new value with <c>Create</c>.
/// <example>
/// <code>
/// [CborSerializable]
/// [CborConstr(0)]
/// public partial record MyDatum(long Amount, byte[] Owner) : CborRecord;
/// </code>
/// </example>
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct | AttributeTargets.Interface, Inherited = false, AllowMultiple = false)]
public sealed class CborSerializableAttribute : Attribute;

/// <summary>
/// Encodes the type as a CBOR map (major type 5). Each property becomes a key-value pair.
/// Use <see cref="CborPropertyAttribute"/> on properties to specify map keys.
/// <example>
/// <code>
/// [CborSerializable]
/// [CborMap]
/// public partial record TransactionBody(
///     [CborProperty(0)] CborList&lt;TransactionInput&gt; Inputs,
///     [CborProperty(1)] CborList&lt;TransactionOutput&gt; Outputs,
///     [CborProperty(2)] ulong Fee
/// ) : CborRecord;
/// </code>
/// </example>
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct, Inherited = false, AllowMultiple = false)]
public sealed class CborMapAttribute : Attribute;

/// <summary>
/// Marks a property or parameter as nullable in CBOR serialization.
/// When the value is null, it is encoded as CBOR null rather than being omitted.
/// </summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Parameter, Inherited = false, AllowMultiple = false)]
public sealed class CborNullableAttribute : Attribute;

/// <summary>
/// Encodes the type as a CBOR array (major type 4). Properties are encoded positionally.
/// <example>
/// <code>
/// [CborSerializable]
/// [CborList]
/// public partial record TransactionInput(ReadOnlyMemory&lt;byte&gt; TransactionId, uint Index) : CborRecord;
/// </code>
/// </example>
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct, Inherited = false, AllowMultiple = false)]
public sealed class CborListAttribute : Attribute;

/// <summary>
/// Marks a CBOR union (sum type) for source generation.
/// For a C# 15 <c>union</c> declaration, list the case types once in the declaration and mark it with
/// <c>[CborSerializable]</c> and <c>[CborUnion]</c>; the generator adds the rest of the type:
/// <example>
/// <code>
/// [CborSerializable, CborUnion]
/// public readonly partial union MyUnion(CaseA, CaseB) : ICborType;
/// </code>
/// A lazy union is a <c>[Union]</c> struct that names its case types: <c>[CborSerializable, CborUnion(typeof(CaseA), typeof(CaseB)), Union]</c> on a
/// <c>public readonly partial struct MyUnion : ICborType;</c>. Its cases are record structs of the same assembly, list-shaped or integer-keyed maps.
/// Legacy form: on an interface or abstract record hierarchy, mark each concrete subtype with its own
/// encoding attribute:
/// <code>
/// [CborSerializable]
/// [CborUnion]
/// public partial interface IValue : ICborType;
///
/// [CborSerializable]
/// public partial record struct Lovelace : IValue
/// {
///     public partial ulong Amount { get; }
/// }
///
/// [CborSerializable]
/// [CborList]
/// public partial record struct LovelaceWithMultiAsset : IValue
/// {
///     public partial ulong Amount { get; }
///     public partial MultiAssetOutput MultiAsset { get; }
/// }
/// </code>
/// </example>
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct | AttributeTargets.Interface, Inherited = false, AllowMultiple = false)]
public sealed class CborUnionAttribute(params Type[] cases) : Attribute
{
    /// <summary>Gets the case types of a lazy union, in the order of its case numbers; empty for every other form.</summary>
    public Type[] Cases { get; } = cases;
}

/// <summary>
/// Encodes the type as a Plutus-style constructor (CBOR tag 121+ wrapping an array of fields).
/// Used for Plutus datum and redeemer types. The constructor index maps to the Plutus
/// constructor tag: index 0 = tag 121, index 1 = tag 122, etc.
/// The form without an index, or with index -1, is for a type that reads any constructor: it keeps the index
/// it read, and its one field must be a list, which is then the array of fields, as in <c>PlutusConstr</c>;
/// any other fields are error CHCB014.
/// A byte string in its fields, or in a list or map field, is written in 64-byte chunks when it is
/// longer than 64 bytes, as the ledger requires (see <see cref="CborSizeAttribute"/>). Three kinds stay
/// in one piece: those inside another generic type, such as <c>Some&lt;byte[]&gt;</c> or
/// <c>CborList&lt;byte[]&gt;</c> (warning CHCB004); a field whose type is a type parameter; and those
/// inside a <c>[CborList]</c> or <c>[CborMap]</c> type used in the datum. Use <c>PlutusBoundedBytes</c> there.
/// <example>
/// <code>
/// // Simple datum with constructor 0:
/// [CborSerializable]
/// [CborConstr(0)]
/// public partial record MyDatum(long Amount, PlutusBool IsActive) : CborRecord;
///
/// // Redeemer with constructor 1:
/// [CborSerializable]
/// [CborConstr(1)]
/// public partial record CancelRedeemer() : CborRecord;
///
/// // Union with multiple constructors:
/// [CborSerializable]
/// [CborUnion]
/// public partial interface IAction : ICborType;
///
/// [CborSerializable]
/// [CborConstr(0)]
/// public partial record Buy(long Price) : CborRecord, IAction;
///
/// [CborSerializable]
/// [CborConstr(1)]
/// public partial record Sell() : CborRecord, IAction;
/// </code>
/// </example>
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct | AttributeTargets.Interface, Inherited = false, AllowMultiple = false)]
public sealed class CborConstrAttribute : Attribute
{
    public CborConstrAttribute() => ConstructorIndex = -1;
    public CborConstrAttribute(int constructorIndex) => ConstructorIndex = constructorIndex;
    public int ConstructorIndex { get; }
}

/// <summary>
/// Wraps the encoded value in a CBOR semantic tag (major type 6).
/// <example>
/// <code>
/// [CborSerializable]
/// [CborTag(30)]  // Rational number tag
/// [CborList]
/// public partial record CborRationalNumber(ulong Numerator, ulong Denominator) : CborRecord;
/// </code>
/// </example>
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct | AttributeTargets.Interface, Inherited = false, AllowMultiple = false)]
public sealed class CborTagAttribute(int tag) : Attribute
{
    public int Tag { get; } = tag;
}

/// <summary>
/// Specifies the numeric index for union variant disambiguation.
/// Used with <see cref="CborUnionAttribute"/> when variants are identified by position.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct, Inherited = false, AllowMultiple = false)]
public sealed class CborIndexAttribute(int index) : Attribute
{
    public int Index { get; } = index;
}

/// <summary>
/// Specifies the serialization order for a property or parameter within an array-encoded type.
/// Declare members in [CborOrder] order, members without [CborOrder] last, in one declaration (CHCB011 refuses otherwise);
/// a type of any shape whose members come from more than one partial declaration is written in that order, and each of its members needs one,
/// a positional record's parameters too (CHCB027).
/// </summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Parameter, Inherited = false, AllowMultiple = false)]
public sealed class CborOrderAttribute(int order) : Attribute
{
    public int Order { get; } = order;
}

/// <summary>
/// Specifies the map key for a property in a <see cref="CborMapAttribute"/>-encoded type.
/// Accepts either a string key or integer key.
/// <example>
/// <code>
/// [CborSerializable]
/// [CborMap]
/// public partial record PostAlonzoTransactionOutput(
///     [CborProperty(0)] AddressBytes Address,
///     [CborProperty(1)] OutputValue Amount,
///     [CborProperty(2)] DatumOption? Datum,
///     [CborProperty(3)] CborEncodedValue? ScriptRef
/// ) : CborRecord, ICborType; // listed as a case of the TransactionOutput union
/// </code>
/// </example>
/// </summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Parameter, Inherited = false, AllowMultiple = false)]
public sealed class CborPropertyAttribute : Attribute
{
    public string Key { get; }
    public int? IntKey { get; }

    public CborPropertyAttribute(string key)
    {
        Key = key;
        IntKey = null;
    }

    public CborPropertyAttribute(int key)
    {
        Key = key.ToString(CultureInfo.InvariantCulture);
        IntKey = key;
    }
}

/// <summary>
/// Marks a <c>public readonly partial struct</c> as a fixed-size hash or id: a value that owns exactly
/// <paramref name="size"/> bytes. The generator adds the storage, content equality, bytewise order, hex
/// <c>Parse</c> and <c>ToString</c>, and the byte-string reader and writer of the codec.
/// </summary>
/// <param name="size">The number of bytes, from 1 to 64.</param>
[AttributeUsage(AttributeTargets.Struct, Inherited = false, AllowMultiple = false)]
public sealed class CborHashAttribute(int size) : Attribute
{
    /// <summary>The number of bytes the value owns.</summary>
    public int Size { get; } = size;
}

/// <summary>
/// Sets the chunk size of a byte string: one longer than this is written as an indefinite byte
/// string of chunks of this size, and one that fits as a single string; a size below 1 refuses a
/// longer one when it is written. It applies to a byte string property and to the byte strings in
/// a list or map property. In a <see cref="CborConstrAttribute"/> type, byte strings without it
/// use 64, the ledger's limit for Plutus data.
/// </summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Parameter, Inherited = false, AllowMultiple = false)]
public sealed class CborSizeAttribute(int size) : Attribute
{
    public int Size { get; } = size;
}

/// <summary>
/// Forces indefinite-length (break-terminated) encoding of a CBOR array or map: the one a <see cref="CborListAttribute"/>, <see cref="CborConstrAttribute"/>
/// or <see cref="CborMapAttribute"/> type writes, or the one a list or map member writes; such a member is then read only in the indefinite form,
/// and a definite header is refused.
/// On a class, though not on a record, it also binds every list and map member of the class, as if each carried it.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct | AttributeTargets.Interface | AttributeTargets.Property | AttributeTargets.Parameter, Inherited = false, AllowMultiple = false)]
public sealed class CborIndefiniteAttribute : Attribute;

/// <summary>
/// Forces definite-length encoding. Give it no size: the length is always the count of what is written, and on a type
/// with members a size other than their count is error CHCB020.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct | AttributeTargets.Interface | AttributeTargets.Property | AttributeTargets.Parameter, Inherited = false, AllowMultiple = false)]
public sealed class CborDefiniteAttribute : Attribute
{
    public CborDefiniteAttribute() { }
    public CborDefiniteAttribute(int size) => Size = size;
    public int? Size { get; }
}

/// <summary>
/// Shorthand for <c>[CborSerializable] [CborConstr(N)]</c>. Marks a type as a Plutus data
/// constructor with the given index. Ideal for defining Plutus datums and redeemers.
/// <example>
/// <code>
/// // Instead of:
/// [CborSerializable]
/// [CborConstr(0)]
/// public partial record MyDatum(long Amount, byte[] Owner) : CborRecord;
///
/// // Write:
/// [PlutusData(0)]
/// public partial record MyDatum(long Amount, byte[] Owner) : CborRecord;
/// </code>
/// </example>
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct, Inherited = false, AllowMultiple = false)]
public sealed class PlutusDataAttribute(int constructorIndex) : Attribute
{
    public int ConstructorIndex { get; } = constructorIndex;
}

/// <summary>
/// Provides hints for deserializing union-typed properties where the concrete type depends
/// on a sibling property's value.
/// </summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Parameter, Inherited = false, AllowMultiple = true)]
public sealed class CborUnionHintAttribute(string discriminantProperty, int discriminantValue, Type concreteType) : Attribute
{
    public string DiscriminantProperty { get; } = discriminantProperty;
    public int DiscriminantValue { get; } = discriminantValue;
    public Type ConcreteType { get; } = concreteType;
}

// Marks a lazy Cardano array field whose text encoding depends on the ledger version.
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
internal sealed class CborLedgerTextAttribute : Attribute;
