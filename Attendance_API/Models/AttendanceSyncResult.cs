using System.Collections.Generic;

namespace Attendance_API.Models
{
    public class AttendanceSyncResult
    {
        public int Matched { get; set; }
        public int Inserted { get; set; }
        public int SmsQueued { get; set; }
        public string Message { get; set; }
        public int[] MatchedDeviceIds { get; set; }

        /// <summary>
        /// Client RecordIDs the server saved (v4.0.94+). Older clients ignore it; newer clients only mark
        /// these rows as synced. Null for requests that carry no RecordID.
        /// </summary>
        public int[] MatchedRecordIds { get; set; }

        /// <summary>Rows that were not saved, with a machine code and readable reason.</summary>
        public List<AttendanceSyncUnmatched> Unmatched { get; set; }

        /// <summary>Unsent Abs SMS removed because the row was corrected to Pre / Late / Late Abs.</summary>
        public int SmsCancelled { get; set; }
    }

    public class AttendanceSyncUnmatched
    {
        public int RecordID { get; set; }
        public int DeviceID { get; set; }

        /// <summary>unknown_device | row_not_found | disabled | save_failed | not_applicable</summary>
        public string Code { get; set; }

        public string Reason { get; set; }
    }
}
