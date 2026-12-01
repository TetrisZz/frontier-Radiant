using Robust.Shared.Serialization;

namespace Content.Shared._radiant.PropertyWarnings;

[Serializable, NetSerializable]
public sealed class PropertyWarningEvent(Guid id, string title, string message, string pointName) : EntityEventArgs
{
    public Guid Id = id;
    public string Title = title;
    public string Message = message;
    public string PointName = pointName;
}

[Serializable, NetSerializable]
public sealed class PropertyWarningAcknowledgedEvent(Guid id) : EntityEventArgs
{
    public Guid Id = id;
}
