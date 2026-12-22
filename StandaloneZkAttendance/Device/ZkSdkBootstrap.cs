using System;
using System.Diagnostics;
using System.IO;
using System.Windows.Forms;

namespace StandaloneZkAttendance.Device
{
    internal static class ZkSdkBootstrap
    {
        public static string AppDirectory
        {
            get { return AppDomain.CurrentDomain.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar); }
        }

        public static bool IsSdkInstalled()
        {
            var windowsDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            var targetDir = Path.Combine(windowsDir, Environment.Is64BitOperatingSystem ? "SysWOW64" : "System32");
            return File.Exists(Path.Combine(targetDir, "zkemkeeper.dll"));
        }

        public static void EnsureInstalled(IWin32Window owner)
        {
            if (IsSdkInstalled())
                return;

            var helperPath = Path.Combine(AppDirectory, "ZKdllRegistrationApp.exe");
            var sdkSourcePath = Path.Combine(AppDirectory, "libs", "Zktec 32bit");

            if (!File.Exists(helperPath) || !Directory.Exists(sdkSourcePath))
            {
                MessageBox.Show(
                    owner,
                    "এই পিসিতে ZKTeco SDK নেই, এবং অ্যাপ ফোল্ডারে SDK ফাইলও পাওয়া যায়নি।\n\n" +
                    "Visual Studio দিয়ে StandaloneZkAttendance প্রজেক্ট বিল্ড করুন, তারপর আবার চালান।\n\n" +
                    "ZKTeco SDK is not installed, and the SDK files are missing from the app folder.",
                    "Device SDK Required",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
                return;
            }

            var answer = MessageBox.Show(
                owner,
                "ডিভাইসের সাথে কথা বলতে একবার ZKTeco SDK ইনস্টল করতে হবে।\n\n" +
                "OK চাপুন, তারপর Windows-এর Administrator অনুমতি দিন। প্রতিটি পিসিতে এটা একবারই লাগে।\n\n" +
                "This PC needs a one-time ZKTeco SDK install. Click OK and allow Administrator permission.",
                "Install Device SDK",
                MessageBoxButtons.OKCancel,
                MessageBoxIcon.Information);

            if (answer != DialogResult.OK)
                return;

            if (!TryRegisterSdk(helperPath, sdkSourcePath))
            {
                MessageBox.Show(
                    owner,
                    "SDK ইনস্টল শেষ হয়নি।\n\nএই ফাইলে রাইট-ক্লিক করে Run as administrator দিন:\n" +
                    helperPath + "\n\nSDK folder:\n" + sdkSourcePath,
                    "Device SDK",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
            }
        }

        private static bool TryRegisterSdk(string helperPath, string sdkSourcePath)
        {
            try
            {
                var startInfo = new ProcessStartInfo
                {
                    FileName = helperPath,
                    Arguments = "\"" + sdkSourcePath + "\"",
                    Verb = "runas",
                    UseShellExecute = true,
                    WorkingDirectory = AppDirectory
                };

                using (var process = Process.Start(startInfo))
                {
                    if (process != null)
                        process.WaitForExit();
                }
            }
            catch
            {
                return false;
            }

            return IsSdkInstalled();
        }
    }
}