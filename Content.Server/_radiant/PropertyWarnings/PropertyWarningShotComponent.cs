namespace Content.Server._radiant.PropertyWarnings;

/// <summary>Groups all pellets fired together so a single shotgun blast is not several shots.</summary>
[RegisterComponent]
public sealed partial class PropertyWarningShotComponent : Component
{
    public Guid Id = Guid.NewGuid();
}
