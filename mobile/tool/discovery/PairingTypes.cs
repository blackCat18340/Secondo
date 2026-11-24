namespace ScreenBridge.App;
internal sealed record PairingChallenge(string RequestId, string Code, string DeviceId, string DeviceName, int ExpiresInSeconds);
internal sealed record PairingDecision(bool RememberDevice);
internal sealed record PairingCredential(string HostId, string PairingToken, string DeviceId, string DeviceName, bool RememberedHost, bool RememberedDevice);
internal sealed class PairingCancelledException : Exception;
