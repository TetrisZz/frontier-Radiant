using System;
using Content.Server._Triad.Shipyard;
using NUnit.Framework;
using Robust.Shared.ContentPack;
using Robust.Shared.Utility;

namespace Content.Tests.Server._Triad;

[TestFixture]
public sealed class ShipSaveAvailabilityTest
{
    [Test]
    public void DeploymentRequiresRecoveryAfterRestart()
    {
        var files = new VirtualWritableDirProvider();
        var running = new ShipSaveAvailabilityStore(files, Guid.NewGuid());
        Assert.That(running.IsAvailable("ship"), Is.False);
        Assert.That(running.IsKnown("ship"), Is.False);
        running.MakeAvailable("ship");
        Assert.That(running.IsKnown("ship"), Is.True);
        Assert.That(running.IsAvailable("ship"), Is.True);
        running.Deploy("ship");
        Assert.That(running.IsAvailable("ship"), Is.False);
        var restarted = new ShipSaveAvailabilityStore(files, Guid.NewGuid());
        Assert.That(restarted.GetStatus("ship"), Is.EqualTo(ShipSaveStatus.RecoveryRequired));
        Assert.That(restarted.SetBlocked("ship", true), Is.True);
        var blockedRestart = new ShipSaveAvailabilityStore(files, Guid.NewGuid());
        Assert.That(blockedRestart.GetStatus("ship"), Is.EqualTo(ShipSaveStatus.Blocked));
        Assert.That(blockedRestart.SetBlocked("ship", false), Is.True);
        Assert.That(restarted.GetStatus("ship"), Is.EqualTo(ShipSaveStatus.RecoveryRequired));
        restarted.Deploy("ship");
        Assert.That(restarted.IsAvailable("ship"), Is.False);
        Assert.That(new ShipSaveAvailabilityStore(files, Guid.NewGuid()).GetStatus("ship"),
            Is.EqualTo(ShipSaveStatus.RecoveryRequired));
    }

    [Test]
    public void ReplacedAndSoldSnapshotsStayRevokedAfterRestart()
    {
        var files = new VirtualWritableDirProvider();
        var running = new ShipSaveAvailabilityStore(files, Guid.NewGuid());
        var old = new string('A', 64);
        var next = new string('B', 64);
        running.MakeAvailable(old);
        running.Deploy(old);
        running.Replace(old, next);
        var restarted = new ShipSaveAvailabilityStore(files, Guid.NewGuid());
        Assert.That(restarted.GetStatus(old), Is.EqualTo(ShipSaveStatus.Superseded));
        Assert.That(restarted.IsAvailable(next), Is.True);
        restarted.Deploy(next);
        restarted.Revoke(next);
        Assert.That(new ShipSaveAvailabilityStore(files, Guid.NewGuid()).GetStatus(next),
            Is.EqualTo(ShipSaveStatus.Revoked));
    }

    [Test]
    public void FailedReplacementLeavesRecoverySnapshotIntact()
    {
        var files = new VirtualWritableDirProvider();
        var running = new ShipSaveAvailabilityStore(files, Guid.NewGuid());
        var old = new string('A', 64);
        var next = new string('B', 64);
        running.MakeAvailable(old);
        running.Deploy(old);
        // Simulate termination after writing the candidate, before publishing the replacement link.
        using (var stream = files.OpenWrite(new ResPath($"/Shipyard/available/{next}.bin")))
        {
            stream.WriteByte(4);
            stream.Write(Convert.FromHexString(old));
        }
        var restarted = new ShipSaveAvailabilityStore(files, Guid.NewGuid());
        Assert.That(restarted.GetStatus(old), Is.EqualTo(ShipSaveStatus.RecoveryRequired));
        Assert.That(restarted.GetStatus(next), Is.EqualTo(ShipSaveStatus.Superseded));
    }

    [Test]
    public void CorruptDeploymentMarkerDoesNotEnableLoading()
    {
        var files = new VirtualWritableDirProvider();
        files.CreateDir(new ResPath("/Shipyard/available"));
        using (var stream = files.OpenWrite(new ResPath("/Shipyard/available/broken.bin")))
            stream.WriteByte(2);
        Assert.That(new ShipSaveAvailabilityStore(files, Guid.NewGuid()).IsAvailable("broken"), Is.False);
    }
}
