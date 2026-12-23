using Chrysalis.Tx.Models;
using Chrysalis.Tx.Utils;
using Xunit;

namespace Chrysalis.Tx.Test;

// The local time zone is process-wide, so no other test may run alongside these.
[CollectionDefinition("Local time zone", DisableParallelization = true)]
public class LocalTimeZoneIsolation;

[Collection("Local time zone")]
public sealed class LocalTimeSlotTests
{
    [Fact]
    public void ALocalTimeConvertsAtItsOwnOffset()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows does not take the local time zone from TZ.");
        string? zone = Environment.GetEnvironmentVariable("TZ");
        try
        {
            Environment.SetEnvironmentVariable("TZ", "Asia/Singapore");
            TimeZoneInfo.ClearCachedData();
            DateTime utc = new(2022, 10, 26, 0, 0, 0, DateTimeKind.Utc); // Preview's system start plus one day: slot 86,400
            Assert.True(utc.ToLocalTime() - utc == TimeSpan.FromHours(8), "The time zone was not applied: TZ=Asia/Singapore did not give a local offset of +08:00.");
            Assert.Equal(86_400UL, SlotUtil.GetSlotFromUtcTime(SlotNetworkConfig.Preview, utc));
            Assert.Equal(86_400UL, SlotUtil.GetSlotFromUtcTime(SlotNetworkConfig.Preview, utc.ToLocalTime()));
            Assert.Equal(86_400UL, SlotUtil.GetSlotFromUtcTime(SlotNetworkConfig.Preview, new DateTime(utc.Ticks, DateTimeKind.Unspecified)));
        }
        finally
        {
            Environment.SetEnvironmentVariable("TZ", zone);
            TimeZoneInfo.ClearCachedData();
        }
    }
}
