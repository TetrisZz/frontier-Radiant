using System.Linq;
using Content.Shared._radiant.PropertyWarnings;
using Content.Shared.GameTicking;

namespace Content.Client._radiant.PropertyWarnings;

public sealed class PropertyWarningSystem : EntitySystem
{
    private readonly Dictionary<Guid, PropertyWarningWindow> _windows = new();

    public override void Initialize()
    {
        SubscribeNetworkEvent<PropertyWarningEvent>(OnWarning);
        SubscribeLocalEvent<RoundRestartCleanupEvent>(_ => ClearWindows());
    }

    private void OnWarning(PropertyWarningEvent args)
    {
        if (_windows.ContainsKey(args.Id))
            return;
        var window = new PropertyWarningWindow(args);
        _windows[args.Id] = window;
        window.OnConfirmed += () => RaiseNetworkEvent(new PropertyWarningAcknowledgedEvent(args.Id));
        window.OnClose += () => _windows.Remove(args.Id);
        window.OpenCentered();
    }

    private void ClearWindows()
    {
        foreach (var window in _windows.Values.ToArray())
            window.ForceClose();
        _windows.Clear();
    }

    public override void Shutdown()
    {
        ClearWindows();
        base.Shutdown();
    }
}
