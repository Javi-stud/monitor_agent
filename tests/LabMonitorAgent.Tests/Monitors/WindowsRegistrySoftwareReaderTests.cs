namespace LabMonitorAgent.Tests.Monitors;

public class WindowsRegistrySoftwareReaderTests
{
    [Theory]
    [InlineData("20261209", 2026, 12, 9)]
    [InlineData(" 20240115 ", 2024, 1, 15)]
    public void ParseInstallDate_ParsesValidDatesAsUtc(string raw, int year, int month, int day)
    {
        DateTime? parsed = WindowsRegistrySoftwareReader.ParseInstallDate(raw);

        Assert.NotNull(parsed);
        Assert.Equal(new DateTime(year, month, day, 0, 0, 0, DateTimeKind.Utc), parsed.Value);
        Assert.Equal(DateTimeKind.Utc, parsed.Value.Kind);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("2026-12-09")]
    [InlineData("not-a-date")]
    public void ParseInstallDate_ReturnsNullForInvalidValues(string? raw)
    {
        Assert.Null(WindowsRegistrySoftwareReader.ParseInstallDate(raw));
    }
}
