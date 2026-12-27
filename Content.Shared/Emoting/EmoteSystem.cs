namespace Content.Shared.Emoting;

public sealed class EmoteSystem : EntitySystem
{
    public bool AllowedByPreferences(EntityUid uid, string emoteId)
        => emoteId != "Ston" || !TryComp<Content.Shared.DetailExaminable.DetailExaminableComponent>(uid, out var detail)
            || detail.ERPStatus != Content.Shared._radiant.EnumERPStatus.NO;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<EmoteAttemptEvent>(OnEmoteAttempt);
    }

    public void SetEmoting(EntityUid uid, bool value, EmotingComponent? component = null)
    {
        if (value && !Resolve(uid, ref component))
            return;

        component = EnsureComp<EmotingComponent>(uid);

        if (component.Enabled == value)
            return;

        Dirty(uid, component);
    }

    private void OnEmoteAttempt(EmoteAttemptEvent args)
    {
        if (!TryComp(args.Uid, out EmotingComponent? emote) || !emote.Enabled)
            args.Cancel();
    }
}
