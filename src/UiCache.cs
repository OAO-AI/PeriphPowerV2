using System;
using System.IO;
using System.Threading;

namespace PeriphPower
{
    /// <summary>
    /// Removes Edge (--app) cache data inside the isolated ui-profile that is
    /// recreated automatically on the next launch. UI state (Default\Storage,
    /// Local Storage, Preferences) is kept. Used at startup (before Edge is
    /// launched) and on exit (after the window was asked to close).
    /// </summary>
    internal static class UiCache
    {
        private static readonly string[] DefaultCacheDirs = new string[]
        {
            "Cache", "Code Cache", "GPUCache", "DawnGraphiteCache", "DawnWebGPUCache",
            "Service Worker", "Shared Dictionary", "Site Characteristics Database",
            "optimization_guide_hint_cache_store", "EntityExtraction", "AutofillAiModelCache",
            "Feature Engagement Tracker", "Segmentation Platform", "JumpListIconsRecentWorkspacesV2",
            "EdgeCoupons", "EdgeWallet", "EdgeJourneys", "parcel_tracking_db", "discounts_db",
            "discount_infos_db", "commerce_subscription_db", "BudgetDatabase", "Nurturing",
            "DualEngine", "EdgeSessions", "Workspaces", "blob_storage",
            "EdgePushStorageWithConnectTokenAndKey", "Sync Data", "WebStorage",
            "Session Storage", "AutofillStrikeDatabase", "ClientCertificates",
            "Extension Rules", "Extension Scripts", "Extensions", "PersistentOriginTrials",
            "Media Cache"
        };

        public static void Clean(string profileDir, int rounds)
        {
            try
            {
                if (string.IsNullOrEmpty(profileDir) || !Directory.Exists(profileDir)) return;
                int max = Math.Max(1, rounds);
                for (int r = 0; r < max; r++)
                {
                    bool leftover = false;
                    try
                    {
                        string[] top = Directory.GetFileSystemEntries(profileDir);
                        foreach (string entry in top)
                        {
                            if (Directory.Exists(entry) &&
                                string.Equals(Path.GetFileName(entry), "Default", StringComparison.OrdinalIgnoreCase))
                                continue;
                            try { DeleteEntry(entry); }
                            catch { leftover = true; }
                        }
                        string def = Path.Combine(profileDir, "Default");
                        if (Directory.Exists(def))
                        {
                            foreach (string name in DefaultCacheDirs)
                            {
                                string p = Path.Combine(def, name);
                                try
                                {
                                    if (Directory.Exists(p)) Directory.Delete(p, true);
                                    else if (File.Exists(p)) File.Delete(p);
                                }
                                catch { leftover = true; }
                            }
                        }
                    }
                    catch { leftover = true; }
                    if (!leftover) break;
                    if (r < max - 1) Thread.Sleep(350);
                }
            }
            catch { }
        }

        private static void DeleteEntry(string path)
        {
            if (Directory.Exists(path)) Directory.Delete(path, true);
            else if (File.Exists(path)) File.Delete(path);
        }
    }
}