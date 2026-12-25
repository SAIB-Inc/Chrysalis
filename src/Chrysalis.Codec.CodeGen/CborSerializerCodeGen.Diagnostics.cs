using Microsoft.CodeAnalysis;

namespace Chrysalis.Codec.CodeGen;

public sealed partial class CborSerializerCodeGen
{
    private static readonly DiagnosticDescriptor UnknownUnionShape = new(
        "CHCB001", "Union case cannot be inferred", "Union '{0}' has no context-free discriminator for these cases, so its Read throws on every input; give the cases [CborTag] or [CborIndex], or declare Read(ReadOnlyMemory<byte>, out int) on the union",
        "Chrysalis.Codec", DiagnosticSeverity.Warning, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor OverlappingUnionShape = new(
        "CHCB002", "Union case shapes overlap", "Union '{0}' has cases whose wire shapes overlap: bytes that fit more than one case are rejected or read as one of them, so a value may not read back as the case that wrote it",
        "Chrysalis.Codec", DiagnosticSeverity.Info, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor InvalidDeclaredUnionReader = new(
        "CHCB003", "Invalid declared union reader",
        "Union '{0}' must declare public static Read(ReadOnlyMemory<byte>, out int) returning a non-null union value, and leave Read(ReadOnlyMemory<byte>) to the generator",
        "Chrysalis.Codec", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor UnchunkedPlutusBytes = new(
        "CHCB004", "Plutus data bytes written in one piece",
        "Field '{0}' has byte strings inside a generic type, which are written in one piece and refused by the ledger over 64 bytes; use PlutusBoundedBytes there",
        "Chrysalis.Codec", DiagnosticSeverity.Warning, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor InvalidOfficialUnionDeclaration = new(
        "CHCB005", "Invalid official union declaration",
        "Official union '{0}' must be a public top-level readonly partial union declaration implementing ICborType, without [CborMap], [CborList], [CborConstr], or [PlutusData]",
        "Chrysalis.Codec", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor InvalidOfficialUnionCaseList = new(
        "CHCB006", "Invalid official union case list",
        "Official union '{0}' has an invalid case list: {1}",
        "Chrysalis.Codec", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor InvalidOfficialUnionCaseType = new(
        "CHCB007", "Invalid official union case type",
        "Case type '{1}' of official union '{0}' must be a concrete non-union type implementing ICborType with provable wire shape and either annotated with [CborSerializable]/[PlutusData] or declaring public static Read and Write methods",
        "Chrysalis.Codec", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor InvalidHashDeclaration = new(
        "CHCB008", "Invalid hash type declaration",
        "Hash type '{0}' must be a public top-level readonly partial struct that is not generic, with a [CborHash] size from 1 to 64, and without [CborSerializable] or [PlutusData]",
        "Chrysalis.Codec", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor InvalidLazyUnion = new(
        "CHCB009", "Invalid lazy union",
        "Lazy union '{0}' cannot be built: {1}",
        "Chrysalis.Codec", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor InvalidClosedUnionDiscovery = new(
        "CHCB010", "Closed CBOR union discovery failed",
        "Closed union '{0}' cannot be built: {1}",
        "Chrysalis.Codec", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor OutOfOrderFields = new(
        "CHCB011", "Out-of-order [CborOrder] fields", "Field '{0}' of '{1}' has [CborOrder({2})] but follows field '{3}', which has {4}; declare the fields of '{1}' in [CborOrder] order, fields without [CborOrder] last",
        "Chrysalis.Codec", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor NullableConstrField = new(
        "CHCB012", "Constructor field that can be null",
        "Field '{0}' of '{1}' can be null, which Plutus data cannot hold: a null would be left out, moving the fields after it, or written as CBOR null; use CborOption<T>",
        "Chrysalis.Codec", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor NonPlutusConstrField = new(
        "CHCB013", "Constructor field that Plutus data cannot hold",
        "Field '{0}' of '{1}' writes a {2}, which Plutus data cannot hold; use PlutusBool, or the value's bytes (byte[] or PlutusBoundedBytes)",
        "Chrysalis.Codec", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor LooseConstrFields = new(
        "CHCB014", "Constructor without an index whose fields are not one list",
        "Constructor '{0}' has no index, so its fields would follow the tag with no array round them, which is not Plutus data; give it an index, or one list field that holds the constructor's fields, as PlutusConstr has",
        "Chrysalis.Codec", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor GenericTypeValidator = new(
        "CHCB015", "Validator of another construction of a generic type",
        "Validator '{0}' checks '{1}', not the generic type '{2}' itself, so the generated reader of '{2}' would never run it; declare the validator inside '{2}', as a validator of '{2}'",
        "Chrysalis.Codec", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor SecondValidator = new(
        "CHCB016", "Second validator of one type",
        "Validator '{0}' is a second validator of '{2}' beside '{1}', and the generated code runs only one; join their checks in one validator",
        "Chrysalis.Codec", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor UnheldListIndex = new(
        "CHCB017", "First member that cannot hold the [CborIndex]",
        "The first member of '{0}' holds its [CborIndex({1})], but {2}, so no index would be written or checked; declare an int, long, uint or ulong member first",
        "Chrysalis.Codec", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor UnansweredParameter = new(
        "CHCB018", "Constructor parameter that no member answers",
        "Read passes each member of '{1}' to the constructor parameter of its name, the case aside, but no member is named '{0}'; name the parameter after the member it takes",
        "Chrysalis.Codec", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor LeftOutMember = new(
        "CHCB019", "Settable member the generator leaves out",
        "Property '{0}'{2} of '{1}' can be set, but the generator neither writes nor reads it, so its value is lost in a round trip through CBOR; make it a field of '{1}', or, in a record, a computed property",
        "Chrysalis.Codec", DiagnosticSeverity.Warning, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor WrongDefiniteSize = new(
        "CHCB020", "[CborDefinite] size that is not the member count",
        "'{0}' has [CborDefinite({1})] but {2} members; remove the size, as [CborDefinite] counts the members itself",
        "Chrysalis.Codec", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor UnkeyedMapMember = new(
        "CHCB021", "Map member without a key of the map's kind",
        "Member '{0}' of the {2}-keyed map '{1}' has no {2} key, and a map's first member sets the kind of key for all; give it one with [CborProperty]",
        "Chrysalis.Codec", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor ShapelessMembers = new(
        "CHCB022", "Type of several members without a shape attribute",
        "'{0}' has more than one member but no shape attribute, so it has no wire form; give it [CborList], [CborMap] or [CborConstr], or keep one member for it to wrap",
        "Chrysalis.Codec", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor RecordStructParameters = new(
        "CHCB023", "Record struct with a parameter list",
        "Record struct '{0}' declares members in a parameter list, whose properties the compiler implements and the generator cannot; declare each member as `public partial T X {{ get; }}` instead",
        "Chrysalis.Codec", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor SharedMapKey = new(
        "CHCB024", "Two members with one [CborProperty] key",
        "Member '{0}' of the map '{1}' has the key {2}, which member '{3}' has before it, and a map reads each key into one member; give '{0}' a key of its own with [CborProperty]",
        "Chrysalis.Codec", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor EarlyUnionHint = new(
        "CHCB026", "[CborUnionHint] declared before its discriminant member",
        "Member '{0}' of '{1}' has a [CborUnionHint] on '{2}', which comes after it, so the generated code would switch on '{2}' before reading it; move '{0}' after '{2}'",
        "Chrysalis.Codec", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor UnorderedPartMember = new(
        "CHCB027", "Member without [CborOrder] in a type of several parts",
        "Member '{0}' of '{1}' has no [CborOrder], but the members of '{1}' come from more than one part, so the order of the files would decide its place in the encoding; give every member of '{1}' a [CborOrder]",
        "Chrysalis.Codec", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor UnwrittenRecord = new(
        "CHCB028", "Type that writes none of its settable properties",
        "Type '{0}' writes none of its settable properties ({1}), so it would be written with no field and their values lost; make them parameters of a record (partial properties in a record struct), or computed properties",
        "Chrysalis.Codec", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor TaggedUnion = new(
        "CHCB029", "[CborTag] on a union",
        "Union '{0}' has [CborTag({1})], but a union is written and read by its cases, so the tag would be neither written nor asked for; give the tag to the cases, or remove it",
        "Chrysalis.Codec", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor SecondShape = new(
        "CHCB030", "Second shape attribute on one type",
        "'{0}' has more than one of [CborMap], [CborList], [CborUnion], [CborConstr] and [PlutusData], and only one of them would give its wire form; keep the one its data has",
        "Chrysalis.Codec", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor SharedPartOrder = new(
        "CHCB031", "Two members with one [CborOrder] number in a type of several parts",
        "Member '{0}' of '{1}' has [CborOrder({2})], as member '{3}' has, and the members of '{1}' come from more than one part, so where the two are declared would decide which comes first in the encoding; give '{0}' a number of its own",
        "Chrysalis.Codec", DiagnosticSeverity.Error, isEnabledByDefault: true);
}
