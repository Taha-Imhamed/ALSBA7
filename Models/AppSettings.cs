namespace NetStealth.Models;

public sealed class AppSettings
{
    public bool HideNetworkEnabled { get; set; }
    public bool RegistrySnapshotCaptured { get; set; }
    public bool OriginalProbeValueExisted { get; set; }
    public int OriginalProbeValue { get; set; } = 1;
    public List<string> OriginalAdapterGuids { get; set; } = [];
    public List<string> BlockedAppPaths { get; set; } = [];
    public List<string> AllowedDomains { get; set; } = [];
}
