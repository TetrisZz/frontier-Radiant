namespace Content.Server.GameTicking;

/// <summary>
/// Raised at an accepted round restart, before changing run level, moving players or cleaning entities.
/// Persistent systems can capture the final inventory while the old round and its logs still exist.
/// </summary>
public sealed class RoundRestartingEvent : EntityEventArgs
{
}
