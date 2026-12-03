using System;
using System.Linq;
using Content.Server._radiant.Messenger;
using Content.Server.CartridgeLoader;
using Content.Shared._radiant.Messenger;
using Content.Shared.CartridgeLoader;
using Content.Shared.PDA;
using Robust.Shared.GameObjects;
using Robust.Server.Player;

namespace Content.IntegrationTests.Tests.Utility;

public sealed class MessengerGroupTest
{
    [Test]
    public async Task GroupsValidateMembershipDeliverSeparateHistoryAndSupportInvitesAndLeaving()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, Fresh = true, Destructive = true });
        var map = await pair.CreateTestMap();
        try
        {
            await pair.Server.WaitAssertion(() =>
            {
                var em = pair.Server.EntMan;
                var players = pair.Server.ResolveDependency<IPlayerManager>();
                var session = players.Sessions.Single();
                var previous = session.AttachedEntity;
                var actor = em.SpawnEntity("MobHuman", map.GridCoords);
                players.SetAttachedEntity(session, actor);
                try
                {
                    var loader = em.System<CartridgeLoaderSystem>();
                    var pdas = Enumerable.Range(0, 4).Select(_ => em.SpawnEntity("PassengerPDA", map.GridCoords)).ToArray();
                    var programs = new EntityUid[4];
                    var components = new MessengerCartridgeComponent[4];
                    for (var i = 0; i < pdas.Length; i++)
                    {
                        var pda = em.GetComponent<PdaComponent>(pdas[i]);
                        pda.OwnerName = $"Member {i}";
                        pda.PdaOwner = actor;
                        Assert.That(loader.TryGetProgram<MessengerCartridgeComponent>(pdas[i], out var program, out var comp), Is.True);
                        programs[i] = program.Value;
                        components[i] = comp;
                        comp.Muted = true;
                    }
                    var addresses = pdas.Select(uid => em.GetNetEntity(uid)).ToArray();
                    void Action(int index, MessengerUiMessage message)
                    {
                        message.LoaderUid = addresses[index];
                        message.Actor = actor;
                        em.EventBus.RaiseLocalEvent(programs[index], (CartridgeMessageEvent)message);
                    }
                    void Send(int index, Guid group, string text)
                        => Action(index, new MessengerUiMessage(MessengerAction.Send, text: text, groupId: group));

                    Action(0, new MessengerUiMessage(MessengerAction.CreateGroup, text: "", members: [addresses[1]]));
                    Assert.That(components[0].SelectedGroup, Is.Null);
                    Action(0, new MessengerUiMessage(MessengerAction.CreateGroup, text: "No members"));
                    Assert.That(components[0].SelectedGroup, Is.Null);
                    em.GetComponent<PdaComponent>(pdas[3]).PdaOwner = null;
                    Action(0, new MessengerUiMessage(MessengerAction.CreateGroup, text: "Offline member", members: [addresses[3]]));
                    Assert.That(components[0].SelectedGroup, Is.Null);
                    em.GetComponent<PdaComponent>(pdas[3]).PdaOwner = actor;
                    Action(0, new MessengerUiMessage(MessengerAction.CreateGroup, text: "Team", members: [addresses[1], addresses[1]]));
                    Assert.That(components[0].SelectedGroup.HasValue, Is.True);
                    var group = components[0].SelectedGroup!.Value;
                    Action(2, new MessengerUiMessage(MessengerAction.SelectGroup, groupId: group));
                    Assert.That(components[2].SelectedGroup, Is.Null, "An outsider cannot select a group by guessing its ID.");
                    components[2].SelectedGroup = group; // Even a stale/forged selection is not membership.
                    Send(2, group, "intrusion");
                    Assert.That(components.All(comp => comp.Messages.Count == 0), Is.True);
                    components[2].SelectedGroup = null;
                    Send(0, group, "First group message");
                    Assert.That(components[1].Messages.Single().GroupId, Is.EqualTo(group));
                    Assert.That(components[1].Messages.Single().PeerName, Is.EqualTo("Member 0"));
                    Assert.That(components[1].GroupUnread[group], Is.EqualTo(1));
                    Assert.That(components[1].Unread, Is.Empty, "Group traffic does not create private-message badges.");
                    Assert.That(components[2].Messages, Is.Empty);
                    Send(0, group, "spam");
                    Assert.That(components[1].Messages, Has.Count.EqualTo(1));
                    components[0].NextGroupAction = TimeSpan.Zero;
                    Action(0, new MessengerUiMessage(MessengerAction.AddGroupMembers, groupId: group, members: [addresses[2]]));
                    Assert.That(components[2].Messages, Is.Empty, "Joining does not disclose older correspondence.");
                    Action(2, new MessengerUiMessage(MessengerAction.SelectGroup, groupId: group));
                    Assert.That(components[2].SelectedGroup, Is.EqualTo(group));
                    Send(2, group, "Reply");
                    Assert.That(components[0].Messages.Count(m => m.GroupId == group), Is.EqualTo(2));
                    Assert.That(components[1].Messages.Count(m => m.GroupId == group), Is.EqualTo(2));
                    Assert.That(components[2].Messages.Single().Incoming, Is.False);
                    Assert.That(components[3].Messages, Is.Empty);

                    Action(0, new MessengerUiMessage(MessengerAction.Select, addresses[1]));
                    Assert.That(components[0].SelectedGroup, Is.Null);
                    components[0].NextSend = TimeSpan.Zero;
                    Action(0, new MessengerUiMessage(MessengerAction.Send, addresses[1], "Private"));
                    Assert.That(components[1].Messages.Last().GroupId, Is.Null);
                    Assert.That(components[2].Messages, Has.Count.EqualTo(1));
                    Action(1, new MessengerUiMessage(MessengerAction.LeaveGroup, groupId: group));
                    Assert.That(components[1].Messages.Single().Text, Is.EqualTo("Private"));
                    Assert.That(components[1].GroupUnread, Is.Empty);
                    Action(1, new MessengerUiMessage(MessengerAction.SelectGroup, groupId: group));
                    Assert.That(components[1].SelectedGroup, Is.Null);
                    components[2].NextSend = TimeSpan.Zero;
                    Send(2, group, "After leaving");
                    Assert.That(components[1].Messages, Has.Count.EqualTo(1));
                    Assert.That(components[0].Messages.Last().Text, Is.EqualTo("After leaving"));

                    for (var i = 0; i < 205; i++)
                    {
                        components[2].NextSend = TimeSpan.Zero;
                        Send(2, group, $"Message {i}");
                    }
                    Assert.That(components[0].Messages, Has.Count.EqualTo(200));
                    Assert.That(components[0].GroupUnread[group], Is.EqualTo(200));
                    em.EventBus.RaiseEvent(EventSource.Local, new Content.Shared.GameTicking.RoundRestartCleanupEvent());
                    components[2].NextSend = TimeSpan.Zero;
                    Send(2, group, "Previous round");
                    Assert.That(components[0].Messages, Has.Count.EqualTo(200), "A previous round's group ID is invalid.");
                }
                finally { players.SetAttachedEntity(session, previous); }
            });
        }
        finally { await pair.CleanReturnAsync(); }
    }
}
