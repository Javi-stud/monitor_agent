using Microsoft.Win32;

namespace LabMonitorAgent;

public sealed record WatchedFolder(
    string FolderPath,
    string? OwnerUsername
);

public interface IWatchedFolderProvider
{
    List<WatchedFolder> GetWatchedFolders();
}

public sealed class WindowsDownloadsFolderProvider : IWatchedFolderProvider
{
    private const string ProfileListKeyPath =
        @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList";

    private static readonly HashSet<string> SystemSids =
        new(StringComparer.OrdinalIgnoreCase)
        {
            "S-1-5-18",
            "S-1-5-19",
            "S-1-5-20"
        };

    private readonly IConfiguration configuration;

    public WindowsDownloadsFolderProvider(IConfiguration configuration)
    {
        this.configuration = configuration;
    }

    public List<WatchedFolder> GetWatchedFolders()
    {
        List<WatchedFolder> folders = [];
        HashSet<string> seenPaths = new(StringComparer.OrdinalIgnoreCase);

        string[]? configuredFolders = configuration
            .GetSection("Monitoring:WatchedFolders")
            .Get<string[]>();

        if (configuredFolders != null && configuredFolders.Length > 0)
        {
            foreach (string rawPath in configuredFolders)
            {
                if (string.IsNullOrWhiteSpace(rawPath))
                    continue;

                string expandedPath = Path.GetFullPath(
                    Environment.ExpandEnvironmentVariables(rawPath.Trim())
                );

                if (Directory.Exists(expandedPath) && seenPaths.Add(expandedPath))
                {
                    folders.Add(new WatchedFolder(expandedPath, OwnerUsername: null));
                }
            }

            return folders;
        }

        AddProfileDownloadsFolders(folders, seenPaths);
        AddCurrentUserDownloadsFolder(folders, seenPaths);

        return folders;
    }

    private static void AddProfileDownloadsFolders(
        List<WatchedFolder> folders,
        HashSet<string> seenPaths
    )
    {
        try
        {
            using RegistryKey? profileListKey = Registry.LocalMachine.OpenSubKey(
                ProfileListKeyPath
            );

            if (profileListKey == null)
                return;

            foreach (string sid in profileListKey.GetSubKeyNames())
            {
                if (SystemSids.Contains(sid))
                    continue;

                try
                {
                    using RegistryKey? profileKey = profileListKey.OpenSubKey(sid);
                    string? profilePath = profileKey?.GetValue("ProfileImagePath") as string;

                    if (string.IsNullOrWhiteSpace(profilePath))
                        continue;

                    string downloadsPath = Path.GetFullPath(
                        Path.Combine(profilePath.Trim(), "Downloads")
                    );

                    if (Directory.Exists(downloadsPath) && seenPaths.Add(downloadsPath))
                    {
                        folders.Add(new WatchedFolder(
                            downloadsPath,
                            WindowsAccountHelper.ResolveSidToUsername(sid)
                        ));
                    }
                }
                catch
                {
                    // Skip inaccessible profile entries.
                }
            }
        }
        catch
        {
            // Ignore if ProfileList cannot be read.
        }
    }

    private static void AddCurrentUserDownloadsFolder(
        List<WatchedFolder> folders,
        HashSet<string> seenPaths
    )
    {
        try
        {
            string userProfile = Environment.GetFolderPath(
                Environment.SpecialFolder.UserProfile
            );

            if (string.IsNullOrWhiteSpace(userProfile))
                return;

            if (userProfile.Contains("systemprofile", StringComparison.OrdinalIgnoreCase) ||
                userProfile.Contains("ServiceProfiles", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            string downloadsPath = Path.GetFullPath(
                Path.Combine(userProfile, "Downloads")
            );

            if (Directory.Exists(downloadsPath) && seenPaths.Add(downloadsPath))
            {
                string? currentUser = string.IsNullOrWhiteSpace(Environment.UserName)
                    ? null
                    : string.IsNullOrWhiteSpace(Environment.UserDomainName)
                        ? Environment.UserName
                        : $"{Environment.UserDomainName}\\{Environment.UserName}";

                folders.Add(new WatchedFolder(downloadsPath, currentUser));
            }
        }
        catch
        {
            // Ignore if current user profile cannot be resolved.
        }
    }
}
