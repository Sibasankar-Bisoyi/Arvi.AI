using System.Globalization;
using Arvi.Infrastructure.Logging;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Arvi.Chat.Tests.Diagnostics;

[TestClass]
public sealed class Stage1FormattingTests
{
    [TestMethod]
    [DataRow(18, "00:00:18")]
    [DataRow(90630, "25:10:30")]
    public void UptimeUsesElapsedHoursWithoutFractions(int seconds, string expected) =>
        Assert.AreEqual(expected, DiagnosticFormatting.Elapsed(TimeSpan.FromSeconds(seconds + 0.7)));

    [TestMethod]
    [DataRow(1L, "1 B")]
    [DataRow(1024L, "1.0 KiB")]
    [DataRow(1048576L, "1.0 MiB")]
    [DataRow(1073741824L, "1.0 GiB")]
    public void SizePreservesSmallFilesAndUsesBinaryUnits(long bytes, string expected) =>
        Assert.AreEqual(expected, DiagnosticFormatting.Bytes(bytes, CultureInfo.InvariantCulture));

    [TestMethod]
    public void DurationHandlesMissingSampleAndUsesSeconds()
    {
        Assert.AreEqual("Unknown", DiagnosticFormatting.Duration(null));
        Assert.AreEqual("1.85 s", DiagnosticFormatting.Duration(TimeSpan.FromMilliseconds(1850), CultureInfo.InvariantCulture));
    }
}
