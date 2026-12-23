using System.Buffers.Binary;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Chrysalis.Network.Core;
using Xunit;

namespace Chrysalis.Network.Tests.Receive;

internal sealed record ReceiveSegment(int Index, ProtocolType Protocol, byte[] Payload, int WireEnd);
internal sealed record ReceiveMessage(ProtocolType Protocol, byte[] Bytes, int LastSegment);

// The expected segments and messages are built from the generator's cuts, never by asking the scanner or assembler.
internal sealed class ReceiveSchedule(string name)
{
    internal string Name { get; } = name;
    internal List<ReceiveSegment> Segments { get; } = [];
    internal List<ReceiveMessage> Messages { get; } = [];
    internal List<byte> Wire { get; } = [];

    internal void Stream(ProtocolType protocol, IReadOnlyList<byte[]> messages, params int[] cuts)
    {
        byte[] bytes = [.. messages.SelectMany(message => message)];
        int offset = 0;
        int messageEnd = 0;
        int messageIndex = 0;
        foreach (int size in cuts)
        {
            Assert.InRange(size, 0, ushort.MaxValue);
            Segment(protocol, bytes.AsSpan(offset, size).ToArray());
            offset += size;
            while (messageIndex < messages.Count && messageEnd + messages[messageIndex].Length <= offset)
            {
                byte[] message = messages[messageIndex++];
                messageEnd += message.Length;
                Messages.Add(new(protocol, message, Segments.Count - 1));
            }
        }
        Assert.Equal(bytes.Length, offset);
        Assert.Equal(messages.Count, messageIndex);
    }

    internal void Segment(ProtocolType protocol, byte[] payload)
    {
        byte[] frame = new byte[8 + payload.Length];
        BinaryPrimitives.WriteUInt32BigEndian(frame, (uint)Segments.Count);
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(4), (ushort)((int)protocol | 0x8000)); // A node's replies carry the responder bit.
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(6), (ushort)payload.Length);
        payload.CopyTo(frame, 8);
        Wire.AddRange(frame);
        Segments.Add(new(Segments.Count, protocol, payload, Wire.Count));
    }
}

internal static class ReceiveVectors
{
    private static readonly Dictionary<int, byte[]> Cache = Load();
    internal static byte[] Body(int size = 1) => Cache[size];

    private static Dictionary<int, byte[]> Load()
    {
        static byte[] Read(string file)
        {
            using Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Chrysalis.Network.Tests.Fixtures.Receive." + file)
                ?? throw new InvalidOperationException("Missing independent receive vector: " + file);
            using MemoryStream copy = new();
            stream.CopyTo(copy);
            return copy.ToArray();
        }
        using JsonDocument manifest = JsonDocument.Parse(Read("manifest.json"));
        return manifest.RootElement.GetProperty("vectors").EnumerateArray().ToDictionary(entry =>
                entry.GetProperty("payloadBytes").GetInt32(),
            entry =>
            {
                byte[] bytes;
                if (entry.TryGetProperty("file", out JsonElement file)) { bytes = Read(file.GetString()!); }
                else
                {
                    byte[] header = Convert.FromHexString(entry.GetProperty("headerHex").GetString()!);
                    JsonElement fill = entry.GetProperty("fill");
                    Assert.Equal("index-modulo", fill.GetProperty("kind").GetString());
                    int payloadLength = entry.GetProperty("payloadBytes").GetInt32();
                    int modulus = fill.GetProperty("modulus").GetInt32();
                    bytes = new byte[entry.GetProperty("bytes").GetInt32()];
                    Assert.Equal(bytes.Length, header.Length + payloadLength);
                    header.CopyTo(bytes, 0);
                    for (int i = 0; i < payloadLength; i++) { bytes[header.Length + i] = (byte)(i % modulus); }
                }
                Assert.Equal(entry.GetProperty("bytes").GetInt32(), bytes.Length);
                Assert.Equal(entry.GetProperty("sha256").GetString(), Convert.ToHexStringLower(SHA256.HashData(bytes)));
                return bytes;
            });
    }
}
