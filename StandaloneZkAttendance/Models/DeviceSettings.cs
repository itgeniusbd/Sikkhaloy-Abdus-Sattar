using System.Runtime.Serialization;

namespace StandaloneZkAttendance.Models
{
    [DataContract]
    public class DeviceSettings
    {
        [DataMember]
        public string DeviceIp { get; set; }

        [DataMember]
        public int Port { get; set; }

        [DataMember]
        public int CommKey { get; set; }

        public static DeviceSettings CreateDefault()
        {
            return new DeviceSettings
            {
                DeviceIp = "192.168.0.201",
                Port = 4370,
                CommKey = 2015
            };
        }
    }
}