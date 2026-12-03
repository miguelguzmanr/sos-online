using System.Collections.Generic;
using System.IO;

namespace SosOnline.Net;

/// <summary>
/// A message with its fields in one place: what is sent and what is read can't drift apart. Session sends one with
/// <c>Send(peer, message, reliable)</c> and reads it with the type's <c>Read</c>. Messages whose body has its own module
/// keep it there: Input (Session.SendInputTo/ReadInput), Snapshot (StateSnapshot), InputLog (AreaLog),
/// ScheduledEvent (ScheduledEvents), and the ones that start lockstep (Hello, Start, DropIn, CatchUp, DropInReload).
/// Uses no game types (unit tests: <c>SosOnline.Tests/MessagesTests.cs</c>).
/// </summary>
internal interface IMessage
{
    Msg Type { get; }
    void Write(BinaryWriter w);
}

/// <summary>A message with no fields: Bye, Booted, LogRequest, LogReceived, LeaveRequest, Removed, DropInAbort.</summary>
internal readonly record struct SignalMessage(Msg Type) : IMessage
{
    public void Write(BinaryWriter w) { }
}

/// <summary>Host → guest: why it can't join.</summary>
internal readonly record struct RejectMessage(string Reason) : IMessage
{
    public Msg Type => Msg.Reject;
    public void Write(BinaryWriter w) => w.Write(Reason);
    public static RejectMessage Read(BinaryReader r) => new(r.ReadString());
}

/// <summary>Ping and its Pong: the sender's clock, sent back unchanged.</summary>
internal readonly record struct PingMessage(Msg Type, double Sent) : IMessage
{
    public static PingMessage Ping(double sent) => new(Msg.Ping, sent);
    public static PingMessage Pong(double sent) => new(Msg.Pong, sent);
    public void Write(BinaryWriter w) => w.Write(Sent);
    public static double Read(BinaryReader r) => r.ReadDouble();
}

/// <summary>Host → guest: its slot, whether a co-op is running that it joins, whether it waits for the host's approval, whether the host takes players back.</summary>
internal readonly record struct WelcomeMessage(int Slot, bool Joining, bool Asking, bool HostTakesBack) : IMessage
{
    public Msg Type => Msg.Welcome;
    public void Write(BinaryWriter w) { w.Write(Slot); w.Write(Joining); w.Write(Asking); w.Write(HostTakesBack); }
    public static WelcomeMessage Read(BinaryReader r) => new(r.ReadInt32(), r.ReadBoolean(), r.ReadBoolean(), r.ReadBoolean());
}

/// <summary>Host → all: each slot's peer id and name ("" for none).</summary>
internal sealed record RosterMessage(ulong[] Ids, string[] Names) : IMessage
{
    public Msg Type => Msg.Roster;

    public void Write(BinaryWriter w)
    {
        for (int s = 0; s < Ids.Length; s++) { w.Write(Ids[s]); w.Write(Names[s] ?? ""); }
    }

    public static RosterMessage Read(BinaryReader r, int slots)
    {
        var ids = new ulong[slots];
        var names = new string[slots];
        for (int s = 0; s < slots; s++) { ids[s] = r.ReadUInt64(); names[s] = r.ReadString(); }
        return new RosterMessage(ids, names);
    }
}

/// <summary>Host → guest: one save or options file of transfer <see cref="Transfer"/>.</summary>
internal sealed record FileMessage(int Transfer, string Name, byte[] Data) : IMessage
{
    public Msg Type => Msg.File;
    public void Write(BinaryWriter w) { w.Write(Transfer); w.Write(Name); w.WriteBytes(Data); }
    public static FileMessage Read(BinaryReader r) => new(r.ReadInt32(), r.ReadString(), r.ReadBytes());
}

/// <summary>Host → guest: every file of the transfer is sent; whether the guest may load them away from the title screen.</summary>
internal readonly record struct FilesDoneMessage(int Transfer, int Count, bool ReadyAnywhere) : IMessage
{
    public Msg Type => Msg.FilesDone;
    public void Write(BinaryWriter w) { w.Write(Transfer); w.Write(Count); w.Write(ReadyAnywhere); }
    public static FilesDoneMessage Read(BinaryReader r) => new(r.ReadInt32(), r.ReadInt32(), r.ReadBoolean());
}

/// <summary>Host → guests playing: the area entry save files (the host returns to the area start).</summary>
internal sealed record AreaFilesMessage(int Transfer, List<(string name, byte[] data)> Files) : IMessage
{
    public Msg Type => Msg.AreaFiles;

    public void Write(BinaryWriter w)
    {
        w.Write(Transfer);
        w.Write(Files.Count);
        foreach (var (name, data) in Files) { w.Write(name); w.WriteBytes(data); }
    }

    public static AreaFilesMessage Read(BinaryReader r)
    {
        int id = r.ReadInt32();
        var files = new List<(string, byte[])>();
        for (int n = r.ReadInt32(); n > 0; n--) files.Add((r.ReadString(), r.ReadBytes()));
        return new AreaFilesMessage(id, files);
    }
}

/// <summary>Guest → host: the transfer is loaded, and this PC's game clock.</summary>
internal readonly record struct ReadyMessage(int Transfer, double Clock) : IMessage
{
    public Msg Type => Msg.Ready;
    public void Write(BinaryWriter w) { w.Write(Transfer); w.Write(Clock); }
    public static ReadyMessage Read(BinaryReader r) => new(r.ReadInt32(), r.ReadDouble());
}

/// <summary>Guest → host: the DLC this PC owns.</summary>
internal sealed record DlcOwnedMessage(List<int> Ids) : IMessage
{
    public Msg Type => Msg.DlcOwned;
    public void Write(BinaryWriter w) => WriteIds(w, Ids);
    public static DlcOwnedMessage Read(BinaryReader r) => new(ReadIds(r));

    /// <summary>A DLC list as it goes in every message that carries one (also Hello, Start, DropIn, CatchUp, DropInReload).</summary>
    public static void WriteIds(BinaryWriter w, List<int> ids)
    {
        w.Write(ids.Count);
        foreach (int id in ids) w.Write(id);
    }

    public static List<int> ReadIds(BinaryReader r)
    {
        var ids = new List<int>();
        for (int n = r.ReadInt32(); n > 0; n--) ids.Add(r.ReadInt32());
        return ids;
    }
}

/// <summary>
/// A barrier's report or release with a numbered step: Loaded and LevelUpReady (guest → host: the frame this PC got
/// there), LevelUpRelease (host → guests: the frame every PC starts it). See <see cref="BarrierReports{TKey}"/>.
/// </summary>
internal readonly record struct BarrierStepMessage(Msg Type, int Seq, int Frame) : IMessage
{
    public void Write(BinaryWriter w) { w.Write(Seq); w.Write(Frame); }
    public static BarrierStepMessage Read(Msg type, BinaryReader r) => new(type, r.ReadInt32(), r.ReadInt32());
}

/// <summary>Host → guests: load <see cref="Seq"/> ends on <see cref="Frame"/> everywhere, with the game clock at <see cref="TimeBase"/>.</summary>
internal readonly record struct LoadReleaseMessage(int Seq, int Frame, double TimeBase) : IMessage
{
    public Msg Type => Msg.LoadRelease;
    public void Write(BinaryWriter w) { w.Write(Seq); w.Write(Frame); w.Write(TimeBase); }
    public static LoadReleaseMessage Read(BinaryReader r) => new(r.ReadInt32(), r.ReadInt32(), r.ReadDouble());
}

/// <summary>Guest → host: this PC got to the held step <see cref="Key"/> of a level loaded during play.</summary>
internal readonly record struct AdditiveReachedMessage(string Key, int Frame) : IMessage
{
    public Msg Type => Msg.AdditiveReached;
    public void Write(BinaryWriter w) { w.Write(Key); w.Write(Frame); }
    public static AdditiveReachedMessage Read(BinaryReader r) => new(r.ReadString(), r.ReadInt32());
}

/// <summary>Host → guests: step <see cref="Key"/> runs on <see cref="Frame"/> everywhere, game time from <see cref="TimeBase"/>.</summary>
internal readonly record struct AdditiveReleaseMessage(string Key, int Frame, double TimeBase) : IMessage
{
    public Msg Type => Msg.AdditiveRelease;
    public void Write(BinaryWriter w) { w.Write(Key); w.Write(Frame); w.Write(TimeBase); }
    public static AdditiveReleaseMessage Read(BinaryReader r) => new(r.ReadString(), r.ReadInt32(), r.ReadDouble());
}

/// <summary>Joiner → host: replayed up to <see cref="Frame"/>, the live session.</summary>
internal readonly record struct CaughtUpMessage(int Frame) : IMessage
{
    public Msg Type => Msg.CaughtUp;
    public void Write(BinaryWriter w) => w.Write(Frame);
    public static CaughtUpMessage Read(BinaryReader r) => new(r.ReadInt32());
}

/// <summary>Host → all: slot <see cref="Slot"/> joins on <see cref="Frame"/>.</summary>
internal readonly record struct MergeMessage(int Frame, int Slot) : IMessage
{
    public Msg Type => Msg.Merge;
    public void Write(BinaryWriter w) { w.Write(Frame); w.Write(Slot); }
    public static MergeMessage Read(BinaryReader r) => new(r.ReadInt32(), r.ReadInt32());
}

/// <summary>Joiner → host: its replay diverged (why); it joins by a reload instead.</summary>
internal readonly record struct CatchUpFailedMessage(string Reason) : IMessage
{
    public Msg Type => Msg.CatchUpFailed;
    public void Write(BinaryWriter w) => w.Write(Reason ?? "");
    public static CatchUpFailedMessage Read(BinaryReader r) => new(r.ReadString());
}

/// <summary>Guest → host: this PC went out of sync on <see cref="Frame"/> (why); it leaves and rejoins.</summary>
internal readonly record struct ResyncRequestMessage(string Reason, int Frame) : IMessage
{
    public Msg Type => Msg.ResyncRequest;
    public void Write(BinaryWriter w) { w.Write(Reason ?? ""); w.Write(Frame); }
    public static ResyncRequestMessage Read(BinaryReader r) => new(r.ReadString(), r.ReadInt32());
}

/// <summary>Host → guests in the session: the drop-in's save is on <see cref="Frame"/>; who joins; whether at an area entry.</summary>
internal readonly record struct DropInSaveMessage(int Frame, string Names, bool AtEntry) : IMessage
{
    public Msg Type => Msg.DropInSave;
    public void Write(BinaryWriter w) { w.Write(Frame); w.Write(Names); w.Write(AtEntry); }
    public static DropInSaveMessage Read(BinaryReader r) => new(r.ReadInt32(), r.ReadString(), r.ReadBoolean());
}

/// <summary>Host → guests playing: players move again after <see cref="Frame"/> (a drop-in stopped before its reload).</summary>
internal readonly record struct PlayersReleaseMessage(int Frame) : IMessage
{
    public Msg Type => Msg.PlayersRelease;
    public void Write(BinaryWriter w) => w.Write(Frame);
    public static PlayersReleaseMessage Read(BinaryReader r) => new(r.ReadInt32());
}

/// <summary>Host → all: lockstep ends now (why).</summary>
internal readonly record struct StopMessage(string Reason) : IMessage
{
    public Msg Type => Msg.Stop;
    public void Write(BinaryWriter w) => w.Write(Reason);
    public static StopMessage Read(BinaryReader r) => new(r.ReadString());
}

/// <summary>Host → all: lockstep ends on <see cref="Frame"/> (why).</summary>
internal readonly record struct EndAtMessage(int Frame, string Reason) : IMessage
{
    public Msg Type => Msg.EndAt;
    public void Write(BinaryWriter w) { w.Write(Frame); w.Write(Reason); }
    public static EndAtMessage Read(BinaryReader r) => new(r.ReadInt32(), r.ReadString());
}

/// <summary>Host → guests: slot <see cref="Slot"/> has no input from <see cref="Frame"/> on.</summary>
internal readonly record struct SlotLeftMessage(int Slot, int Frame) : IMessage
{
    public Msg Type => Msg.SlotLeft;
    public void Write(BinaryWriter w) { w.Write(Slot); w.Write(Frame); }
    public static SlotLeftMessage Read(BinaryReader r) => new(r.ReadInt32(), r.ReadInt32());
}

/// <summary>Any → host, host → all: slot <see cref="Slot"/>'s own pause screen is open (display only).</summary>
internal readonly record struct PauseStatusMessage(int Slot, bool Paused) : IMessage
{
    public Msg Type => Msg.PauseStatus;
    public void Write(BinaryWriter w) { w.Write((byte)Slot); w.Write(Paused); }
    public static PauseStatusMessage Read(BinaryReader r) => new(r.ReadByte(), r.ReadBoolean());
}

/// <summary>Any → host, host → all: the kind of device slot <see cref="Slot"/> plays with (display only).</summary>
internal readonly record struct DeviceKindMessage(int Slot, byte Kind) : IMessage
{
    public Msg Type => Msg.DeviceKind;
    public void Write(BinaryWriter w) { w.Write((byte)Slot); w.Write(Kind); }
    public static DeviceKindMessage Read(BinaryReader r) => new(r.ReadByte(), r.ReadByte());
}

/// <summary>Guest → host: this player's Solo Timing.</summary>
internal readonly record struct SoloTimingMessage(bool On) : IMessage
{
    public Msg Type => Msg.SoloTiming;
    public void Write(BinaryWriter w) => w.Write(On);
    public static SoloTimingMessage Read(BinaryReader r) => new(r.ReadBoolean());
}

/// <summary>Host → all: the host's settings, for a guest's Options screen (display only).</summary>
internal readonly record struct HostSettingsMessage(byte Rejoin, int Delay, bool OwnTurns, byte TeamTiming, bool TeamBonus, bool OpenOnStart) : IMessage
{
    public Msg Type => Msg.HostSettings;

    public void Write(BinaryWriter w)
    {
        w.Write(Rejoin); w.Write(Delay); w.Write(OwnTurns); w.Write(TeamTiming); w.Write(TeamBonus); w.Write(OpenOnStart);
    }

    public static HostSettingsMessage Read(BinaryReader r) =>
        new(r.ReadByte(), r.ReadInt32(), r.ReadBoolean(), r.ReadByte(), r.ReadBoolean(), r.ReadBoolean());
}

/// <summary>Guest → host: piece <see cref="Index"/> of <see cref="Count"/> of a zip of this PC's logs.</summary>
internal sealed record LogChunkMessage(int Id, int Index, int Count, byte[] Piece) : IMessage
{
    public Msg Type => Msg.LogChunk;
    public void Write(BinaryWriter w) { w.Write(Id); w.Write(Index); w.Write(Count); w.WriteBytes(Piece); }
    public static LogChunkMessage Read(BinaryReader r) => new(r.ReadInt32(), r.ReadInt32(), r.ReadInt32(), r.ReadBytes());
}
