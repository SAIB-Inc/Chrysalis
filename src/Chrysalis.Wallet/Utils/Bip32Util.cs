// Contains code adapted from CardanoSharp.Wallet (MIT), Copyright (c) 2021 CardanoSharp; changed for Chrysalis. See THIRD-PARTY-NOTICES.md.
using System.Buffers.Binary;
using System.Security.Cryptography;
using Chrysalis.Crypto;
using Chrysalis.Wallet.Models.Enums;

namespace Chrysalis.Wallet.Utils;

/// <summary>
/// Utility class for BIP-32 key derivation operations used in Cardano's hierarchical deterministic wallets.
/// </summary>
public static class Bip32Util
{
    internal const uint FirstHardenedIndex = 0x80000000;
    internal const int ChainCodeSize = 32;

    internal static void Add28Mul8(ReadOnlySpan<byte> x, ReadOnlySpan<byte> y, Span<byte> destination)
    {
        ushort carry = 0;

        for (int i = 0; i < 28; i++)
        {
            int r = x[i] + (y[i] << 3) + carry;
            destination[i] = (byte)(r & 0xff);
            carry = (ushort)(r >> 8);
        }

        for (int j = 28; j < 32; j++)
        {
            int r = x[j] + carry;
            destination[j] = (byte)(r & 0xff);
            carry = (ushort)(r >> 8);
        }
    }

    internal static void Add256Bits(ReadOnlySpan<byte> x, ReadOnlySpan<byte> y, Span<byte> destination)
    {
        ushort carry = 0;

        for (int i = 0; i < 32; i++)
        {
            int r = x[i] + y[i] + carry;
            destination[i] = (byte)r;
            carry = (ushort)(r >> 8);
        }
    }

    internal static byte[] PointOfTrunc28Mul8(ReadOnlySpan<byte> sk)
    {
        byte[] scalar = new byte[32];
        Add28Mul8(scalar, sk, scalar);
        return Ed25519.GetPublicKey(scalar);
    }

    internal static void DeriveChildHmac(
        ReadOnlySpan<byte> material,
        ReadOnlySpan<byte> chaincode,
        uint index,
        Span<byte> zDestination,
        Span<byte> chaincodeDestination)
    {
        bool isHard = FromIndex(index) == DerivationType.Hard;
        Span<byte> input = stackalloc byte[69];
        Span<byte> message = input[..(1 + material.Length + 4)];
        Span<byte> iOutput = stackalloc byte[64];
        try
        {
            message[0] = isHard ? (byte)0x00 : (byte)0x02;
            material.CopyTo(message[1..]);
            BinaryPrimitives.WriteUInt32LittleEndian(message[^4..], index);
            _ = HMACSHA512.HashData(chaincode, message, zDestination);

            message[0] = isHard ? (byte)0x01 : (byte)0x03;
            _ = HMACSHA512.HashData(chaincode, message, iOutput);
            iOutput[32..].CopyTo(chaincodeDestination);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(message);
            CryptographicOperations.ZeroMemory(iOutput);
        }
    }

    /// <summary>
    /// Determines the derivation type (hard or soft) from a derivation index.
    /// </summary>
    /// <param name="index">The derivation index.</param>
    /// <returns>The derivation type based on whether the index is hardened.</returns>
    public static DerivationType FromIndex(ulong index) => index >= FirstHardenedIndex ? DerivationType.Hard : DerivationType.Soft;
}
