namespace NetStealth.Models;

public sealed class AppSettings
{
    public bool HideNetworkEnabled { get; set; }

    // Original values of the Windows connectivity-indicator settings, captured before hiding the
    // network status. A null value means the registry value did not exist.
    public bool IndicatorSnapshotCaptured { get; set; }
    public Dictionary<string, int?> IndicatorOriginalValues { get; set; } = [];

    // Written by older builds only; still read so their changes can be undone.
    public bool RegistrySnapshotCaptured { get; set; }
    public bool OriginalProbeValueExisted { get; set; }
    public int OriginalProbeValue { get; set; } = 1;
    public List<string> OriginalAdapterGuids { get; set; } = [];

    public List<string> BlockedAppPaths { get; set; } = [];
    public List<string> AllowedDomains { get; set; } = [];
}
