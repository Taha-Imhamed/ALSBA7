namespace NetStealth.Models;

public sealed class RegistrySnapshot
{
    public bool Captured { get; set; }
    public bool ValueExisted { get; set; }
    public int Value { get; set; } = 1;
}
