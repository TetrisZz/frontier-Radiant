using System.Linq;
using System.Reflection;
using Content.Client.Chat.TypingIndicator;
using Content.Client.UserInterface.Systems.Chat;
using Content.Shared.CCVar;
using Content.Shared.Chat;
using Content.Shared.Chat.TypingIndicator;
using Robust.Client.UserInterface;
using Robust.Server.Player;
using Robust.Shared.Configuration;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests.Utility;

public sealed class ChatTypingPrivacyTest
{
    [Test]
    public async Task AdminChatFocusAndTypingNeverShowAnIndicatorAboveTheCharacter()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings
            { Connected = true, Fresh = true, Destructive = true });
        try
        {
            var map = await pair.CreateTestMap();
            EntityUid user = default;
            await pair.Server.WaitAssertion(() =>
            {
                pair.Server.ResolveDependency<IConfigurationManager>().SetCVar(CCVars.ChatShowTypingIndicator, true);
                var em = pair.Server.EntMan;
                user = em.SpawnEntity("MobHuman", map.GridCoords);
                var players = pair.Server.ResolveDependency<IPlayerManager>();
                players.SetAttachedEntity(players.Sessions.Single(), user);
            });
            await pair.RunTicksSync(20);
            await pair.Client.WaitAssertion(() =>
            {
                Assert.That(pair.Client.ResolveDependency<IConfigurationManager>().GetCVar(CCVars.ChatShowTypingIndicator), Is.True);
                var controller = pair.Client.ResolveDependency<IUserInterfaceManager>().GetUIController<ChatUIController>();
                Assert.That(typeof(ChatUIController).GetField("_typingIndicator", BindingFlags.NonPublic | BindingFlags.Instance)!
                    .GetValue(controller), Is.Not.Null);
                controller.CurrentChannel = ChatSelectChannel.Local;
                controller.NotifyChatFocus(true);
                controller.NotifySpecificChatTextChange(ChatSelectChannel.Local);
                var typing = pair.Client.EntMan.System<TypingIndicatorSystem>();
                Assert.That(typeof(TypingIndicatorSystem).GetField("_isClientTyping", BindingFlags.NonPublic | BindingFlags.Instance)!
                    .GetValue(typing), Is.True);
            });
            await Check(TypingIndicatorState.Typing);

            await pair.Client.WaitAssertion(() =>
            {
                var controller = pair.Client.ResolveDependency<IUserInterfaceManager>().GetUIController<ChatUIController>();
                controller.CurrentChannel = ChatSelectChannel.Admin;
                controller.NotifyChatFocus(true);
            });
            await Check(TypingIndicatorState.None);
            await pair.Client.WaitAssertion(() =>
            {
                var controller = pair.Client.ResolveDependency<IUserInterfaceManager>().GetUIController<ChatUIController>();
                controller.NotifySpecificChatTextChange(ChatSelectChannel.Admin);
                controller.NotifyChatTextChange();
            });
            await Check(TypingIndicatorState.None);
            await pair.Client.WaitAssertion(() =>
            {
                var controller = pair.Client.ResolveDependency<IUserInterfaceManager>().GetUIController<ChatUIController>();
                controller.CurrentChannel = ChatSelectChannel.Local;
                controller.NotifyChatFocus(true);
            });
            await Check(TypingIndicatorState.Idle);

            async Task Check(TypingIndicatorState expected)
            {
                await pair.RunTicksSync(10);
                await pair.Server.WaitAssertion(() =>
                {
                    var em = pair.Server.EntMan;
                    Assert.That(em.System<SharedAppearanceSystem>().TryGetData(user, TypingIndicatorVisuals.State,
                        out TypingIndicatorState actual), Is.True);
                    Assert.That(actual, Is.EqualTo(expected));
                });
            }
        }
        finally { await pair.CleanReturnAsync(); }
    }
}
