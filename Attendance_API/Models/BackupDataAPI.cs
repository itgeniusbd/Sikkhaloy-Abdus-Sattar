using System;

namespace Attendance_API.Models
{
    public class BackupDataAPI
    {
        public int DeviceID { get; set; }
        public TimeSpan EntryTime { get; set; }
        public DateTime EntryDate { get; set; }
        public string EntryDay { get; set; }
        public bool Is_Student { get; set; }
        public int ScheduleID { get; set; }

        /// <summary>Client Attendance_Record id (v4.0.94+, 0 from older clients); echoed in MatchedRecordIds.</summary>
        public int RecordID { get; set; }
    }
}