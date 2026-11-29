using Newtonsoft.Json;
using System.Collections.Generic;

namespace AttendanceDevice.ViewModel
{
    public class AttendanceSyncResultDto
    {
        [JsonProperty("matched")]
        public int Matched { get; set; }

        [JsonProperty("inserted")]
        public int Inserted { get; set; }

        [JsonProperty("smsQueued")]
        public int SmsQueued { get; set; }

        [JsonProperty("smsCancelled")]
        public int SmsCancelled { get; set; }

        [JsonProperty("message")]
        public string Message { get; set; }

        [JsonProperty("matchedDeviceIds")]
        public int[] MatchedDeviceIds { get; set; }

        /// <summary>
        /// API v4.0.94+: local RecordIDs the server confirmed it saved/merged. Null from an older API
        /// (then the legacy DeviceID based marking is used).
        /// </summary>
        [JsonProperty("matchedRecordIds")]
        public int[] MatchedRecordIds { get; set; }

        [JsonProperty("unmatched")]
        public List<AttendanceSyncUnmatchedDto> Unmatched { get; set; }
    }

    public class AttendanceSyncUnmatchedDto
    {
        [JsonProperty("recordId")]
        public int RecordId { get; set; }

        [JsonProperty("deviceId")]
        public int DeviceId { get; set; }

        [JsonProperty("code")]
        public string Code { get; set; }

        [JsonProperty("reason")]
        public string Reason { get; set; }
    }
}
