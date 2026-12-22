using System;
using System.Runtime.Serialization;

namespace StandaloneZkAttendance.Models
{
    [DataContract]
    public class PunchRecord
    {
        [DataMember]
        public string UserId { get; set; }

        [DataMember]
        public string UserName { get; set; }

        [DataMember]
        public string PunchTime { get; set; }

        [DataMember]
        public int VerifyMode { get; set; }

        [DataMember]
        public int InOutMode { get; set; }

        [DataMember]
        public int WorkCode { get; set; }

        [DataMember]
        public int IsInvalid { get; set; }

        [DataMember]
        public string Source { get; set; }

        public DateTime PunchDateTime
        {
            get
            {
                DateTime value;
                return DateTime.TryParse(PunchTime, out value) ? value : DateTime.MinValue;
            }
        }

        public string UniqueKey
        {
            get
            {
                return (UserId ?? "") + "|" + (PunchTime ?? "") + "|" + VerifyMode + "|" + InOutMode + "|" + WorkCode;
            }
        }

        public string VerifyLabel
        {
            get { return DescribeVerify(VerifyMode); }
        }

        public string InOutLabel
        {
            get { return DescribeInOut(InOutMode); }
        }

        public static string DescribeVerify(int mode)
        {
            switch (mode)
            {
                case 0: return "Password / পাসওয়ার্ড";
                case 1: return "Fingerprint / আঙুল";
                case 2: return "Card / কার্ড";
                case 15: return "Face / মুখ";
                default: return "Mode " + mode;
            }
        }

        public static string DescribeInOut(int mode)
        {
            switch (mode)
            {
                case 0: return "In / প্রবেশ";
                case 1: return "Out / প্রস্থান";
                case 2: return "Break out";
                case 3: return "Break in";
                case 4: return "OT in";
                case 5: return "OT out";
                default: return "State " + mode;
            }
        }
    }
}