namespace Content.Server._radiant.PropertyWarnings;

/// <summary>Warns players about property rules on the entire grid containing this marker.</summary>
[RegisterComponent]
public sealed partial class PropertyWarningAreaComponent : Component
{
    [DataField] public bool Enabled = true;
    [DataField] public string PointName = string.Empty;
    [DataField] public string Title = "property-warning-title";
    [DataField] public string Message = "property-warning-message";
    [DataField] public int ProjectileHits = 3;
    [DataField] public TimeSpan ProjectileWindow = TimeSpan.FromSeconds(10);
    [DataField] public HashSet<string> ToolQualities = ["Screwing", "Prying", "Anchoring", "Welding", "Cutting", "Sawing"];
}
