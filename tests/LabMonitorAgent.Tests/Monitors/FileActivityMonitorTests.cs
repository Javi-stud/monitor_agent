using LabMonitorAgent.Tests.Helpers;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace LabMonitorAgent.Tests.Monitors;

public class FileActivityMonitorTests
{
    private sealed class StubWatchedFolderProvider(params WatchedFolder[] folders)
        : IWatchedFolderProvider
    {
        public List<WatchedFolder> GetWatchedFolders() => [.. folders];
    }

    [Theory]
    [InlineData(@"C:\Downloads\report.pdf", true)]
    [InlineData(@"C:\Downloads\styles (1).css", true)]
    [InlineData(@"C:\Downloads\archive.crdownload", false)]
    [InlineData(@"C:\Downloads\file.tmp", false)]
    [InlineData(@"C:\Downloads\file.part", false)]
    [InlineData(@"C:\Downloads\file.opdownload", false)]
    [InlineData(@"C:\Downloads\file.partial", false)]
    [InlineData(@"C:\Downloads\file.download", false)]
    [InlineData(@"C:\Downloads\desktop.ini", false)]
    [InlineData(@"C:\Downloads\Thumbs.db", false)]
    [InlineData(@"C:\Downloads\.DS_Store", false)]
    [InlineData(@"C:\Downloads\~$document.docx", false)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    public void IsEligibleFilePath_FiltersTempAndSystemFiles(string path, bool expected)
    {
        Assert.Equal(expected, FileActivityMonitor.IsEligibleFilePath(path));
    }

    [Fact]
    public async Task BaselineFiles_AreSeededWithoutEmittingEvents_AndNewFileIsDetectedOnce()
    {
        using TempDirectoryScope temp = new();
        string watchDir = temp.GetPath("Downloads");
        Directory.CreateDirectory(watchDir);
        await File.WriteAllBytesAsync(Path.Combine(watchDir, "baseline.txt"), new byte[128]);

        AgentEventQueue queue = new(temp.GetPath("queue.json"));
        using FileActivityMonitor monitor = CreateMonitor(temp, watchDir, queue, TimeSpan.FromMilliseconds(50));

        await monitor.StartAsync(CancellationToken.None);
        try
        {
            await Task.Delay(150);
            Assert.Equal(0, queue.Count);

            string newFile = Path.Combine(watchDir, "styles.CSS");
            await File.WriteAllBytesAsync(newFile, new byte[4096]);

            AgentEvent detected = await WaitForEventCountAsync(queue, 1);
            await Task.Delay(250);

            Assert.Equal(1, queue.Count);
            Assert.Equal("FILE_DETECTED", detected.Type);
            Assert.Equal("styles.CSS", detected.FileName);
            Assert.Equal(".css", detected.FileExtension);
            Assert.Equal(4096, detected.FileSize);
            Assert.Equal(newFile, detected.FilePath);
            Assert.Equal(@"LAB\student", detected.ComputerUsername);
        }
        finally
        {
            await monitor.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task CrdownloadMove_EmitsSingleEvent()
    {
        using TempDirectoryScope temp = new();
        string watchDir = temp.GetPath("Downloads");
        Directory.CreateDirectory(watchDir);

        AgentEventQueue queue = new(temp.GetPath("queue.json"));
        using FileActivityMonitor monitor = CreateMonitor(temp, watchDir, queue, TimeSpan.FromMilliseconds(50));

        await monitor.StartAsync(CancellationToken.None);
        try
        {
            await Task.Delay(100);
            string tmp = Path.Combine(watchDir, "Unconfirmed 100.crdownload");
            string target = Path.Combine(watchDir, "installer.exe");

            await File.WriteAllBytesAsync(tmp, new byte[2048]);
            await Task.Delay(40);
            File.Move(tmp, target);

            AgentEvent detected = await WaitForEventCountAsync(queue, 1);
            await Task.Delay(250);

            Assert.Equal(1, queue.Count);
            Assert.Equal("installer.exe", detected.FileName);
            Assert.Equal(2048, detected.FileSize);
        }
        finally
        {
            await monitor.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task PreCreatedTarget_OverwrittenFromCrdownload_EmitsSingleEvent()
    {
        using TempDirectoryScope temp = new();
        string watchDir = temp.GetPath("Downloads");
        Directory.CreateDirectory(watchDir);

        AgentEventQueue queue = new(temp.GetPath("queue.json"));
        using FileActivityMonitor monitor = CreateMonitor(temp, watchDir, queue, TimeSpan.FromMilliseconds(100));

        await monitor.StartAsync(CancellationToken.None);
        try
        {
            await Task.Delay(100);
            string tmp = Path.Combine(watchDir, "Unconfirmed 5678.crdownload");
            string target = Path.Combine(watchDir, "styles (1).css");

            await File.WriteAllBytesAsync(target, []);
            await Task.Delay(40);
            await File.WriteAllBytesAsync(tmp, new byte[33368]);
            await Task.Delay(40);
            File.Move(tmp, target, overwrite: true);

            AgentEvent detected = await WaitForEventCountAsync(queue, 1);
            await Task.Delay(400);

            Assert.Equal(1, queue.Count);
            Assert.Equal("styles (1).css", detected.FileName);
            Assert.Equal(33368, detected.FileSize);
        }
        finally
        {
            await monitor.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task PreCreatedTarget_ReplacedViaFileReplace_EmitsSingleEvent()
    {
        using TempDirectoryScope temp = new();
        string watchDir = temp.GetPath("Downloads");
        Directory.CreateDirectory(watchDir);

        AgentEventQueue queue = new(temp.GetPath("queue.json"));
        using FileActivityMonitor monitor = CreateMonitor(temp, watchDir, queue, TimeSpan.FromMilliseconds(100));

        await monitor.StartAsync(CancellationToken.None);
        try
        {
            await Task.Delay(100);
            string tmp = Path.Combine(watchDir, "Unconfirmed 9999.crdownload");
            string target = Path.Combine(watchDir, "styles-replace.css");

            await File.WriteAllBytesAsync(target, []);
            await Task.Delay(40);
            await File.WriteAllBytesAsync(tmp, new byte[12000]);
            await Task.Delay(40);
            File.Replace(tmp, target, destinationBackupFileName: null);

            AgentEvent detected = await WaitForEventCountAsync(queue, 1);
            await Task.Delay(400);

            Assert.Equal(1, queue.Count);
            Assert.Equal(12000, detected.FileSize);
        }
        finally
        {
            await monitor.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task SlowDownload_WithZeroBytePlaceholder_EmitsSingleEventWithFinalSize()
    {
        using TempDirectoryScope temp = new();
        string watchDir = temp.GetPath("Downloads");
        Directory.CreateDirectory(watchDir);

        AgentEventQueue queue = new(temp.GetPath("queue.json"));
        using FileActivityMonitor monitor = CreateMonitor(temp, watchDir, queue, TimeSpan.FromMilliseconds(80));

        await monitor.StartAsync(CancellationToken.None);
        try
        {
            await Task.Delay(100);
            string tmp = Path.Combine(watchDir, "Unconfirmed 8888.crdownload");
            string target = Path.Combine(watchDir, "slow-download.css");

            await File.WriteAllBytesAsync(target, []);
            await Task.Delay(300); // Exceeds settle delay while placeholder is still 0 bytes.
            await File.WriteAllBytesAsync(tmp, new byte[25000]);
            await Task.Delay(40);
            File.Move(tmp, target, overwrite: true);

            AgentEvent detected = await WaitForEventCountAsync(queue, 1);
            await Task.Delay(350);

            Assert.Equal(1, queue.Count);
            Assert.Equal(25000, detected.FileSize);
        }
        finally
        {
            await monitor.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task CaseOnlyRename_DoesNotEmitDuplicateEvent()
    {
        using TempDirectoryScope temp = new();
        string watchDir = temp.GetPath("Downloads");
        Directory.CreateDirectory(watchDir);

        AgentEventQueue queue = new(temp.GetPath("queue.json"));
        using FileActivityMonitor monitor = CreateMonitor(temp, watchDir, queue, TimeSpan.FromMilliseconds(50));

        await monitor.StartAsync(CancellationToken.None);
        try
        {
            await Task.Delay(100);
            string upper = Path.Combine(watchDir, "CaseTest.css");
            string lower = Path.Combine(watchDir, "casetest.css");

            await File.WriteAllBytesAsync(upper, new byte[1024]);
            await WaitForEventCountAsync(queue, 1);

            File.Move(upper, lower);
            await Task.Delay(250);

            Assert.Equal(1, queue.Count);
        }
        finally
        {
            await monitor.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task DeleteAndRedownloadLater_EmitsSeparateEventsForEachDownload()
    {
        using TempDirectoryScope temp = new();
        string watchDir = temp.GetPath("Downloads");
        Directory.CreateDirectory(watchDir);

        AgentEventQueue queue = new(temp.GetPath("queue.json"));
        using FileActivityMonitor monitor = CreateMonitor(temp, watchDir, queue, TimeSpan.FromMilliseconds(50));

        await monitor.StartAsync(CancellationToken.None);
        try
        {
            await Task.Delay(100);
            string target = Path.Combine(watchDir, "redownload.css");

            await File.WriteAllBytesAsync(target, new byte[1000]);
            await WaitForEventCountAsync(queue, 1);

            File.Delete(target);
            await Task.Delay(150);

            await File.WriteAllBytesAsync(target, new byte[2000]);
            await WaitForEventCountAsync(queue, 2);

            List<AgentEvent> events = queue.GetPendingBatch(10);
            Assert.Equal(2, events.Count);
            Assert.Equal(1000, events[0].FileSize);
            Assert.Equal(2000, events[1].FileSize);
        }
        finally
        {
            await monitor.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task ReconcileOnceAsync_DetectsNewFilesWithoutDuplicatingKnownFiles()
    {
        using TempDirectoryScope temp = new();
        string watchDir = temp.GetPath("Downloads");
        Directory.CreateDirectory(watchDir);

        AgentEventQueue queue = new(temp.GetPath("queue.json"));
        using FileActivityMonitor monitor = CreateMonitor(temp, watchDir, queue, TimeSpan.Zero);

        monitor.InitializeWatchers();

        string filePath = Path.Combine(watchDir, "reconciled.txt");
        await File.WriteAllTextAsync(filePath, "hello world");

        await monitor.ReconcileOnceAsync();
        await monitor.ReconcileOnceAsync();

        AgentEvent detected = Assert.Single(queue.GetPendingBatch(10));
        Assert.Equal("reconciled.txt", detected.FileName);
    }

    private static FileActivityMonitor CreateMonitor(
        TempDirectoryScope temp,
        string watchDir,
        AgentEventQueue queue,
        TimeSpan settleDelay
    )
    {
        IConfiguration config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Monitoring:FileReconcileIntervalSeconds"] = "30"
            })
            .Build();

        SessionStateTracker tracker = new();
        tracker.SetActiveSession(1, @"LAB\student");

        return new FileActivityMonitor(
            new StubWatchedFolderProvider(new WatchedFolder(watchDir, @"LAB\student")),
            queue,
            tracker,
            new ComputerInfo(new WindowsSessionMonitor()),
            new AgentLogWriter(temp.GetPath("agent-log.txt")),
            config,
            NullLogger<FileActivityMonitor>.Instance,
            settleDelay
        );
    }

    private static async Task<AgentEvent> WaitForEventCountAsync(AgentEventQueue queue, int expectedCount)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(5);

        while (DateTime.UtcNow < deadline)
        {
            List<AgentEvent> events = queue.GetPendingBatch(expectedCount + 5);
            if (events.Count >= expectedCount)
            {
                return events[expectedCount - 1];
            }

            await Task.Delay(25);
        }

        throw new TimeoutException($"Expected {expectedCount} events, but saw {queue.Count}.");
    }
}
