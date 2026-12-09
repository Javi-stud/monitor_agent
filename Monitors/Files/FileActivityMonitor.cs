using System.Threading.Channels;

namespace LabMonitorAgent;

public class FileActivityMonitor : BackgroundService
{
    private enum FileNotificationKind
    {
        Created,
        Renamed,
        Deleted,
        Reconcile
    }

    private sealed record FileNotification(
        FileNotificationKind Kind,
        string FolderPath,
        string? FullPath,
        string? OldFullPath
    );

    private sealed class WatchedFolderState : IDisposable
    {
        public WatchedFolder Folder { get; }
        public FileSystemWatcher Watcher { get; }
        public HashSet<string> KnownFiles { get; } =
            new(StringComparer.OrdinalIgnoreCase);

        public WatchedFolderState(
            WatchedFolder folder,
            FileSystemWatcher watcher
        )
        {
            Folder = folder;
            Watcher = watcher;
        }

        public void Dispose()
        {
            Watcher.EnableRaisingEvents = false;
            Watcher.Dispose();
        }
    }

    private static readonly HashSet<string> IgnoredExtensions =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ".tmp",
            ".crdownload",
            ".part",
            ".opdownload",
            ".partial",
            ".download"
        };

    private static readonly HashSet<string> IgnoredFileNames =
        new(StringComparer.OrdinalIgnoreCase)
        {
            "desktop.ini",
            "thumbs.db",
            ".ds_store"
        };

    private readonly IWatchedFolderProvider folderProvider;
    private readonly AgentEventQueue eventQueue;
    private readonly SessionStateTracker sessionStateTracker;
    private readonly ComputerInfo computerInfo;
    private readonly AgentLogWriter agentLogWriter;
    private readonly ILogger<FileActivityMonitor> logger;
    private readonly bool includeSubdirectories;
    private readonly TimeSpan reconcileInterval;
    private readonly TimeSpan fileSettleDelay;

    private readonly Dictionary<string, WatchedFolderState> watchedFolders =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly object stateLock = new();

    private readonly Channel<FileNotification> notifications =
        Channel.CreateUnbounded<FileNotification>(
            new UnboundedChannelOptions
            {
                SingleReader = true,
                SingleWriter = false
            }
        );

    public FileActivityMonitor(
        IWatchedFolderProvider folderProvider,
        AgentEventQueue eventQueue,
        SessionStateTracker sessionStateTracker,
        ComputerInfo computerInfo,
        AgentLogWriter agentLogWriter,
        IConfiguration configuration,
        ILogger<FileActivityMonitor> logger,
        TimeSpan? fileSettleDelayOverride = null
    )
    {
        this.folderProvider = folderProvider;
        this.eventQueue = eventQueue;
        this.sessionStateTracker = sessionStateTracker;
        this.computerInfo = computerInfo;
        this.agentLogWriter = agentLogWriter;
        this.logger = logger;

        includeSubdirectories = configuration.GetValue<bool?>(
            "Monitoring:IncludeSubdirectories"
        ) ?? false;

        int reconcileSeconds = configuration.GetValue<int?>(
            "Monitoring:FileReconcileIntervalSeconds"
        ) ?? 30;
        reconcileInterval = TimeSpan.FromSeconds(
            reconcileSeconds > 0 ? reconcileSeconds : 30
        );

        fileSettleDelay = fileSettleDelayOverride ?? TimeSpan.FromMilliseconds(350);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("File Activity Monitor started.");
        await agentLogWriter.LogMessageAsync("FILE_ACTIVITY_MONITOR_STARTED");

        InitializeWatchers();

        using CancellationTokenSource reconcileCts =
            CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);

        Task reconcileLoop = RunReconcileLoopAsync(reconcileCts.Token);

        try
        {
            await foreach (
                FileNotification notification in
                notifications.Reader.ReadAllAsync(stoppingToken)
            )
            {
                await ProcessNotificationAsync(notification, stoppingToken);
            }
        }
        catch (OperationCanceledException)
            when (stoppingToken.IsCancellationRequested)
        {
            // Expected when the agent stops.
        }
        finally
        {
            reconcileCts.Cancel();

            try
            {
                await reconcileLoop;
            }
            catch (OperationCanceledException)
            {
                // Expected during shutdown.
            }

            DisposeAllWatchers();
            await agentLogWriter.LogMessageAsync("FILE_ACTIVITY_MONITOR_STOPPED");
        }
    }

    public void InitializeWatchers()
    {
        RefreshWatchers(emitNewFiles: false);
    }

    public async Task ReconcileOnceAsync(
        CancellationToken cancellationToken = default
    )
    {
        List<string> discoveredPaths = RefreshWatchers(emitNewFiles: true);

        foreach (string filePath in discoveredPaths)
        {
            await RecordNewFileIfEligibleAsync(
                filePath,
                waitBeforeRead: false,
                cancellationToken
            );
        }
    }

    private async Task RunReconcileLoopAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            await Task.Delay(reconcileInterval, stoppingToken);

            notifications.Writer.TryWrite(
                new FileNotification(
                    FileNotificationKind.Reconcile,
                    FolderPath: "",
                    FullPath: null,
                    OldFullPath: null
                )
            );
        }
    }

    private async Task ProcessNotificationAsync(
        FileNotification notification,
        CancellationToken stoppingToken
    )
    {
        try
        {
            switch (notification.Kind)
            {
                case FileNotificationKind.Created:
                    if (!string.IsNullOrWhiteSpace(notification.FullPath))
                    {
                        await RecordNewFileIfEligibleAsync(
                            notification.FullPath,
                            waitBeforeRead: true,
                            stoppingToken
                        );
                    }
                    break;

                case FileNotificationKind.Renamed:
                    if (!string.IsNullOrWhiteSpace(notification.OldFullPath))
                    {
                        string normalizedOldPath = NormalizePath(notification.OldFullPath);
                        string? normalizedNewPath = string.IsNullOrWhiteSpace(notification.FullPath)
                            ? null
                            : NormalizePath(notification.FullPath);

                        if (!string.Equals(
                            normalizedOldPath,
                            normalizedNewPath,
                            StringComparison.OrdinalIgnoreCase
                        ))
                        {
                            RemoveKnownFileIfMissing(notification.FolderPath, normalizedOldPath);
                        }
                    }

                    if (!string.IsNullOrWhiteSpace(notification.FullPath))
                    {
                        await RecordNewFileIfEligibleAsync(
                            notification.FullPath,
                            waitBeforeRead: true,
                            stoppingToken
                        );
                    }
                    break;

                case FileNotificationKind.Deleted:
                    if (!string.IsNullOrWhiteSpace(notification.FullPath))
                    {
                        // Atomic overwrites/replaces emit Deleted before Renamed; keep KnownFiles intact if the file still exists.
                        RemoveKnownFileIfMissing(
                            notification.FolderPath,
                            NormalizePath(notification.FullPath)
                        );
                    }
                    break;

                case FileNotificationKind.Reconcile:
                    await ReconcileOnceAsync(stoppingToken);
                    break;
            }
        }
        catch (OperationCanceledException)
            when (stoppingToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(
                ex,
                "Failed to process file activity notification."
            );
        }
    }

    private void RemoveKnownFileIfMissing(string folderPath, string normalizedFilePath)
    {
        if (File.Exists(normalizedFilePath))
            return;

        lock (stateLock)
        {
            if (watchedFolders.TryGetValue(folderPath, out WatchedFolderState? folderState))
            {
                folderState.KnownFiles.Remove(normalizedFilePath);
            }
        }
    }

    private List<string> RefreshWatchers(bool emitNewFiles)
    {
        List<string> newlyDiscoveredFiles = [];
        List<WatchedFolder> desiredFolders = folderProvider.GetWatchedFolders();

        lock (stateLock)
        {
            HashSet<string> activePaths = desiredFolders
                .Select(f => f.FolderPath)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            List<string> removedFolders = watchedFolders.Keys
                .Where(path => !activePaths.Contains(path) || !Directory.Exists(path))
                .ToList();

            foreach (string removedPath in removedFolders)
            {
                watchedFolders[removedPath].Dispose();
                watchedFolders.Remove(removedPath);
            }

            foreach (WatchedFolder folder in desiredFolders)
            {
                if (!Directory.Exists(folder.FolderPath))
                    continue;

                if (!watchedFolders.TryGetValue(
                    folder.FolderPath,
                    out WatchedFolderState? folderState
                ))
                {
                    folderState = CreateFolderState(folder);
                    if (folderState == null)
                        continue;

                    watchedFolders[folder.FolderPath] = folderState;

                    // Seed initial files for newly attached folders without flooding events.
                    foreach (string existingFile in EnumerateEligibleFiles(folder.FolderPath))
                    {
                        folderState.KnownFiles.Add(existingFile);
                    }

                    logger.LogInformation(
                        "Watching folder for file activity: {folder} ({count} baseline files)",
                        folder.FolderPath,
                        folderState.KnownFiles.Count
                    );

                    continue;
                }

                if (!emitNewFiles)
                    continue;

                HashSet<string> currentFiles = EnumerateEligibleFiles(folder.FolderPath)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);

                folderState.KnownFiles.RemoveWhere(path => !currentFiles.Contains(path));

                foreach (string file in currentFiles)
                {
                    if (!folderState.KnownFiles.Contains(file))
                    {
                        newlyDiscoveredFiles.Add(file);
                    }
                }
            }
        }

        return newlyDiscoveredFiles;
    }

    private WatchedFolderState? CreateFolderState(WatchedFolder folder)
    {
        try
        {
            FileSystemWatcher watcher = new(folder.FolderPath)
            {
                IncludeSubdirectories = includeSubdirectories,
                NotifyFilter = NotifyFilters.FileName
            };

            watcher.Created += (_, e) =>
            {
                notifications.Writer.TryWrite(new FileNotification(
                    FileNotificationKind.Created,
                    folder.FolderPath,
                    e.FullPath,
                    OldFullPath: null
                ));
            };

            watcher.Renamed += (_, e) =>
            {
                notifications.Writer.TryWrite(new FileNotification(
                    FileNotificationKind.Renamed,
                    folder.FolderPath,
                    e.FullPath,
                    e.OldFullPath
                ));
            };

            watcher.Deleted += (_, e) =>
            {
                notifications.Writer.TryWrite(new FileNotification(
                    FileNotificationKind.Deleted,
                    folder.FolderPath,
                    e.FullPath,
                    OldFullPath: null
                ));
            };

            watcher.Error += (_, e) =>
            {
                logger.LogWarning(
                    e.GetException(),
                    "FileSystemWatcher error in {folder}. Triggering reconciliation.",
                    folder.FolderPath
                );

                notifications.Writer.TryWrite(new FileNotification(
                    FileNotificationKind.Reconcile,
                    folder.FolderPath,
                    FullPath: null,
                    OldFullPath: null
                ));
            };

            watcher.EnableRaisingEvents = true;

            return new WatchedFolderState(folder, watcher);
        }
        catch (Exception ex)
        {
            logger.LogWarning(
                ex,
                "Could not start FileSystemWatcher for {folder}.",
                folder.FolderPath
            );
            return null;
        }
    }

    private async Task RecordNewFileIfEligibleAsync(
        string fullPath,
        bool waitBeforeRead,
        CancellationToken cancellationToken
    )
    {
        if (string.IsNullOrWhiteSpace(fullPath))
            return;

        string normalizedPath = NormalizePath(fullPath);

        if (!IsEligibleFilePath(normalizedPath))
            return;

        WatchedFolder? ownerFolder = FindOwnerFolder(normalizedPath);
        if (ownerFolder == null)
            return;

        lock (stateLock)
        {
            if (watchedFolders.TryGetValue(
                ownerFolder.FolderPath,
                out WatchedFolderState? existingState
            ) &&
                existingState.KnownFiles.Contains(normalizedPath))
            {
                return;
            }
        }

        FileInfo? fileInfo = await WaitForSettledFileInfoAsync(
            normalizedPath,
            waitBeforeRead,
            cancellationToken
        );

        if (fileInfo == null)
            return;

        lock (stateLock)
        {
            if (!watchedFolders.TryGetValue(
                    ownerFolder.FolderPath,
                    out WatchedFolderState? folderState
                ) ||
                !folderState.KnownFiles.Add(normalizedPath))
            {
                return;
            }
        }

        string? username = WindowsAccountHelper.ResolveActiveUsername(
            sessionStateTracker,
            computerInfo
        ) ?? ownerFolder?.OwnerUsername;

        string? extension = string.IsNullOrEmpty(fileInfo.Extension)
            ? null
            : fileInfo.Extension.ToLowerInvariant();

        AgentEvent fileEvent = new()
        {
            Type = "FILE_DETECTED",
            OccurredAt = DateTime.UtcNow,
            ComputerUsername = username,
            FileName = fileInfo.Name,
            FileExtension = extension,
            FileSize = fileInfo.Length,
            FilePath = fileInfo.FullName
        };

        eventQueue.Enqueue(fileEvent);

        logger.LogInformation(
            "File detected: {fileName} ({size} bytes) in {path}",
            fileEvent.FileName,
            fileEvent.FileSize,
            fileEvent.FilePath
        );

        await agentLogWriter.LogMessageAsync(
            $"FILE_DETECTED_Name={fileEvent.FileName}_Size={fileEvent.FileSize}_User={fileEvent.ComputerUsername}_Path={fileEvent.FilePath}"
        );
    }

    private WatchedFolder? FindOwnerFolder(string filePath)
    {
        string normalizedFilePath = Path.GetFullPath(filePath);

        lock (stateLock)
        {
            foreach (WatchedFolderState folderState in watchedFolders.Values)
            {
                string folderPrefix = folderState.Folder.FolderPath.TrimEnd(
                    Path.DirectorySeparatorChar,
                    Path.AltDirectorySeparatorChar
                ) + Path.DirectorySeparatorChar;

                if (normalizedFilePath.StartsWith(
                    folderPrefix,
                    StringComparison.OrdinalIgnoreCase
                ))
                {
                    return folderState.Folder;
                }
            }
        }

        return null;
    }

    private async Task<FileInfo?> WaitForSettledFileInfoAsync(
        string fullPath,
        bool waitBeforeRead,
        CancellationToken cancellationToken
    )
    {
        if (waitBeforeRead && fileSettleDelay > TimeSpan.Zero)
        {
            await Task.Delay(fileSettleDelay, cancellationToken);
        }

        const int maxAttempts = 10;
        long? previousLength = null;

        for (int attempt = 1; attempt <= maxAttempts; attempt++)
        {
            if (!File.Exists(fullPath))
                return null;

            try
            {
                // Verify no writer still holds an exclusive lock without reading any file contents.
                using (new FileStream(
                    fullPath,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.Read
                ))
                {
                }

                FileInfo info = new(fullPath);
                long currentLength = info.Length;

                if (fileSettleDelay <= TimeSpan.Zero)
                {
                    return info;
                }

                if (previousLength.HasValue && previousLength.Value == currentLength)
                {
                    // Leave 0-byte placeholders untracked so browsers pre-creating empty target files are reported only once populated.
                    return currentLength > 0 ? info : null;
                }

                previousLength = currentLength;
            }
            catch (IOException) when (attempt < maxAttempts)
            {
                // File is still being written/copied.
            }
            catch (UnauthorizedAccessException) when (attempt < maxAttempts)
            {
                // File access temporarily restricted during creation.
            }
            catch
            {
                return null;
            }

            if (fileSettleDelay > TimeSpan.Zero && attempt < maxAttempts)
            {
                await Task.Delay(fileSettleDelay, cancellationToken);
            }
        }

        // Leave out of KnownFiles so periodic reconciliation retries once the copy completes.
        return null;
    }

    private IEnumerable<string> EnumerateEligibleFiles(string folderPath)
    {
        SearchOption option = includeSubdirectories
            ? SearchOption.AllDirectories
            : SearchOption.TopDirectoryOnly;

        IEnumerable<string> files;

        try
        {
            files = Directory.EnumerateFiles(folderPath, "*", option);
        }
        catch (Exception ex)
        {
            logger.LogWarning(
                ex,
                "Could not enumerate files in {folder}.",
                folderPath
            );
            return [];
        }

        return files
            .Where(IsEligibleFilePath)
            .Select(NormalizePath)
            .ToList();
    }

    private static string NormalizePath(string path)
    {
        return Path.GetFullPath(path);
    }

    internal static bool IsEligibleFilePath(string fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath) || Directory.Exists(fullPath))
            return false;

        string fileName = Path.GetFileName(fullPath);
        if (string.IsNullOrWhiteSpace(fileName))
            return false;

        if (IgnoredFileNames.Contains(fileName))
            return false;

        if (fileName.StartsWith("~$", StringComparison.OrdinalIgnoreCase))
            return false;

        string extension = Path.GetExtension(fileName);
        if (!string.IsNullOrEmpty(extension) &&
            IgnoredExtensions.Contains(extension))
        {
            return false;
        }

        return true;
    }

    private void DisposeAllWatchers()
    {
        lock (stateLock)
        {
            foreach (WatchedFolderState folderState in watchedFolders.Values)
            {
                folderState.Dispose();
            }

            watchedFolders.Clear();
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        notifications.Writer.TryComplete();
        await base.StopAsync(cancellationToken);
    }
}
