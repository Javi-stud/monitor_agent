using System.Globalization;
using Microsoft.Win32;

namespace LabMonitorAgent;

public sealed record InstalledSoftwareRecord(
    string Key,
    string Scope,
    string Name,
    string? Version,
    DateTime? InstallDate,
    string? OwnerUsername
);

public sealed record SoftwareInventorySnapshot(
    Dictionary<string, InstalledSoftwareRecord> MachineEntries,
    Dictionary<string, Dictionary<string, InstalledSoftwareRecord>> LoadedUserEntries
);

public interface ISoftwareInventoryReader
{
    SoftwareInventorySnapshot ReadInventory();
}

public sealed class WindowsRegistrySoftwareReader : ISoftwareInventoryReader
{
    private const string UninstallSubKeyPath =
        @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";

    private static readonly HashSet<string> IgnoredReleaseTypes =
        new(StringComparer.OrdinalIgnoreCase)
        {
            "Update",
            "Hotfix",
            "Security Update"
        };

    private static readonly HashSet<string> SystemUserSubKeys =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ".DEFAULT",
            "S-1-5-18",
            "S-1-5-19",
            "S-1-5-20"
        };

    public SoftwareInventorySnapshot ReadInventory()
    {
        Dictionary<string, InstalledSoftwareRecord> machineEntries =
            new(StringComparer.OrdinalIgnoreCase);

        ReadHiveUninstallKeys(
            RegistryHive.LocalMachine,
            RegistryView.Registry64,
            "HKLM64",
            ownerUsername: null,
            machineEntries
        );

        ReadHiveUninstallKeys(
            RegistryHive.LocalMachine,
            RegistryView.Registry32,
            "HKLM32",
            ownerUsername: null,
            machineEntries
        );

        Dictionary<string, Dictionary<string, InstalledSoftwareRecord>> userEntries =
            new(StringComparer.OrdinalIgnoreCase);

        ReadLoadedUserProfiles(userEntries);

        return new SoftwareInventorySnapshot(machineEntries, userEntries);
    }

    private static void ReadHiveUninstallKeys(
        RegistryHive hive,
        RegistryView view,
        string scope,
        string? ownerUsername,
        Dictionary<string, InstalledSoftwareRecord> target
    )
    {
        try
        {
            using RegistryKey baseKey = RegistryKey.OpenBaseKey(hive, view);
            using RegistryKey? uninstallKey = baseKey.OpenSubKey(UninstallSubKeyPath);

            if (uninstallKey == null)
                return;

            ReadUninstallEntries(uninstallKey, scope, ownerUsername, target);
        }
        catch
        {
            // Ignore inaccessible registry views.
        }
    }

    private static void ReadLoadedUserProfiles(
        Dictionary<string, Dictionary<string, InstalledSoftwareRecord>> userEntries
    )
    {
        try
        {
            using RegistryKey usersKey = RegistryKey.OpenBaseKey(
                RegistryHive.Users,
                RegistryView.Registry64
            );

            foreach (string sid in usersKey.GetSubKeyNames())
            {
                if (SystemUserSubKeys.Contains(sid) ||
                    sid.EndsWith("_Classes", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                try
                {
                    using RegistryKey? uninstallKey = usersKey.OpenSubKey(
                        $@"{sid}\{UninstallSubKeyPath}"
                    );

                    if (uninstallKey == null)
                        continue;

                    string? ownerUsername =
                        WindowsAccountHelper.ResolveSidToUsername(sid);

                    Dictionary<string, InstalledSoftwareRecord> sidEntries =
                        new(StringComparer.OrdinalIgnoreCase);

                    ReadUninstallEntries(
                        uninstallKey,
                        $"HKU:{sid}",
                        ownerUsername,
                        sidEntries
                    );

                    userEntries[sid] = sidEntries;
                }
                catch
                {
                    // Skip unloaded or inaccessible user hives.
                }
            }
        }
        catch
        {
            // Ignore if HKEY_USERS cannot be enumerated.
        }
    }

    private static void ReadUninstallEntries(
        RegistryKey uninstallKey,
        string scope,
        string? ownerUsername,
        Dictionary<string, InstalledSoftwareRecord> target
    )
    {
        foreach (string subKeyName in uninstallKey.GetSubKeyNames())
        {
            try
            {
                using RegistryKey? appKey = uninstallKey.OpenSubKey(subKeyName);

                if (appKey == null)
                    continue;

                string? displayName = appKey.GetValue("DisplayName") as string;

                if (string.IsNullOrWhiteSpace(displayName))
                    continue;

                if (IsSystemOrPatchComponent(appKey))
                    continue;

                string? displayVersion = (appKey.GetValue("DisplayVersion") as string)?.Trim();
                if (string.IsNullOrWhiteSpace(displayVersion))
                    displayVersion = null;

                DateTime? installDate = ParseInstallDate(
                    appKey.GetValue("InstallDate") as string
                );

                string key = $"{scope}|{subKeyName}";

                target[key] = new InstalledSoftwareRecord(
                    Key: key,
                    Scope: scope,
                    Name: displayName.Trim(),
                    Version: displayVersion,
                    InstallDate: installDate,
                    OwnerUsername: ownerUsername
                );
            }
            catch
            {
                // Skip individual unreadable subkeys.
            }
        }
    }

    private static bool IsSystemOrPatchComponent(RegistryKey appKey)
    {
        object? systemComponent = appKey.GetValue("SystemComponent");
        if (systemComponent is int intValue && intValue == 1)
            return true;

        if (!string.IsNullOrWhiteSpace(appKey.GetValue("ParentKeyName") as string))
            return true;

        if (!string.IsNullOrWhiteSpace(appKey.GetValue("ParentDisplayName") as string))
            return true;

        string? releaseType = appKey.GetValue("ReleaseType") as string;
        if (!string.IsNullOrWhiteSpace(releaseType) &&
            IgnoredReleaseTypes.Contains(releaseType.Trim()))
        {
            return true;
        }

        return false;
    }

    internal static DateTime? ParseInstallDate(string? rawInstallDate)
    {
        if (string.IsNullOrWhiteSpace(rawInstallDate))
            return null;

        if (DateTime.TryParseExact(
            rawInstallDate.Trim(),
            "yyyyMMdd",
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out DateTime parsed
        ))
        {
            return DateTime.SpecifyKind(parsed.Date, DateTimeKind.Utc);
        }

        return null;
    }
}
