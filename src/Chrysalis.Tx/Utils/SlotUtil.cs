// Contains code adapted from CardanoSharp.Wallet (MIT), Copyright (c) 2021 CardanoSharp; changed for Chrysalis. See THIRD-PARTY-NOTICES.md.
using Chrysalis.Tx.Models;

namespace Chrysalis.Tx.Utils;

/// <summary>
/// Utility for converting between slot numbers and time across Cardano networks.
/// </summary>
public static class SlotUtil
{
    /// <summary>
    /// Converts a UTC DateTime to a slot number.
    /// A local time is converted to UTC first; an <see cref="DateTimeKind.Unspecified"/> time is read as UTC.
    /// </summary>
    /// <param name="config">The slot network configuration.</param>
    /// <param name="utcTime">The UTC time to convert.</param>
    /// <returns>The corresponding slot number.</returns>
    /// <exception cref="SlotConversionException">The time is before the system start, or its slot is at or past <see cref="SlotNetworkConfig.EndSlot"/>.</exception>
    public static long GetSlotFromUtcTime(SlotNetworkConfig config, DateTime utcTime)
    {
        ArgumentNullException.ThrowIfNull(config);
        DateTime utc = utcTime.Kind == DateTimeKind.Unspecified ? utcTime : utcTime.ToUniversalTime();
        return config.ToSlot(new DateTimeOffset(utc.Ticks, TimeSpan.Zero));
    }

    /// <summary>
    /// Converts a slot number to a POSIX timestamp in seconds.
    /// </summary>
    /// <param name="config">The slot network configuration.</param>
    /// <param name="slot">The slot number.</param>
    /// <returns>The corresponding POSIX timestamp in seconds.</returns>
    /// <exception cref="SlotConversionException">The slot is at or past <see cref="SlotNetworkConfig.EndSlot"/>, or its time is past the range of <see cref="DateTimeOffset"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The slot is negative.</exception>
    public static long GetPosixTimeSecondsFromSlot(SlotNetworkConfig config, long slot)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentOutOfRangeException.ThrowIfNegative(slot);
        return config.ToTime((ulong)slot).ToUnixTimeSeconds();
    }

    /// <summary>
    /// Converts a slot number to a UTC DateTime.
    /// </summary>
    /// <param name="config">The slot network configuration.</param>
    /// <param name="slot">The slot number.</param>
    /// <returns>The corresponding UTC DateTime.</returns>
    /// <exception cref="SlotConversionException">The slot is at or past <see cref="SlotNetworkConfig.EndSlot"/>, or its time is past the range of <see cref="DateTimeOffset"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The slot is negative.</exception>
    public static DateTime GetUtcTimeFromSlot(SlotNetworkConfig config, long slot)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentOutOfRangeException.ThrowIfNegative(slot);
        return config.ToTime((ulong)slot).UtcDateTime;
    }
}
