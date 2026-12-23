using System.Buffers;
using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using Chrysalis.Network.Core;

namespace Chrysalis.Network.Multiplexer;

/// <summary>
/// Provides methods for encoding and decoding MuxSegments.
/// </summary>
/// <remarks>
/// The codec implements a binary protocol with the following header format:
/// - 4 bytes: Transmission time (uint32, big endian)
/// - 2 bytes: Protocol ID and mode flag (uint16, big endian, high bit = mode)
/// - 2 bytes: Payload length (uint16, big endian)
/// </remarks>
public static class MuxSegmentCodec
{
    /// <summary>
    /// Encodes a MuxSegment into a binary representation.
    /// </summary>
    /// <param name="segment">The segment to encode.</param>
    /// <returns>A sequence containing the binary representation of the segment.</returns>
    /// <exception cref="ArgumentException">The payload's length differs from the header's payload length.</exception>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ReadOnlySequence<byte> Encode(MuxSegment segment)
    {
        ArgumentNullException.ThrowIfNull(segment);

        MuxSegmentHeader header = segment.Header;
        if (segment.Payload.Length != header.PayloadLength)
        {
            throw new ArgumentException("The payload's length differs from the header's payload length.", nameof(segment));
        }
        byte[] result = new byte[ProtocolConstants.SegmentHeaderSize + header.PayloadLength];
        WriteHeader(result, header.TransmissionTime, header.ProtocolId, header.PayloadLength, header.Mode);
        if (header.PayloadLength > 0 && !segment.Payload.IsEmpty)
        {
            segment.Payload.CopyTo(result.AsSpan(ProtocolConstants.SegmentHeaderSize));
        }
        return new ReadOnlySequence<byte>(result);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void WriteHeader(Span<byte> span, uint transmissionTime, ProtocolType protocolId, ushort payloadLength, bool responder)
    {
        BinaryPrimitives.WriteUInt32BigEndian(span, transmissionTime);
        ushort protocolIdAndMode = (ushort)protocolId;
        if (responder) { protocolIdAndMode |= 0x8000; }
        BinaryPrimitives.WriteUInt16BigEndian(span.Slice(4, 2), protocolIdAndMode);
        BinaryPrimitives.WriteUInt16BigEndian(span.Slice(6, 2), payloadLength);
    }

    /// <summary>
    /// Decodes the first 8 bytes of a binary sequence into a MuxSegmentHeader, in however many segments they lie.
    /// </summary>
    /// <param name="headerSequence">The binary sequence that starts with the header; bytes after the first 8 are not read.</param>
    /// <returns>The decoded MuxSegmentHeader.</returns>
    /// <exception cref="ArgumentException">The sequence holds fewer than 8 bytes.</exception>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static MuxSegmentHeader DecodeHeader(in ReadOnlySequence<byte> headerSequence)
    {
        if (headerSequence.Length < ProtocolConstants.SegmentHeaderSize)
        {
            throw new ArgumentException("The sequence holds fewer than 8 bytes, the size of a segment header.", nameof(headerSequence));
        }

        ReadOnlySpan<byte> first = headerSequence.FirstSpan;
        if (first.Length >= ProtocolConstants.SegmentHeaderSize)
        {
            return DecodeHeaderSpan(first);
        }

        Span<byte> buf = stackalloc byte[ProtocolConstants.SegmentHeaderSize];
        headerSequence.Slice(0, ProtocolConstants.SegmentHeaderSize).CopyTo(buf);
        return DecodeHeaderSpan(buf);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static MuxSegmentHeader DecodeHeaderSpan(ReadOnlySpan<byte> span)
    {
        ReadHeader(span, out uint transmissionTime, out ProtocolType protocolId, out ushort payloadLength, out bool mode);
        return new(transmissionTime, protocolId, payloadLength, mode);
    }

    internal static void ReadHeader(ReadOnlySpan<byte> span, out uint transmissionTime, out ProtocolType protocolId, out ushort payloadLength, out bool mode)
    {
        transmissionTime = BinaryPrimitives.ReadUInt32BigEndian(span);
        ushort protocolIdAndMode = BinaryPrimitives.ReadUInt16BigEndian(span.Slice(4, 2));
        mode = (protocolIdAndMode & 0x8000) != 0;
        protocolId = (ProtocolType)(protocolIdAndMode & 0x7FFF);
        payloadLength = BinaryPrimitives.ReadUInt16BigEndian(span.Slice(6, 2));
    }
}
