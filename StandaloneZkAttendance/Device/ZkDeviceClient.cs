using System;
using System.Collections.Generic;
using System.Globalization;
using StandaloneZkAttendance.Models;
using zkemkeeper;

namespace StandaloneZkAttendance.Device
{
    internal sealed class DeviceConnectResult
    {
        public bool Success { get; set; }
        public string Message { get; set; }
        public string SerialNumber { get; set; }
        public string FirmwareVersion { get; set; }
        public string DeviceModel { get; set; }
    }

    internal sealed class ZkDeviceClient : IDisposable
    {
        private const int MachineNumber = 1;
        private CZKEM _zkem;
        private bool _eventsRegistered;

        public event Action<PunchRecord> LivePunch;
        public event Action DeviceDisconnected;

        public bool IsConnected { get; private set; }

        public DeviceConnectResult Connect(string ip, int port, int commKey)
        {
            var result = new DeviceConnectResult();

            if (string.IsNullOrWhiteSpace(ip))
            {
                result.Message = "Device IP দিন। / Enter the device IP.";
                return result;
            }

            if (port <= 0 || port > 65535)
            {
                result.Message = "Port 1 থেকে 65535 এর মধ্যে হতে হবে।";
                return result;
            }

            if (commKey < 0 || commKey > 999999)
            {
                result.Message = "Comm Key 0 থেকে 999999 এর মধ্যে হতে হবে।";
                return result;
            }

            if (!ZkSdkBootstrap.IsSdkInstalled())
            {
                result.Message = "ZKTeco SDK ইনস্টল নেই। অ্যাপ চালু করে SDK ইনস্টল সম্পন্ন করুন।";
                return result;
            }

            Disconnect();

            try
            {
                _zkem = new CZKEM();
            }
            catch (Exception ex)
            {
                result.Message = "ZKTeco SDK চালু হয়নি। zkemkeeper রেজিস্টার আছে কিনা দেখুন। " + ex.Message;
                return result;
            }

            if (!_zkem.SetCommPassword(commKey))
            {
                result.Message = "Comm Key সেট করা যায়নি। Error: " + LastError();
                return result;
            }

            if (!_zkem.Connect_Net(ip.Trim(), port))
            {
                result.Message = "ডিভাইসে সংযোগ হয়নি (" + ip.Trim() + ":" + port + ")। Error: " + LastError() +
                    "। IP, Port, Comm Key এবং একই LAN কিনা দেখুন।";
                return result;
            }

            IsConnected = true;
            result.Success = true;
            result.SerialNumber = ReadSerial();
            result.FirmwareVersion = ReadFirmware();
            result.DeviceModel = ReadModel();
            result.Message = "সংযোগ হয়েছে / Connected to " + ip.Trim() + ":" + port;

            RegisterLiveEvents();
            return result;
        }

        public void Disconnect()
        {
            UnregisterLiveEvents();
            if (_zkem != null && IsConnected)
            {
                try { _zkem.Disconnect(); }
                catch { }
            }

            IsConnected = false;
        }

        public List<PunchRecord> DownloadLogs(DateTime? fromInclusive, DateTime? toExclusive, out string error)
        {
            error = null;
            var logs = new List<PunchRecord>();
            if (!IsConnected || _zkem == null)
            {
                error = "আগে ডিভাইসে সংযোগ করুন। / Connect to the device first.";
                return logs;
            }

            var names = ReadUserNames();
            _zkem.EnableDevice(MachineNumber, false);
            try
            {
                var usedRangeRead = false;
                if (fromInclusive.HasValue && toExclusive.HasValue)
                {
                    var fromText = fromInclusive.Value.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
                    var toText = toExclusive.Value.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
                    usedRangeRead = _zkem.ReadTimeGLogData(MachineNumber, fromText, toText);
                    if (!usedRangeRead)
                    {
                        var rangeError = LastErrorCode();
                        if (rangeError == 0)
                            return logs;
                    }
                }

                if (!usedRangeRead)
                {
                    if (!_zkem.ReadGeneralLogData(MachineNumber))
                    {
                        var readError = LastErrorCode();
                        if (readError == 0)
                            return logs;

                        error = "ডিভাইস থেকে পাঞ্চ পড়া যায়নি। Error: " + readError;
                        return logs;
                    }
                }

                string enrollNumber;
                int verifyMode;
                int inOutMode;
                int year;
                int month;
                int day;
                int hour;
                int minute;
                int second;
                var workCode = 0;

                while (_zkem.SSR_GetGeneralLogData(
                    MachineNumber,
                    out enrollNumber,
                    out verifyMode,
                    out inOutMode,
                    out year,
                    out month,
                    out day,
                    out hour,
                    out minute,
                    out second,
                    ref workCode))
                {
                    DateTime punchTime;
                    try
                    {
                        punchTime = new DateTime(year, month, day, hour, minute, second);
                    }
                    catch
                    {
                        continue;
                    }

                    if (fromInclusive.HasValue && punchTime < fromInclusive.Value)
                        continue;
                    if (toExclusive.HasValue && punchTime >= toExclusive.Value)
                        continue;

                    logs.Add(CreatePunch(enrollNumber, punchTime, verifyMode, inOutMode, workCode, 0, "Device log", names));
                }
            }
            catch (Exception ex)
            {
                error = ex.Message;
            }
            finally
            {
                try { _zkem.EnableDevice(MachineNumber, true); }
                catch { }
            }

            logs.Sort((a, b) => b.PunchDateTime.CompareTo(a.PunchDateTime));
            return logs;
        }

        public void Dispose()
        {
            Disconnect();
            _zkem = null;
        }

        private void RegisterLiveEvents()
        {
            if (_zkem == null || _eventsRegistered)
                return;

            _zkem.OnAttTransactionEx -= OnAttTransactionEx;
            _zkem.OnDisConnected -= OnDisconnected;
            if (_zkem.RegEvent(MachineNumber, 1))
            {
                _zkem.OnAttTransactionEx += OnAttTransactionEx;
                _zkem.OnDisConnected += OnDisconnected;
                _eventsRegistered = true;
            }
        }

        private void UnregisterLiveEvents()
        {
            if (_zkem == null)
                return;

            try
            {
                _zkem.OnAttTransactionEx -= OnAttTransactionEx;
                _zkem.OnDisConnected -= OnDisconnected;
            }
            catch { }

            _eventsRegistered = false;
        }

        private void OnAttTransactionEx(string enrollNumber, int isInValid, int attState, int verifyMethod, int year, int month, int day, int hour, int minute, int second, int workCode)
        {
            DateTime punchTime;
            try
            {
                punchTime = new DateTime(year, month, day, hour, minute, second);
            }
            catch
            {
                return;
            }

            var punch = CreatePunch(enrollNumber, punchTime, verifyMethod, attState, workCode, isInValid, "Live", null);
            var handler = LivePunch;
            if (handler != null)
                handler(punch);
        }

        private void OnDisconnected()
        {
            IsConnected = false;
            var handler = DeviceDisconnected;
            if (handler != null)
                handler();
        }

        private Dictionary<string, string> ReadUserNames()
        {
            var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (_zkem == null)
                return names;

            try
            {
                _zkem.ReadAllUserID(MachineNumber);
                string enrollNumber;
                string name;
                string password;
                int privilege;
                bool enabled;
                while (_zkem.SSR_GetAllUserInfo(MachineNumber, out enrollNumber, out name, out password, out privilege, out enabled))
                {
                    if (!string.IsNullOrWhiteSpace(enrollNumber) && !names.ContainsKey(enrollNumber))
                        names[enrollNumber] = name ?? "";
                }
            }
            catch
            {
            }

            return names;
        }

        private static PunchRecord CreatePunch(
            string enrollNumber,
            DateTime punchTime,
            int verifyMode,
            int inOutMode,
            int workCode,
            int isInvalid,
            string source,
            Dictionary<string, string> names)
        {
            var userId = enrollNumber ?? "";
            string userName = "";
            if (names != null)
                names.TryGetValue(userId, out userName);

            return new PunchRecord
            {
                UserId = userId,
                UserName = userName ?? "",
                PunchTime = punchTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                VerifyMode = verifyMode,
                InOutMode = inOutMode,
                WorkCode = workCode,
                IsInvalid = isInvalid,
                Source = source
            };
        }

        private string ReadSerial()
        {
            try
            {
                string serial;
                if (_zkem.GetSerialNumber(MachineNumber, out serial))
                    return serial ?? "";
            }
            catch { }
            return "";
        }

        private string ReadFirmware()
        {
            try
            {
                var firmware = "";
                if (_zkem.GetFirmwareVersion(MachineNumber, ref firmware))
                    return firmware ?? "";
            }
            catch { }
            return "";
        }

        private string ReadModel()
        {
            try
            {
                string model;
                if (_zkem.GetDeviceStrInfo(MachineNumber, 1, out model))
                    return model ?? "";
            }
            catch { }
            return "";
        }

        private string LastError()
        {
            return LastErrorCode().ToString(CultureInfo.InvariantCulture);
        }

        private int LastErrorCode()
        {
            var code = 0;
            try
            {
                if (_zkem != null)
                    _zkem.GetLastError(ref code);
            }
            catch { }
            return code;
        }
    }
}