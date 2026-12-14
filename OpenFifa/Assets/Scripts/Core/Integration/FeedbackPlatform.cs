namespace OpenFifa.Core
{
    /// <summary>
    /// Turns Unity's RuntimePlatform name (passed as a string so this stays pure C#) plus the device model into the
    /// platform label used in feedback issues. iPads report RuntimePlatform.IPhonePlayer, so the device model decides.
    /// </summary>
    public static class FeedbackPlatform
    {
        public static string Name(string runtimePlatform, string deviceModel, bool isEditor = false)
        {
            if (isEditor) return "Unity Editor";
            switch (runtimePlatform)
            {
                case "IPhonePlayer":
                    return deviceModel != null && deviceModel.StartsWith("iPad") ? "iPadOS" : "iOS";
                case "OSXPlayer": return "macOS";
                case "WindowsPlayer": return "Windows";
                case "LinuxPlayer": return "Linux";
                case "Android": return "Android";
                case "WebGLPlayer": return "Web";
                default: return string.IsNullOrWhiteSpace(runtimePlatform) ? null : runtimePlatform.Trim();
            }
        }
    }
}
