using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization.Json;
using StandaloneZkAttendance.Models;

namespace StandaloneZkAttendance.Storage
{
    internal sealed class LocalStore
    {
        private readonly string _folder;
        private readonly string _settingsPath;
        private readonly string _punchesPath;

        public LocalStore()
        {
            _folder = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "StandaloneZkAttendance");
            _settingsPath = Path.Combine(_folder, "settings.json");
            _punchesPath = Path.Combine(_folder, "punches.json");
        }

        public string Folder
        {
            get { return _folder; }
        }

        public DeviceSettings LoadSettings()
        {
            var loaded = ReadJson<DeviceSettings>(_settingsPath);
            if (loaded == null)
                return DeviceSettings.CreateDefault();

            if (string.IsNullOrWhiteSpace(loaded.DeviceIp))
                loaded.DeviceIp = "192.168.0.201";
            if (loaded.Port <= 0 || loaded.Port > 65535)
                loaded.Port = 4370;
            if (loaded.CommKey < 0 || loaded.CommKey > 999999)
                loaded.CommKey = 2015;
            return loaded;
        }

        public void SaveSettings(DeviceSettings settings)
        {
            WriteJson(_settingsPath, settings ?? DeviceSettings.CreateDefault());
        }

        public List<PunchRecord> LoadPunches()
        {
            var loaded = ReadJson<List<PunchRecord>>(_punchesPath);
            return loaded ?? new List<PunchRecord>();
        }

        public List<PunchRecord> MergeAndSave(IEnumerable<PunchRecord> incoming)
        {
            var existing = LoadPunches();
            var map = new Dictionary<string, PunchRecord>(StringComparer.Ordinal);
            foreach (var row in existing)
            {
                if (row == null)
                    continue;
                map[row.UniqueKey] = row;
            }

            if (incoming != null)
            {
                foreach (var row in incoming)
                {
                    if (row == null)
                        continue;
                    PunchRecord current;
                    if (map.TryGetValue(row.UniqueKey, out current))
                    {
                        if (string.IsNullOrWhiteSpace(current.UserName) && !string.IsNullOrWhiteSpace(row.UserName))
                            current.UserName = row.UserName;
                        if (string.IsNullOrWhiteSpace(current.Source))
                            current.Source = row.Source;
                    }
                    else
                    {
                        map[row.UniqueKey] = row;
                    }
                }
            }

            var merged = map.Values
                .OrderByDescending(p => p.PunchDateTime)
                .ThenBy(p => p.UserId)
                .ToList();
            WriteJson(_punchesPath, merged);
            return merged;
        }

        private static T ReadJson<T>(string path) where T : class
        {
            try
            {
                if (!File.Exists(path))
                    return null;

                using (var stream = File.OpenRead(path))
                {
                    var serializer = new DataContractJsonSerializer(typeof(T));
                    return serializer.ReadObject(stream) as T;
                }
            }
            catch
            {
                return null;
            }
        }

        private void WriteJson<T>(string path, T value)
        {
            Directory.CreateDirectory(_folder);
            var tempPath = path + ".tmp";
            using (var stream = File.Create(tempPath))
            {
                var serializer = new DataContractJsonSerializer(typeof(T));
                serializer.WriteObject(stream, value);
            }

            if (File.Exists(path))
                File.Delete(path);
            File.Move(tempPath, path);
        }
    }
}