using System.Collections.Generic;
using System.IO;
using System.Text;
using StandaloneZkAttendance.Models;

namespace StandaloneZkAttendance.Storage
{
    internal static class PunchExport
    {
        public static void WriteCsv(string path, IEnumerable<PunchRecord> punches)
        {
            var builder = new StringBuilder();
            builder.AppendLine("User ID,Name,Time,Verify,In/Out,Work Code,Source");
            if (punches != null)
            {
                foreach (var punch in punches)
                {
                    if (punch == null)
                        continue;
                    builder.Append(Csv(punch.UserId)).Append(',');
                    builder.Append(Csv(punch.UserName)).Append(',');
                    builder.Append(Csv(punch.PunchTime)).Append(',');
                    builder.Append(Csv(punch.VerifyLabel)).Append(',');
                    builder.Append(Csv(punch.InOutLabel)).Append(',');
                    builder.Append(punch.WorkCode).Append(',');
                    builder.Append(Csv(punch.Source));
                    builder.AppendLine();
                }
            }

            File.WriteAllText(path, builder.ToString(), new UTF8Encoding(true));
        }

        private static string Csv(string value)
        {
            var text = value ?? "";
            if (text.IndexOfAny(new[] { ',', '"', '\n', '\r' }) >= 0)
                return "\"" + text.Replace("\"", "\"\"") + "\"";
            return text;
        }
    }
}
