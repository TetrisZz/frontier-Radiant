using System.IO;
using System.Text;
using Robust.Shared.ContentPack;
using Robust.Shared.Utility;

namespace Content.Server._Triad.Shipyard;

internal enum ShipSaveStatus
{
    Unknown,
    Available,
    Deployed,
    RecoveryRequired,
    Revoked,
    Superseded,
    Blocked,
}

internal sealed class ShipSaveAvailabilityStore(IWritableDirProvider files, Guid startupId)
{
    private static ResPath PathFor(string hash) => new($"/Shipyard/available/{hash}.bin");
    private static ResPath ReplacementPath(string hash) => new($"/Shipyard/replacements/{hash}.bin");
    private static ResPath BlockPath(string hash) => new($"/Shipyard/blocked/{hash}.bin");

    public bool IsBlocked(string hash) => files.Exists(BlockPath(hash));

    public bool SetBlocked(string hash, bool blocked)
    {
        var path = BlockPath(hash);
        if (files.Exists(path) == blocked)
            return false;

        if (blocked)
        {
            files.CreateDir(path.Directory);
            using var marker = files.Open(path, FileMode.CreateNew);
        }
        else
        {
            files.Delete(path);
        }

        return true;
    }

    public bool IsKnown(string hash) => GetStatus(hash) != ShipSaveStatus.Unknown;
    public bool IsAvailable(string hash) => GetStatus(hash) == ShipSaveStatus.Available;

    public ShipSaveStatus GetStatus(string hash)
    {
        if (IsBlocked(hash))
            return ShipSaveStatus.Blocked;
        if (files.Exists(ReplacementPath(hash)))
            return ShipSaveStatus.Superseded;

        var path = PathFor(hash);
        if (!files.Exists(path))
            return ShipSaveStatus.Unknown;
        using var stream = files.OpenRead(path);
        switch (stream.ReadByte())
        {
            case 1:
                return ShipSaveStatus.Available;
            case 2:
                Span<byte> deployment = stackalloc byte[16];
                if (stream.ReadAtLeast(deployment, deployment.Length, throwOnEndOfStream: false) != deployment.Length)
                    return ShipSaveStatus.Superseded;
                return new Guid(deployment) == startupId ? ShipSaveStatus.Deployed : ShipSaveStatus.RecoveryRequired;
            case 3:
                return ShipSaveStatus.RecoveryRequired;
            case 4:
                Span<byte> previous = stackalloc byte[32];
                if (stream.ReadAtLeast(previous, previous.Length, throwOnEndOfStream: false) != previous.Length)
                    return ShipSaveStatus.Superseded;
                var replacement = ReplacementPath(Convert.ToHexString(previous));
                if (!files.Exists(replacement))
                    return ShipSaveStatus.Superseded;
                using (var reader = new StreamReader(files.OpenRead(replacement)))
                    return reader.ReadToEnd() == hash ? ShipSaveStatus.Available : ShipSaveStatus.Superseded;
            case 0:
                return ShipSaveStatus.Revoked;
            default:
                return ShipSaveStatus.Superseded;
        }
    }

    public void MakeAvailable(string hash) => Write(hash, 1);
    public void Deploy(string hash) => Write(hash, 2, startupId.ToByteArray());
    public void RequireRecovery(string hash) => Write(hash, 3);
    public void Revoke(string hash) => Write(hash, 0);

    public void Replace(string previous, string next)
    {
        // Publishing this link commits both sides of the replacement. A crash before the rename
        // leaves the old snapshot recoverable and the unconfirmed replacement inaccessible.
        var committed = ReplacementPath(previous);
        var pending = committed.WithName($"{previous}.pending");
        files.CreateDir(committed.Directory);
        Write(next, 4, Convert.FromHexString(previous));
        using (var stream = files.OpenWrite(pending))
            stream.Write(Encoding.ASCII.GetBytes(next));
        files.Rename(pending, committed);
    }

    private void Write(string hash, byte state, ReadOnlySpan<byte> data = default)
    {
        var path = PathFor(hash);
        files.CreateDir(path.Directory);
        using var stream = files.OpenWrite(path);
        stream.WriteByte(state);
        stream.Write(data);
    }
}
