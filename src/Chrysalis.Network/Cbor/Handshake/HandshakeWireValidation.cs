using Chrysalis.Codec.Types;
using SAIB.Cbor.Serialization;

namespace Chrysalis.Network.Cbor.Handshake;

// The generated list reader checks a definite item count against the range its type allows, and it also
// reads an indefinite-length array. A handshake message is a definite array of one exact length, so its
// original array headers are checked before it is interpreted.
internal static class HandshakeWireValidation
{
    internal static void Validate(HandshakeMessage message)
    {
        RequireArray(message, message is N2CAcceptVersion or N2NAcceptVersion ? 3 : 2);
        switch (message)
        {
            case N2CAcceptVersion accept:
                RequireArray(accept.VersionData, 2);
                break;
            case N2NAcceptVersion accept:
                ValidateVersionData(accept.VersionData);
                break;
            case Refuse refuse:
                RequireArray(refuse.Reason, refuse.Reason is VersionMismatch ? 2 : 3);
                break;
            case ProposeVersions propose:
                ValidateTable(propose.VersionTable);
                break;
            case N2CQueryReply reply:
                ValidateTable(reply.VersionTable);
                break;
            case N2NQueryReply reply:
                ValidateTable(reply.VersionTable);
                break;
            default:
                throw new FormatException("Unknown handshake message shape.");
        }
    }

    private static void ValidateTable(VersionTable table)
    {
        switch (table)
        {
            case N2CVersionTable n2c:
                foreach (KeyValuePair<N2CVersion, N2CVersionData> entry in n2c.Value)
                {
                    RequireArray(entry.Value, 2);
                }
                break;
            case N2NVersionTable n2n:
                foreach (KeyValuePair<N2NVersion, N2NVersionData> entry in n2n.Value)
                {
                    ValidateVersionData(entry.Value);
                }
                break;
            default:
                throw new FormatException("Unknown handshake version-table family.");
        }
    }

    private static void ValidateVersionData(N2NVersionData data) => RequireArray(data, 4);

    private static void RequireArray(CborRecord record, int arity)
    {
        CborReader reader = new(record.Raw.Span);
        reader.ReadBeginArray();
        if (reader.ReadSize() != arity)
        {
            throw new FormatException("Malformed fixed-arity handshake array.");
        }
    }
}
