using System.Runtime.CompilerServices;

// The rolled-back check programs under Hybrid\Tools call the internal face-attendance members directly.
[assembly: InternalsVisibleTo("FaceSmsTimeoutCheck")]
[assembly: InternalsVisibleTo("FaceNotifyCheck")]
[assembly: InternalsVisibleTo("DevicePushCheck")]
