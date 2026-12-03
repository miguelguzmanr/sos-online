using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SosOnline.Net;
using Xunit;

namespace SosOnline.Tests;

/// <summary>
/// Every typed message encodes to the bytes the hand-written code sent before (protocol 28, so PCs on v1.28.0 still
/// understand them), and reads back what was written.
/// </summary>
public class MessagesTests
{
    /// <summary>The bytes the old code produced: the type byte, then the fields in its order.</summary>
    private static byte[] Old(Msg type, Action<BinaryWriter> fields)
    {
        var (w, ms) = Protocol.Begin(type);
        fields(w);
        w.Flush();
        return ms.ToArray();
    }

    private static byte[] New(IMessage m) => Protocol.Encode(m).ToArray();

    /// <summary>A reader past the type byte, as Session's dispatch hands it on.</summary>
    private static BinaryReader Reader(IMessage m, out Msg type)
    {
        var r = new BinaryReader(new MemoryStream(New(m)));
        type = (Msg)r.ReadByte();
        return r;
    }

    private static T RoundTrip<T>(T m, Func<BinaryReader, T> read) where T : IMessage
    {
        var r = Reader(m, out var type);
        Assert.Equal(m.Type, type);
        var back = read(r);
        Assert.Equal(r.BaseStream.Length, r.BaseStream.Position);
        return back;
    }

    public static IEnumerable<object[]> Cases()
    {
        object[] C(IMessage m, Msg type, Action<BinaryWriter> old) => new object[] { m, Old(type, old) };
        byte[] piece = { 1, 2, 3, 250 };
        yield return C(new RejectMessage("the game is full."), Msg.Reject, w => w.Write("the game is full."));
        yield return C(PingMessage.Ping(12.5), Msg.Ping, w => w.Write(12.5));
        yield return C(PingMessage.Pong(12.5), Msg.Pong, w => w.Write(12.5));
        yield return C(new WelcomeMessage(2, true, false, true), Msg.Welcome, w => { w.Write(2); w.Write(true); w.Write(false); w.Write(true); });
        yield return C(new RosterMessage(new ulong[] { 76561198000000001, 27101, 0 }, new[] { "Robin", "Sam", null }), Msg.Roster,
            w => { w.Write(76561198000000001UL); w.Write("Robin"); w.Write(27101UL); w.Write("Sam"); w.Write(0UL); w.Write(""); });
        yield return C(new FileMessage(4, "SOS_SaveSlot0.sos", piece), Msg.File, w => { w.Write(4); w.Write("SOS_SaveSlot0.sos"); w.WriteBytes(piece); });
        yield return C(new FilesDoneMessage(4, 3, true), Msg.FilesDone, w => { w.Write(4); w.Write(3); w.Write(true); });
        yield return C(new AreaFilesMessage(5, new List<(string, byte[])> { ("a.sos", piece), ("b.sos", Array.Empty<byte>()) }), Msg.AreaFiles,
            w => { w.Write(5); w.Write(2); w.Write("a.sos"); w.WriteBytes(piece); w.Write("b.sos"); w.WriteBytes(Array.Empty<byte>()); });
        yield return C(new ReadyMessage(4, 1234.25), Msg.Ready, w => { w.Write(4); w.Write(1234.25); });
        yield return C(new DlcOwnedMessage(new List<int> { 1912040 }), Msg.DlcOwned, w => { w.Write(1); w.Write(1912040); });
        yield return C(new BarrierStepMessage(Msg.Loaded, 3, 260), Msg.Loaded, w => { w.Write(3); w.Write(260); });
        yield return C(new BarrierStepMessage(Msg.LevelUpReady, 1, 3598), Msg.LevelUpReady, w => { w.Write(1); w.Write(3598); });
        yield return C(new BarrierStepMessage(Msg.LevelUpRelease, 1, 3608), Msg.LevelUpRelease, w => { w.Write(1); w.Write(3608); });
        yield return C(new LoadReleaseMessage(3, 269, 27.02), Msg.LoadRelease, w => { w.Write(3); w.Write(269); w.Write(27.02); });
        yield return C(new AdditiveReachedMessage("f1050:activate", 1062), Msg.AdditiveReached, w => { w.Write("f1050:activate"); w.Write(1062); });
        yield return C(new AdditiveReleaseMessage("f1050:activate", 1070, 40.5), Msg.AdditiveRelease, w => { w.Write("f1050:activate"); w.Write(1070); w.Write(40.5); });
        yield return C(new CaughtUpMessage(2146), Msg.CaughtUp, w => w.Write(2146));
        yield return C(new MergeMessage(2150, 2), Msg.Merge, w => { w.Write(2150); w.Write(2); });
        yield return C(new CatchUpFailedMessage("hp differs"), Msg.CatchUpFailed, w => w.Write("hp differs"));
        yield return C(new ResyncRequestMessage("position differs", 1300), Msg.ResyncRequest, w => { w.Write("position differs"); w.Write(1300); });
        yield return C(new DropInSaveMessage(900, "Robin\nSam", false), Msg.DropInSave, w => { w.Write(900); w.Write("Robin\nSam"); w.Write(false); });
        yield return C(new PlayersReleaseMessage(950), Msg.PlayersRelease, w => w.Write(950));
        yield return C(new StopMessage("the host ended it"), Msg.Stop, w => w.Write("the host ended it"));
        yield return C(new EndAtMessage(1800, "Robin ended co-op"), Msg.EndAt, w => { w.Write(1800); w.Write("Robin ended co-op"); });
        yield return C(new SlotLeftMessage(2, 1700), Msg.SlotLeft, w => { w.Write(2); w.Write(1700); });
        yield return C(new PauseStatusMessage(1, true), Msg.PauseStatus, w => { w.Write((byte)1); w.Write(true); });
        yield return C(new DeviceKindMessage(2, 3), Msg.DeviceKind, w => { w.Write((byte)2); w.Write((byte)3); });
        yield return C(new SoloTimingMessage(true), Msg.SoloTiming, w => w.Write(true));
        yield return C(new HostSettingsMessage(2, 4, true, 1, false, true), Msg.HostSettings,
            w => { w.Write((byte)2); w.Write(4); w.Write(true); w.Write((byte)1); w.Write(false); w.Write(true); });
        yield return C(new LogChunkMessage(7, 0, 3, piece), Msg.LogChunk, w => { w.Write(7); w.Write(0); w.Write(3); w.WriteBytes(piece); });
        foreach (var t in new[] { Msg.Bye, Msg.Booted, Msg.LogRequest, Msg.LogReceived, Msg.LeaveRequest, Msg.Removed, Msg.DropInAbort })
            yield return C(new SignalMessage(t), t, _ => { });
    }

    [Theory]
    [MemberData(nameof(Cases))]
    internal void EncodesAsTheOldCodeDid(IMessage message, byte[] old) => Assert.Equal(old, New(message));

    [Fact]
    public void EveryFieldReadsBack()
    {
        Assert.Equal(new RejectMessage("full"), RoundTrip(new RejectMessage("full"), RejectMessage.Read));
        Assert.Equal(12.5, PingMessage.Read(Reader(PingMessage.Pong(12.5), out _)));
        var welcome = new WelcomeMessage(2, true, false, true);
        Assert.Equal(welcome, RoundTrip(welcome, WelcomeMessage.Read));
        var roster = RoundTrip(new RosterMessage(new ulong[] { 1, 2, 0 }, new[] { "Robin", "Sam", null }), r => RosterMessage.Read(r, 3));
        Assert.Equal(new ulong[] { 1, 2, 0 }, roster.Ids);
        Assert.Equal(new[] { "Robin", "Sam", "" }, roster.Names);
        var file = RoundTrip(new FileMessage(4, "x.sos", new byte[] { 9, 8 }), FileMessage.Read);
        Assert.Equal((4, "x.sos"), (file.Transfer, file.Name));
        Assert.Equal(new byte[] { 9, 8 }, file.Data);
        Assert.Equal(new FilesDoneMessage(4, 3, true), RoundTrip(new FilesDoneMessage(4, 3, true), FilesDoneMessage.Read));
        var area = RoundTrip(new AreaFilesMessage(5, new List<(string, byte[])> { ("a", new byte[] { 1 }), ("b", new byte[0]) }), AreaFilesMessage.Read);
        Assert.Equal(5, area.Transfer);
        Assert.Equal(new[] { "a", "b" }, area.Files.Select(f => f.name));
        Assert.Equal(new byte[] { 1 }, area.Files[0].data);
        Assert.Equal(new ReadyMessage(4, 1.5), RoundTrip(new ReadyMessage(4, 1.5), ReadyMessage.Read));
        Assert.Equal(new[] { 1912040, 7 }, RoundTrip(new DlcOwnedMessage(new List<int> { 1912040, 7 }), DlcOwnedMessage.Read).Ids);
        Assert.Empty(RoundTrip(new DlcOwnedMessage(new List<int>()), DlcOwnedMessage.Read).Ids);
        foreach (var t in new[] { Msg.Loaded, Msg.LevelUpReady, Msg.LevelUpRelease })
        {
            var r = Reader(new BarrierStepMessage(t, 3, 260), out var type);
            Assert.Equal(new BarrierStepMessage(t, 3, 260), BarrierStepMessage.Read(type, r));
        }
        Assert.Equal(new LoadReleaseMessage(3, 269, 27.02), RoundTrip(new LoadReleaseMessage(3, 269, 27.02), LoadReleaseMessage.Read));
        Assert.Equal(new AdditiveReachedMessage("k", 5), RoundTrip(new AdditiveReachedMessage("k", 5), AdditiveReachedMessage.Read));
        Assert.Equal(new AdditiveReleaseMessage("k", 9, 2.5), RoundTrip(new AdditiveReleaseMessage("k", 9, 2.5), AdditiveReleaseMessage.Read));
        Assert.Equal(new CaughtUpMessage(2146), RoundTrip(new CaughtUpMessage(2146), CaughtUpMessage.Read));
        Assert.Equal(new MergeMessage(2150, 2), RoundTrip(new MergeMessage(2150, 2), MergeMessage.Read));
        Assert.Equal("", RoundTrip(new CatchUpFailedMessage(null), CatchUpFailedMessage.Read).Reason);
        Assert.Equal(new ResyncRequestMessage("x", 1300), RoundTrip(new ResyncRequestMessage("x", 1300), ResyncRequestMessage.Read));
        Assert.Equal(new DropInSaveMessage(900, "Robin", true), RoundTrip(new DropInSaveMessage(900, "Robin", true), DropInSaveMessage.Read));
        Assert.Equal(new PlayersReleaseMessage(950), RoundTrip(new PlayersReleaseMessage(950), PlayersReleaseMessage.Read));
        Assert.Equal(new StopMessage("why"), RoundTrip(new StopMessage("why"), StopMessage.Read));
        Assert.Equal(new EndAtMessage(1800, "why"), RoundTrip(new EndAtMessage(1800, "why"), EndAtMessage.Read));
        Assert.Equal(new SlotLeftMessage(2, 1700), RoundTrip(new SlotLeftMessage(2, 1700), SlotLeftMessage.Read));
        Assert.Equal(new PauseStatusMessage(2, true), RoundTrip(new PauseStatusMessage(2, true), PauseStatusMessage.Read));
        Assert.Equal(new DeviceKindMessage(1, 3), RoundTrip(new DeviceKindMessage(1, 3), DeviceKindMessage.Read));
        Assert.Equal(new SoloTimingMessage(true), RoundTrip(new SoloTimingMessage(true), SoloTimingMessage.Read));
        var settings = new HostSettingsMessage(2, 4, true, 1, false, true);
        Assert.Equal(settings, RoundTrip(settings, HostSettingsMessage.Read));
        var chunk = RoundTrip(new LogChunkMessage(7, 1, 3, new byte[] { 5 }), LogChunkMessage.Read);
        Assert.Equal((7, 1, 3), (chunk.Id, chunk.Index, chunk.Count));
        Assert.Equal(new byte[] { 5 }, chunk.Piece);
    }
}
