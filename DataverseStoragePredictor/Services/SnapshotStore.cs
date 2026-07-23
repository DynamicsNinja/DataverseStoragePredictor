using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DataverseStoragePredictor.Services
{
    public class TableSnapshotRow
    {
        public string Key { get; set; }
        public long? Records { get; set; }
        public double Bytes { get; set; }
    }

    public class StorageSnapshot
    {
        public DateTime TakenUtc { get; set; }
        public List<TableSnapshotRow> Rows { get; set; }
    }

    /// <summary>
    /// Persists one storage snapshot per completed load (per environment) under %APPDATA%, so
    /// later loads can compute the measured growth per table instead of relying on guesses.
    /// </summary>
    public class SnapshotStore
    {
        private const int MaxSnapshots = 40;

        private static string DirPath
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "DataverseStoragePredictor", "snapshots");
            }
        }

        private static string FileFor(string environmentId)
        {
            var safe = new string((environmentId ?? "unknown")
                .Select(c => char.IsLetterOrDigit(c) || c == '-' ? c : '_')
                .ToArray());
            return Path.Combine(DirPath, safe + ".json");
        }

        public List<StorageSnapshot> LoadAll(string environmentId)
        {
            try
            {
                var file = FileFor(environmentId);
                if (!File.Exists(file)) return new List<StorageSnapshot>();
                return JsonConvert.DeserializeObject<List<StorageSnapshot>>(File.ReadAllText(file))
                    ?? new List<StorageSnapshot>();
            }
            catch
            {
                return new List<StorageSnapshot>();
            }
        }

        /// <summary>All snapshots at least <paramref name="minAge"/> old, newest first.</summary>
        public List<StorageSnapshot> ListUsable(string environmentId, TimeSpan minAge)
        {
            return LoadAll(environmentId)
                .Where(s => DateTime.UtcNow - s.TakenUtc >= minAge)
                .OrderByDescending(s => s.TakenUtc)
                .ToList();
        }

        /// <summary>Most recent snapshot at least <paramref name="minAge"/> old — a same-session
        /// reload shouldn't produce meaningless near-zero-interval growth rates.</summary>
        public StorageSnapshot GetLatest(string environmentId, TimeSpan minAge)
        {
            return ListUsable(environmentId, minAge).FirstOrDefault();
        }

        public void Append(string environmentId, StorageSnapshot snapshot)
        {
            try
            {
                Directory.CreateDirectory(DirPath);
                var all = LoadAll(environmentId);
                all.Add(snapshot);
                while (all.Count > MaxSnapshots) all.RemoveAt(0);
                File.WriteAllText(FileFor(environmentId), JsonConvert.SerializeObject(all));
            }
            catch
            {
                // Snapshots are best-effort; never fail a load over them.
            }
        }
    }
}
