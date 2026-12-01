using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using SosOnline.Game;
using SosOnline.Lockstep;
using SosOnline.Steam;
using SosOnline.UI;
using SosOnline.Update;
using UnityEngine;

namespace SosOnline.Net;

internal enum Role { None, Host, Guest }

internal enum Phase
{
    Idle,
    CreatingLobby,
    JoiningLobby,
    Connecting,
    Lobby,
    AwaitingReady,
    Running,
}

/// <summary>Everything about one online co-op session: who is in it, the handshake, and the lockstep run.</summary>
internal sealed partial class Session
{
    public static readonly Session Instance = new();

    private sealed class Peer
    {
        public ulong Id;
        public int Slot = -1;
        public string Name = "";
        /// <summary>Median of the last <see cref="RttKeep"/> round trips: one slow reply (e.g. right after connecting) doesn't move it.</summary>
        public float RttMs;
        public readonly List<float> RttSamples = new();
        public double LastHeard;
        /// <summary>When the host accepted this peer: round trips for pings sent before don't count.</summary>
        public double JoinedAt;
        public bool Ready;
        /// <summary>Joined while a session was running: drops in at the next area entry.</summary>
        public bool Pending;
        /// <summary>Its game has finished starting: a drop-in save can be loaded there right away.</summary>
        public bool Booted;
        /// <summary>Host: may drop in. With <see cref="Settings.RejoinModes.Ask"/> a new joiner waits until the host lets them in.</summary>
        public bool Approved = true;
        /// <summary>Last lockstep frame we received this guest's input for.</summary>
        public int LastInputFrame = -1;
        /// <summary>Leaving at this frame (deterministic leave); removed once the session is past it.</summary>
        public int LeavingAt = -1;
        /// <summary>How far this guest's game clock was ahead of ours when it reported ready (seconds).</summary>
        public double ClockLead;
        /// <summary>Id of the last save transfer sent to this guest (each joiner can have its own in flight).</summary>
        public int TransferId = -1;
        /// <summary>Stage 3 progress for a pending joiner.</summary>
        public CatchUpStep CatchUp;
        /// <summary>Area entry frame the joiner's catch-up files are from.</summary>
        public int CatchUpL = -1;
        public double CatchUpSince;
        /// <summary>Catch-up isn't possible for this joiner (it failed, or was cancelled): reload in place instead.</summary>
        public bool ForceStage2;
        /// <summary>Its game diverged: it leaves on <see cref="LeavingAt"/> and drops in again with a reload in place.</summary>
        public bool Resyncing;
        /// <summary>When this guest's recent re-syncs were requested (host clock), for <see cref="ResyncLimit"/>.</summary>
        public readonly List<double> ResyncTimes = new();
        /// <summary>Lockstep frame the guest reported its latest divergence on.</summary>
        public int DivergedAt = -1;
        /// <summary>Host clock: don't drop this guest in again before then (it kept going out of sync).</summary>
        public double HoldUntil;
        /// <summary>Host: this guest's character was checked against the one it played before (since it last began playing).</summary>
        public bool CharacterChecked;
        /// <summary>The DLC this guest owns (Steam app ids, from its hello).</summary>
        public List<int> Dlc = new();
    }

    private enum CatchUpStep { None, Files, Running }

    /// <summary>Stage 3 (catch-up by replay) is tried before a reload in place. --sosonline-nocatchup turns it off.</summary>
    public bool CatchUpEnabled = true;

    // Host: the current area's entry save and input log.
    private readonly AreaLog _area = new();
    // Every PC: the frame of a load release whose area entry autosave is still to be taken (end of that frame).
    private int _entryFrame = -1;

    /// <summary>Joiner catching up (Stage 3).</summary>
    private sealed class CatchUpState
    {
        public int L, Seq, Total;
        public PartySpawn Party;
        public List<int> Playing;
        public EncounterPlayers Encounter;
        public bool Held, Live, Ff;
        /// <summary>The physics phase was lined up on the last held frame before L.</summary>
        public bool Aligned;
        public int LiveChecks;
        public double Since;
        // Replay speed (frames per second), measured every half second.
        public double Rate, RateSince;
        public int RateFrom = -1;
    }
    private CatchUpState _catchUp;

    /// <summary>Catching up with the cameras off (the catch-up screen draws through its own camera).</summary>
    public bool CatchUpFastForwarding => _catchUp != null && _catchUp.Ff;

    /// <summary>This PC is catching up with the session (Stage 3) and isn't in it yet.</summary>
    public bool CatchingUp => _catchUp != null && Phase == Phase.Running;
    /// <summary>Host: a joiner is replaying its catch-up now (its CatchUp went out; not merged yet).</summary>
    public bool JoinerReplaying => _peers.Values.Any(p => p.CatchUp == CatchUpStep.Running);

    /// <summary>
    /// Joiner, for the catch-up screen: what it is doing, progress 0..1, frames replayed and left, replay speed
    /// (frames per second, 0 until measured) and the estimated seconds left (-1: unknown).
    /// </summary>
    public (string step, float progress, int done, int left, double rate, double eta) CatchUpProgress
    {
        get
        {
            var c = _catchUp;
            if (c == null) return ("", 0, 0, 0, 0, -1);
            if (!c.Held) return ("Loading the area", 0, 0, Math.Max(0, Engine.NewestKnownFrame - c.L), 0, -1);
            int done = Math.Max(0, Engine.AppliedFrame - c.L);
            int left = Math.Max(0, Engine.NewestKnownFrame - Engine.AppliedFrame);
            if (c.Live) return ("Joining the party", 1, done, 0, c.Rate, 0);
            // The session keeps moving at 60 frames a second while this PC replays.
            double eta = c.Rate > 70 ? left / (c.Rate - 60) : -1;
            return ("Joining", done / (float)Math.Max(1, done + left), done, left, c.Rate, eta);
        }
    }

    public ITransport Transport { get; private set; }
    public bool UsingUdp { get; private set; }
    public Role Role { get; private set; }
    public Phase Phase { get; private set; }
    public string Status { get; private set; } = "";
    public string LastError { get; private set; } = "";

    public ulong LobbyId { get; private set; }
    public ulong HostId { get; private set; }
    public int LocalSlot { get; private set; }
    public readonly string[] SlotName = new string[InputOverride.SlotCount];
    /// <summary>Slots whose player has their local pause screen open (display only: the banner's "P2 is paused").</summary>
    public readonly bool[] SlotPaused = new bool[InputOverride.SlotCount];
    /// <summary>Each slot's device as its PC reports it (display only: the Assign Players icons); 255 until then.</summary>
    public readonly byte[] SlotDevice = Enumerable.Repeat((byte)255, InputOverride.SlotCount).ToArray();
    public readonly ulong[] SlotPeer = new ulong[InputOverride.SlotCount];

    public readonly LockstepEngine Engine = new();
    public readonly StateSync Sync = new();

    /// <summary>Optional fixed input delay (frames). 0 = derive from ping.</summary>
    public int ConfiguredDelay;

    private readonly Dictionary<ulong, Peer> _peers = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private double Now => _clock.Elapsed.TotalSeconds;

    private ulong _pendingCall;
    private double _nextHello, _nextPing, _nextLobbyPoll;
    private int _transferId;
    private int _expectedFiles, _receivedFiles;
    private bool _awaitingMirrorReload;
    private int _startSlot;
    private bool _startAuto;
    private int _desyncNotifiedFrame = -1;
    private int _lastDelayChangeFrame = -1;

    public IEnumerable<(int slot, string name, float rtt, bool ready)> Peers =>
        _peers.Values.Select(p => (p.Slot, p.Name, p.RttMs, p.Ready));

    public IEnumerable<string> PendingNames => _peers.Values.Where(p => p.Pending).Select(p => p.Name);
    /// <summary>Host: joiners waiting for the host to let them in (<see cref="Settings.RejoinModes.Ask"/>).</summary>
    public IEnumerable<(ulong id, int slot, string name)> AwaitingApproval =>
        _peers.Values.Where(p => p.Pending && !p.Approved).OrderBy(p => p.Slot).Select(p => (p.Id, p.Slot, p.Name));
    public bool HasPending => _peers.Values.Any(p => p.Pending);

    /// <summary>Host: a pending joiner that drops in by catching up (Stage 3) rather than by a reload.</summary>
    private bool WantsCatchUp(Peer p) => CatchUpEnabled && !p.ForceStage2 && !NarrowsDlc(p) && (p.CatchUp != CatchUpStep.None || _area.Valid);

    /// <summary>The joiner lacks a DLC the session uses: everyone reloads without it (a replay can't switch it off).</summary>
    private static bool NarrowsDlc(Peer p) => DlcGate.Session != null && DlcGate.Session.Any(id => !p.Dlc.Contains(id));

    /// <summary>Host: the session's DLC once <paramref name="joiners"/> are in (it only ever narrows).</summary>
    private static List<int> SessionDlcWith(IEnumerable<Peer> joiners)
    {
        IEnumerable<int> set = DlcGate.Session ?? (IEnumerable<int>)DlcGate.Owned();
        foreach (var p in joiners) { var own = p.Dlc; set = set.Where(own.Contains).ToList(); }
        return set.OrderBy(i => i).ToList();
    }

    private static void WriteDlc(BinaryWriter w, List<int> ids)
    {
        w.Write(ids.Count);
        foreach (int id in ids) w.Write(id);
    }

    /// <summary>
    /// The session's rules after its DLC set, in every message that starts lockstep on a PC (Start, DropIn,
    /// DropInReload, CatchUp). The host's own settings while it isn't running yet, else the session's.
    /// </summary>
    private void WriteRules(BinaryWriter w)
    {
        w.Write(Engine.Running ? BattleTurns.OwnTurns : Settings.OwnTurns);
        w.Write((byte)(Engine.Running ? TeamTiming.Mode : Settings.TeamTiming));
        w.Write(Engine.Running ? TeamTiming.Bonus : Settings.TeamBonus);
    }

    private static void ReadRules(BinaryReader r)
    {
        BattleTurns.SetRule(r.ReadBoolean());
        TeamTiming.SetRule((TeamTiming.Modes)r.ReadByte());
        TeamTiming.SetBonus(r.ReadBoolean());
    }

    /// <summary>The host's settings as a guest's Options screen shows them (display only; nothing plays by them).</summary>
    public sealed class HostSettingsView
    {
        public Settings.RejoinModes Rejoin;
        public int Delay;
        public bool OwnTurns, TeamBonus, OpenOnStart;
        public TeamTiming.Modes TeamTiming;
    }

    /// <summary>Guest: the host's settings as it last sent them (<see cref="Msg.HostSettings"/>); null until then.</summary>
    public HostSettingsView HostView { get; private set; }

    private (byte, int, bool, byte, bool, bool)? _hostSettingsSent;

    /// <summary>Host: sends its settings to every guest when they change, and to a new guest (display only).</summary>
    private void SendHostSettings()
    {
        if (!IsHost || !_peers.Any()) return;
        var now = ((byte)Settings.Rejoin, ConfiguredDelay, Engine.Running ? BattleTurns.OwnTurns : Settings.OwnTurns,
            (byte)Settings.TeamTiming, Settings.TeamBonus, Settings.OpenOnStart);
        if (_hostSettingsSent == now) return;
        _hostSettingsSent = now;
        foreach (var peer in _peers.Values)
        {
            var (w, ms) = Protocol.Begin(Msg.HostSettings);
            w.Write(now.Item1);
            w.Write(now.Item2);
            w.Write(now.Item3);
            w.Write(now.Item4);
            w.Write(now.Item5);
            w.Write(now.Item6);
            Send(peer.Id, ms, true);
        }
    }

    /// <summary>
    /// Host: Team Timing changes. During co-op every PC switches on one scheduled frame (battles use it from the next
    /// one on), and the area log keeps it so a catch-up replay switches on the same frame.
    /// </summary>
    public void SetTeamTiming(TeamTiming.Modes mode)
    {
        Settings.TeamTiming = mode;
        if (!IsHost || !Engine.Running || Phase != Phase.Running) return;
        int frame = FirstSafeFrame;
        Plugin.Log.LogInfo($"[teamtiming] f{Engine.AppliedFrame} host sets {mode} at f{frame}");
        // Joiners replaying a catch-up too: theirs went out before this change reached the area log.
        foreach (var peer in _peers.Values.Where(p => !p.Pending || p.CatchUp == CatchUpStep.Running))
        {
            var (w, ms) = Protocol.Begin(Msg.TeamTiming);
            w.Write(frame);
            w.Write((byte)mode);
            Send(peer.Id, ms, true);
        }
        _area.LogTiming(frame, mode);
        Engine.Schedule(frame, () => TeamTiming.Apply(mode, frame));
    }

    /// <summary>
    /// Host: Team Bonus changes. During co-op every PC switches on one scheduled frame (battles use it from the next
    /// one on), and the area log keeps it so a catch-up replay switches on the same frame.
    /// </summary>
    public void SetTeamBonus(bool on)
    {
        Settings.TeamBonus = on;
        if (!IsHost || !Engine.Running || Phase != Phase.Running) return;
        int frame = FirstSafeFrame;
        Plugin.Log.LogInfo($"[teamtiming] f{Engine.AppliedFrame} host sets bonus {on} at f{frame}");
        foreach (var peer in _peers.Values.Where(p => !p.Pending || p.CatchUp == CatchUpStep.Running))
        {
            var (w, ms) = Protocol.Begin(Msg.TeamBonus);
            w.Write(frame);
            w.Write(on);
            Send(peer.Id, ms, true);
        }
        _area.LogBonus(frame, on);
        Engine.Schedule(frame, () => TeamTiming.ApplyBonus(on, frame));
    }

    /// <summary>
    /// Host: Input Delay changes. Before co-op starts this sets the starting delay; during co-op every PC switches on
    /// one scheduled frame (and the area log keeps it so a catch-up replay switches on the same frame).
    /// </summary>
    public void SetInputDelay(int configuredDelay)
    {
        ConfiguredDelay = configuredDelay;
        if (!IsHost || !Engine.Running || Phase != Phase.Running) return;
        int target = configuredDelay > 0 ? Math.Clamp(configuredDelay, 1, 15) : AutoDelay();
        int scheduledCurrent = Engine.DelayScheduledAt(int.MaxValue);
        if (target == scheduledCurrent) return;
        int frame = Math.Max(Engine.AppliedFrame + Engine.MaxPendingDelay + 3, _lastDelayChangeFrame + 1);
        _lastDelayChangeFrame = frame;
        Plugin.Log.LogInfo($"[session] f{Engine.AppliedFrame} host sets input delay {target} (configured={configuredDelay}) at f{frame}");
        foreach (var peer in _peers.Values.Where(p => !p.Pending || p.CatchUp == CatchUpStep.Running))
        {
            var (w, ms) = Protocol.Begin(Msg.InputDelay);
            w.Write(frame);
            w.Write((byte)target);
            Send(peer.Id, ms, true);
        }
        _area.LogDelay(frame, target);
        Engine.ScheduleDelay(frame, target);
    }

    private string _sentDlc = "";
    private double _nextDlcCheck;

    private static List<int> ReadDlc(BinaryReader r)
    {
        var ids = new List<int>();
        for (int n = r.ReadInt32(); n > 0; n--) ids.Add(r.ReadInt32());
        return ids;
    }

    private bool HasStage2Pending => _peers.Values.Any(Stage2Ready);
    private bool Stage2Ready(Peer p) => p.Pending && p.Approved && p.Booted && !WantsCatchUp(p) && Now >= p.HoldUntil;

    /// <summary>
    /// Re-syncs allowed in <see cref="ResyncWindow"/> seconds before the next drop-in waits <see cref="ResyncHold"/>
    /// seconds. Without it, a difference that each reload brings back made the guest join and leave every few seconds
    /// (2026-11-15).
    /// </summary>
    private const int ResyncLimit = 3;
    private const double ResyncWindow = 120, ResyncHold = 60;

    /// <summary>Guest only: we were admitted mid-session and wait to drop in.</summary>
    public bool WaitingForResync { get; private set; }
    /// <summary>Guest: the host hasn't let this PC in yet (its join mode is Ask).</summary>
    private bool _askedToJoin;

    /// <summary>
    /// Guest: this PC left the run to re-sync and waits to drop in again. Its own copy of the game is out of step (in a
    /// battle, nobody can even act: the turn belongs to a player whose controller isn't here), so a screen covers it
    /// until the drop-in, with Esc to leave the session instead. A guest once had to force-quit here (2026-11-15).
    /// </summary>
    public bool ResyncWaiting { get; private set; }

    /// <summary>
    /// Guest: this catch-up is a re-sync (it left the run out of sync and rejoins by replaying the area log). If the
    /// replay fails it goes back to <see cref="ResyncWaiting"/>, and drops in by a reload once the game allows saving.
    /// </summary>
    public bool Rejoining { get; private set; }

    /// <summary>Guest: a re-sync by replay failed (<paramref name="why"/>); wait for a reload in place instead, as before.</summary>
    private void RejoinFallBack(string why)
    {
        Plugin.Log.LogWarning($"[resync] rejoining by replay failed ({why}); waiting to rejoin with a reload");
        Rejoining = false;
        _resyncing = true; // keeps this PC's game as it is for the reload (no return to solo)
        StopLockstep(why);
        GameBridge.ClearMenusAndPause();
        WaitingForResync = true;
        ResyncWaiting = true;
        Status = "Waiting for the host's save to rejoin…";
    }

    // Drop-in (host): autosave on an agreed frame, send that save to the joiners, then everyone, joiners included,
    // reloads it in place on another agreed frame, where the party stood.
    private enum DropInStep { None, Saving, Sending }
    private DropInStep _dropIn;
    private readonly List<ulong> _joiners = new();
    private int _dropInSaveFrame;
    private int _dropInSlot = -1;
    private string _dropInLevel;
    private int _saveableFrames;
    /// <summary>Host: last lockstep frame a battle was running (this run).</summary>
    private int _lastBattleFrame = int.MinValue / 2;
    /// <summary>
    /// Frames out of battle (and level-up) before a drop-in autosave. Some battles come in rounds with short gaps where
    /// the game allows saving (the Mooncradle training: about 2 s), and the level-up starts about 5 s after the battle
    /// ends; a drop-in saved in between would only be postponed (2026-11-15).
    /// </summary>
    private const int BattleSettleFrames = 360;

    // Every PC: the party positions to restore once the in-place reload's level load is released.
    private PartySpawn _reloadSpawn;
    // Guest: the drop-in files may be applied anywhere, not only on the title screen.
    private bool _readyAnywhere;

    // Joining the game itself (the co-op Join button) after the session starts.
    private bool _autoJoin;
    private int _autoJoinFrom;
    private int _nextJoinTry;
    private int _joinTries;

    public bool InSession => Role != Role.None;
    public bool IsHost => Role == Role.Host;

    // ------------------------------------------------------------------ setup

    public void UseUdp(ushort port)
    {
        Transport?.Dispose();
        Transport = new UdpTransport(port);
        UsingUdp = true;
    }

    private bool EnsureSteam()
    {
        if (UsingUdp) return true;
        if (!SteamApi.TryInit()) { SetError("Steam is not available: " + SteamApi.InitError); return false; }
        Transport ??= new SteamTransport();
        return true;
    }

    private string LocalName =>
        // --sosonline-name: a test name, with escapes (backslash-n, backslash-u3042) for characters a command line can't carry.
        TestHarness.TryArg("name", out var testName) ? PlayerNames.Clean(System.Text.RegularExpressions.Regex.Unescape(testName), "Player 1")
        : UsingUdp ? $"Player@{Transport.LocalId}" : PlayerNames.Clean(SteamApi.LocalName, "Player 1");

    // ------------------------------------------------------------------ host

    public void Host()
    {
        if (InSession || !EnsureSteam()) return;
        Reset();
        LastError = "";
        Role = Role.Host;
        LocalSlot = 0;
        SlotPeer[0] = Transport.LocalId;
        SlotName[0] = LocalName;
        if (UsingUdp)
        {
            Phase = Phase.Lobby;
            Status = $"Hosting on UDP port {Transport.LocalId}";
        }
        else
        {
            _pendingCall = SteamApi.CreateLobbyAsync(InputOverride.SlotCount);
            Phase = Phase.CreatingLobby;
            Status = "Creating lobby…";
        }
        Plugin.Log.LogInfo("[session] hosting");
    }

    public void InviteFriends()
    {
        if (LobbyId != 0) SteamApi.OpenInviteDialog(LobbyId);
    }

    /// <summary>Host: mirror saves to everyone, then start lockstep from the given save.</summary>
    public void StartFromSave(int slotIndex, bool autoSave)
    {
        if (!IsHost || Phase != Phase.Lobby) return;
        if (!GameBridge.AtTitleScreen) { SetError("Go to the title screen first"); return; }
        if (!ActionTable.Ready) { SetError("The game isn't ready yet"); return; }
        int totw = DlcGate.WatchmakerAppId();
        if (DlcGate.SaveNeedsWatchmaker(Path.Combine(SaveMirror.OwnDir, SaveMirror.SlotFile(slotIndex, autoSave)))
            && _peers.Values.Any(p => totw == 0 || !p.Dlc.Contains(totw)))
        {
            SetError("This save needs DLC a friend doesn't have");
            return;
        }
        _startSlot = slotIndex;
        _startAuto = autoSave;
        int fileCount = SendSaveFiles(_peers.Values, false);
        Phase = Phase.AwaitingReady;
        Status = $"Sending save…";
        Plugin.Log.LogInfo($"[session] start requested from slot {slotIndex} auto={autoSave}, {fileCount} files to {_peers.Count} guest(s)");
        TryBeginLockstep();
    }

    /// <summary>
    /// Mirrors the host's save folder to <paramref name="peers"/>. <paramref name="inPlace"/>: they apply it wherever
    /// they are (drop-in) instead of waiting for the title screen.
    /// </summary>
    private int SendSaveFiles(IEnumerable<Peer> peers, bool inPlace, List<(string name, byte[] data)> replace = null)
    {
        _transferId++;
        // The whole save folder, every slot: the game's save screens must look the same on every PC. With only the
        // session's slot, saving into a slot the guest's copy didn't have asked "overwrite?" on the host only, and one
        // PC was left in the save menu (2026-11-15).
        var files = SaveMirror.PackHostFiles();
        if (replace != null)
            foreach (var (name, data) in replace)
            {
                files.RemoveAll(f => f.name == name);
                files.Add((name, data));
            }
        foreach (var peer in peers)
        {
            peer.Ready = false;
            peer.TransferId = _transferId;
            foreach (var (name, data) in files)
            {
                var (w, ms) = Protocol.Begin(Msg.File);
                w.Write(_transferId);
                w.Write(name);
                w.WriteBytes(data);
                Send(peer.Id, ms, true);
            }
            var (w2, ms2) = Protocol.Begin(Msg.FilesDone);
            w2.Write(_transferId);
            w2.Write(files.Count);
            w2.Write(inPlace);
            Send(peer.Id, ms2, true);
        }
        return files.Count;
    }

    private void TryBeginLockstep()
    {
        if (Phase != Phase.AwaitingReady) return;
        if (_peers.Values.Any(p => !p.Ready))
        {
            // Who the start waits for (still loading the save, or not on the title screen): "Sending save…" alone
            // never said, and a friend left in their own game held it up forever without a word.
            Status = $"Waiting for {string.Join(", ", _peers.Values.Where(p => !p.Ready).Select(p => p.Name))}…";
            return;
        }

        int seed = TestHarness.TryArg("seed", out var fixedSeed) ? int.Parse(fixedSeed) : new System.Random().Next();
        int delay = ConfiguredDelay > 0 ? ConfiguredDelay : AutoDelay();
        double timeBase = NextClockBase(_peers.Values);
        var occupied = new bool[InputOverride.SlotCount];
        for (int s = 0; s < occupied.Length; s++) occupied[s] = SlotPeer[s] != 0;
        var dlc = SessionDlcWith(_peers.Values);

        foreach (var peer in _peers.Values)
        {
            var (w, ms) = Protocol.Begin(Msg.Start);
            w.Write(seed);
            w.Write(delay);
            w.Write(_startSlot);
            w.Write(_startAuto);
            foreach (bool o in occupied) w.Write(o);
            w.Write(timeBase);
            WriteDlc(w, dlc);
            WriteRules(w);
            Send(peer.Id, ms, true);
        }
        int saveSlot = _startSlot;
        bool auto = _startAuto;
        DlcGate.Apply(dlc, 0);
        BeginLockstep(seed, delay, occupied, 0, null, timeBase, () => GameBridge.EnterGameFromSlot(saveSlot, auto));
    }

    /// <summary>
    /// Host: a session clock base that moves no PC's game time backwards (<paramref name="peers"/> reported their
    /// clocks when they got ready).
    /// </summary>
    private static double NextClockBase(IEnumerable<Peer> peers)
    {
        double lead = 0;
        foreach (var p in peers) lead = Math.Max(lead, p.ClockLead);
        return GameClock.NextBase(GameClock.Now + lead);
    }

    private const int MinAutoDelay = 2;

    private int AutoDelay()
    {
        // One-way latency plus jitter headroom, in 60 Hz frames. Lowered from 4 to 2 (~33 ms floor) after GameClock,
        // physics phase alignment, and load/level-up/additive barriers eliminated the earlier low-delay desyncs.
        float rtt = _peers.Count == 0 ? 0 : _peers.Values.Max(p => p.RttMs);
        int frames = (int)Math.Ceiling((rtt * 0.5f + 15f) / (1000f / 60f));
        return Math.Clamp(frames, MinAutoDelay, 15);
    }

    public void EndSession()
    {
        if (!IsHost || Phase != Phase.Running) return;
        foreach (var peer in _peers.Values)
        {
            var (w, ms) = Protocol.Begin(Msg.Stop);
            w.Write("the host ended it");
            Send(peer.Id, ms, true);
        }
        StopLockstep("the host ended it");
        CloseAfterEnd();
    }

    /// <summary>
    /// Ends lockstep on this peer at the current frame. Called from a menu choice that every peer executes on the
    /// same frame (synced input), so no message is needed and everyone continues from an identical state.
    /// </summary>
    public void EndSessionDeterministic(string reason)
    {
        if (Phase != Phase.Running) return;
        StopLockstep(reason);
        _endedAt = Now;
        if (reason == AtTitleReason)
        {
            // Back on the title screen: everyone stays connected, and the host's next Load Game starts co-op again.
            if (IsHost) { Status = "Hosting. Friends can join from the Online menu."; Toast.Show("Co-op ended. You're still hosting."); }
            else GuestWaitsAtTitle();
            return;
        }
        if (IsHost) CloseAfterEnd();
        else Toast.Show("Co-op ended. You may continue playing.");
    }

    /// <summary>The reason the host sends when its game went back to the title screen during co-op.</summary>
    private const string AtTitleReason = "the host went to the title screen";

    /// <summary>This run left the title screen (a run started from it shows it for a few seconds more).</summary>
    private bool _leftTitle, _endingAtTitle;

    /// <summary>
    /// Host, every frame of a run: the game went back to the title screen (Pause for Everyone > Return to title, on
    /// every PC at once). Before, co-op kept running there and the Online page offered no way to end it. Now co-op
    /// ends for everyone as with End Co-op, on a frame the host picks, but the lobby stays open and friends stay
    /// connected: the host's next Load Game starts co-op with them again.
    /// </summary>
    private void EndIfBackAtTitle()
    {
        if (!IsHost || Phase != Phase.Running || _endingAtTitle) return;
        if (!GameBridge.AtTitleScreen) { _leftTitle = true; return; }
        // The title level's load ends first (every PC releases it on one frame).
        if (!_leftTitle || _heldSeq >= 0) return;
        _endingAtTitle = true;
        Plugin.Log.LogInfo("[session] back on the title screen during co-op: ending it, still hosting");
        EndSessionScheduled(AtTitleReason);
    }

    /// <param name="joining">Still joining, so never in this co-op: its end isn't news, the title screen is.</param>
    private void GuestWaitsAtTitle(bool joining = false)
    {
        WaitingForResync = ResyncWaiting = false;
        Status = $"Connected as P{LocalSlot + 1}. Waiting for the host to start…";
        string host = string.IsNullOrEmpty(SlotName[0]) ? "the host" : SlotName[0];
        Toast.Show(joining ? $"{(host == "the host" ? "The host" : host)} went to the title screen. Waiting for them to start…"
            : $"Co-op ended. Waiting for {host} to start…");
    }

    /// <summary>Seconds the host waits after ending before it disconnects: guests reach the end frame first.</summary>
    private const double CloseDelay = 1.5;

    /// <summary>Host: the session was ended for everyone; disconnect once guests had time to stop on the same frame.</summary>
    private double _closeAt = -1;

    /// <summary>Guest: our slot reached its leave frame; disconnect once our last inputs have reached the host.</summary>
    private double _leaveAt = -1;

    /// <summary>When this PC last stopped lockstep because the host ended the session (guests: the host's Bye is expected).</summary>
    private double _endedAt = -1000;

    /// <summary>
    /// Host: "End session" means the session is over, not back to solo with the lobby open. Before, everyone stayed
    /// connected, so the host's game saw a connected friend (a guest still dropping in, or any guest) and started a
    /// new session from its gameplay right away. The lobby closes; Open on Start only opens one when the game starts.
    /// </summary>
    private void CloseAfterEnd()
    {
        if (!IsHost) return;
        _closeAt = Now + CloseDelay;
        Status = "Co-op ended.";
        Toast.Show("Co-op ended. You may continue playing.");
        Plugin.Log.LogInfo($"[session] ended by the host: closing the lobby in {CloseDelay:F1} s");
    }

    // ------------------------------------------------------------------ guest

    public void JoinFriend(ulong friendId)
    {
        if (!EnsureSteam()) return;
        ulong lobby = SteamApi.FriendLobby(friendId);
        string friend = PlayerNames.Clean(SteamApi.FriendName(friendId), "Your friend");
        if (lobby == 0) { SetError($"{friend} isn't hosting right now"); return; }
        JoinLobby(lobby, friend);
    }

    /// <summary>Join a lobby by id (friend list, Steam invite, or +connect_lobby).</summary>
    public void JoinLobby(ulong lobby, string label = null)
    {
        if (!EnsureSteam() || lobby == 0) return;
        if (InSession)
        {
            if (LobbyId == lobby) return;
            if (Phase == Phase.Running) { Toast.Show("Leave co-op before joining another game"); return; }
            Leave();
        }
        Reset();
        LastError = "";
        Role = Role.Guest;
        _pendingCall = SteamApi.JoinLobbyAsync(lobby);
        Phase = Phase.JoiningLobby;
        Status = $"Joining {label ?? "co-op"}…";
        if (_reconnectUntil < 0) Toast.Show(Status);
    }

    public void JoinUdp(ushort hostPort)
    {
        if (InSession) return;
        Reset();
        Role = Role.Guest;
        HostId = hostPort;
        Phase = Phase.Connecting;
        Status = $"Connecting to UDP port {hostPort}…";
    }

    public void Leave()
    {
        StopReconnecting(null);
        if (!InSession) return;
        foreach (var peer in _peers.Values)
        {
            var (w, ms) = Protocol.Begin(Msg.Bye);
            Send(peer.Id, ms, true);
        }
        if (Phase == Phase.Running) StopLockstep("you left");
        if (!UsingUdp && LobbyId != 0) SteamApi.LeaveLobby(LobbyId);
        Plugin.Log.LogInfo("[session] left");
        Reset();
        Status = "Left co-op.";
    }

    // ------------------------------------------------------------------ per-frame

    /// <summary>Called every frame from Update (outside of lockstep waits).</summary>
    // ------------------------------------------------------------------ log sharing

    private int _logTransfer;

    /// <summary>Guest: zip this PC's logs and send them to the host (the player's own choice).</summary>
    public void SendLogsToHost()
    {
        if (!InSession || IsHost) { Toast.Show("Join a friend first"); return; }
        if (!LogShare.Begin()) { Toast.Show("Your logs are already on their way"); return; }
        Toast.Show("Packing your logs…");
    }

    /// <summary>Host: ask every connected friend for their logs (they see a toast and decide).</summary>
    public void AskForLogs()
    {
        if (!IsHost || _peers.Count == 0) { Toast.Show("No friends connected"); return; }
        foreach (var peer in _peers.Values)
        {
            var (w, ms) = Protocol.Begin(Msg.LogRequest);
            Send(peer.Id, ms, true);
        }
        Toast.Show($"Asked {PlayerNames.List(_peers.Values.Select(p => p.Name).ToList())} for logs");
    }

    private void UpdateLogShare()
    {
        var zip = LogShare.TakeReady();
        if (zip == null) return;
        if (!InSession || IsHost) return;
        int count = (zip.Length + LogShare.ChunkBytes - 1) / LogShare.ChunkBytes;
        int id = ++_logTransfer;
        for (int i = 0; i < count; i++)
        {
            int offset = i * LogShare.ChunkBytes;
            var piece = new byte[Math.Min(LogShare.ChunkBytes, zip.Length - offset)];
            Buffer.BlockCopy(zip, offset, piece, 0, piece.Length);
            var (w, ms) = Protocol.Begin(Msg.LogChunk);
            w.Write(id);
            w.Write(i);
            w.Write(count);
            w.WriteBytes(piece);
            if (HostId != 0 && Transport != null) Transport.SendBulk(HostId, ms.GetBuffer(), (int)ms.Length);
        }
        Plugin.Log.LogInfo($"[logs] sent {zip.Length / 1024} KB of logs to the host in {count} piece(s)");
        Toast.Show($"Sending logs to {SlotName[0] ?? "the host"} ({Math.Max(1, zip.Length / 1024)} KB)…");
    }

    public void Update()
    {
        Patches.DlcLog.Check();
        UpdateLogShare();
        TrySoloLeaves();
        // A guest goes back to its own saves once it has left and is on the title screen again.
        if (!InSession && SaveMirror.Active && GameBridge.AtTitleScreen)
            SaveMirror.SetActiveAndReload(false);
        AutoOpen();
        TryReconnect();
        SendBooted();

        if (!InSession) return;
        PollCallResults();

        // This PC's own game was frozen (a save loading while it boots, say): the time it stood still is nobody's
        // silence. Without this a guest drops the host as timed out right after a long freeze.
        double now = Now;
        if (_lastUpdate > 0 && now - _lastUpdate > 2)
        {
            double frozen = now - _lastUpdate;
            foreach (var peer in _peers.Values) peer.LastHeard += frozen;
            Plugin.Log.LogInfo($"[session] this game stood still for {frozen:F1} s");
        }
        _lastUpdate = now;
        if (!Pump()) return;
        SendHostSettings();
        EndIfBackAtTitle();

        if (_leaveAt >= 0 && now >= _leaveAt)
        {
            _leaveAt = -1;
            Leave();
            return;
        }
        if (_closeAt >= 0 && now >= _closeAt)
        {
            Leave();
            Status = "Co-op ended.";
            return;
        }

        if (Role == Role.Guest && Phase == Phase.Connecting && now >= _nextHello)
        {
            _nextHello = now + 1.0;
            SendHello();
        }
        // A guest that said hello while its game was still starting may not have known its DLC yet.
        if (Role == Role.Guest && Phase != Phase.Connecting && now >= _nextDlcCheck)
        {
            _nextDlcCheck = now + 2.0;
            var dlc = DlcGate.Owned();
            string key = string.Join(",", dlc);
            if (key != _sentDlc)
            {
                _sentDlc = key;
                var (w, ms) = Protocol.Begin(Msg.DlcOwned);
                WriteDlc(w, dlc);
                Send(HostId, ms, true);
                Plugin.Log.LogInfo($"[dlc] told the host this PC's DLC: {DlcGate.Describe(dlc)}");
            }
        }
        if (now >= _nextPing)
        {
            _nextPing = now + 1.0;
            foreach (var peer in _peers.Values)
            {
                var (w, ms) = Protocol.Begin(Msg.Ping);
                w.Write(now);
                Send(peer.Id, ms, false);
            }
        }
        if (IsHost && LobbyId != 0 && now >= _nextLobbyPoll)
        {
            _nextLobbyPoll = now + 1.0;
            // Opening the conversation from our side implicitly accepts the guest's messaging session.
            foreach (var member in SteamApi.LobbyMembers(LobbyId))
            {
                if (member == Transport.LocalId || _peers.ContainsKey(member)) continue;
                SteamApi.Accept(member);
                var (w, ms) = Protocol.Begin(Msg.Ping);
                w.Write(now);
                Send(member, ms, true);
            }
        }

        UpdateSoloCoop();
        UpdateCharacters();
        UpdateReturn();
        UpdateDropIn();
        UpdateCatchUpHost();
        UpdateCatchUpJoiner();
        if (IsHost && Phase == Phase.Running) { TryReleaseLoad(); TryReleaseLevelUp(); TryReleaseAdditive(); }
        if (Engine.Running) AdditiveBarrier.Update();
        if (IsHost && Phase == Phase.Running)
            foreach (var peer in _peers.Values.Where(p => p.LeavingAt >= 0 && Engine.AppliedFrame >= p.LeavingAt).ToList())
            {
                if (peer.Resyncing) { RequeueResynced(peer); continue; }
                DropPeer(peer.Id, "left the session");
            }

        // Drop silent peers (not during lockstep: the engine has its own stall timeout).
        if (Phase != Phase.Running)
            foreach (var peer in _peers.Values.ToList())
                if (now - peer.LastHeard > 20) DropPeer(peer.Id, "timed out");

        // Ready only once the host's saves are loaded AND we're on the title screen: everyone must enter the game
        // from the same place on the same frame.
        // A drop-in loads in place from wherever the guest is.
        if (_awaitingReturnReload && SaveMirror.ReloadDone)
        {
            _awaitingReturnReload = false;
            var (w, ms) = Protocol.Begin(Msg.Ready);
            w.Write(_transferId);
            w.Write(GameClock.Now);
            Send(HostId, ms, true);
            Plugin.Log.LogInfo($"[return] area entry save loaded (transfer {_transferId})");
        }
        if (_awaitingMirrorReload && SaveMirror.ReloadDone && !GameBridge.AtTitleScreen && !_readyAnywhere)
            Status = "Ready! Go to the title screen to start.";
        if (_awaitingMirrorReload && SaveMirror.ReloadDone && GameBridge.Booted && (_readyAnywhere || GameBridge.AtTitleScreen))
        {
            _awaitingMirrorReload = false;
            var (w, ms) = Protocol.Begin(Msg.Ready);
            w.Write(_transferId);
            w.Write(GameClock.Now);
            Send(HostId, ms, true);
            Status = _readyAnywhere ? "Joining…" : "Waiting for the host…";
        }
    }

    /// <summary>Drains the transport. Also used by the lockstep engine while it waits for input.</summary>
    public bool Pump()
    {
        if (Transport == null) return false;
        try
        {
            Transport.Poll(OnMessage);
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"[session] transport error: {e}");
        }
        return InSession;
    }

    private void PollCallResults()
    {
        if (_pendingCall == 0) return;
        if (Phase == Phase.CreatingLobby)
        {
            int r = SteamApi.PollLobbyCreated(_pendingCall, out ulong lobby);
            if (r == 0) return;
            _pendingCall = 0;
            if (r < 0) { SetError("Couldn't create a Steam lobby"); Reset(); return; }
            LobbyId = lobby;
            SteamApi.SetLobbyData(lobby, "sosonline", Protocol.Version.ToString());
            SteamApi.SetLobbyData(lobby, "sosonline_version", AutoUpdate.DisplayCurrent);
            SteamApi.SetRichPresence("status", "Hosting co-op");
            // Lets friends use "Join Game" from the Steam friends list.
            SteamApi.SetRichPresence("connect", $"+connect_lobby {lobby}");
            Phase = Phase.Lobby;
            Status = "Hosting. Friends can join from the Online menu.";
            Plugin.Log.LogInfo($"[session] lobby {lobby} created");
        }
        else if (Phase == Phase.JoiningLobby)
        {
            int r = SteamApi.PollLobbyEntered(_pendingCall, out ulong lobby);
            if (r == 0) return;
            _pendingCall = 0;
            if (r < 0) { SetError("Couldn't join. The game is full or closed."); Reset(); return; }
            LobbyId = lobby;
            HostId = SteamApi.LobbyOwner(lobby);
            if (SteamApi.GetLobbyData(lobby, "sosonline") != Protocol.Version.ToString())
            {
                string hostVersion = SteamApi.GetLobbyData(lobby, "sosonline_version");
                SetError(string.IsNullOrEmpty(hostVersion) ? "Your mod version doesn't match the host's"
                    : $"You have {AutoUpdate.DisplayCurrent}. The host has {hostVersion}.");
                SteamApi.LeaveLobby(lobby);
                Reset();
                return;
            }
            SteamApi.Accept(HostId);
            Phase = Phase.Connecting;
            Status = $"Connecting to {Transport.Describe(HostId)}…";
        }
    }

    // ------------------------------------------------------------------ messages

    private void SendHello()
    {
        var (w, ms) = Protocol.Begin(Msg.Hello);
        w.Write(Protocol.Version);
        w.Write(SessionLogs.Build);
        w.Write(Application.version ?? "");
        w.Write(ActionTable.Hash);
        w.Write(LocalName);
        var dlc = DlcGate.Owned();
        _sentDlc = string.Join(",", dlc);
        WriteDlc(w, dlc);
        Send(HostId, ms, true);
    }

    private void OnMessage(ulong from, byte[] data)
    {
        if (data.Length == 0) return;
        try
        {
            using var r = new BinaryReader(new MemoryStream(data));
            var type = (Msg)r.ReadByte();
            if (_peers.TryGetValue(from, out var known)) known.LastHeard = Now;
            if (IsHost) OnHostMessage(from, type, r);
            else if (Role == Role.Guest && from == HostId) OnGuestMessage(type, r);
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"[session] bad message from {from}: {e}");
        }
    }

    private void OnHostMessage(ulong from, Msg type, BinaryReader r)
    {
        _peers.TryGetValue(from, out var peer);
        switch (type)
        {
            case Msg.Hello:
            {
                int proto = r.ReadInt32();
                string modVersion = r.ReadString();
                string gameVersion = r.ReadString();
                uint actionHash = r.ReadUInt32();
                string rawName = r.ReadString();
                // Older builds end here; they are refused for their protocol below.
                var dlc = r.BaseStream.Position < r.BaseStream.Length ? ReadDlc(r) : new List<int>();
                if (peer != null) { SendWelcome(peer); return; } // duplicate hello
                string reason = null;
                if (proto != Protocol.Version)
                    reason = $"you have {AutoUpdate.DisplayBuild(modVersion, false)}, {SlotName[0]} has {AutoUpdate.DisplayBuild(SessionLogs.Build, false)}";
                else if (gameVersion != (Application.version ?? "")) reason = $"different Sea of Stars version.";
                else if (ActionTable.Ready && actionHash != 0 && actionHash != ActionTable.Hash) reason = "different game setup.";
                else if (Phase == Phase.AwaitingReady) reason = "the game is starting. Try again in a moment.";
                else if (Settings.Rejoin == Settings.RejoinModes.Off && (Phase == Phase.Running || HostInGameplay))
                    reason = $"{SlotName[0]} is playing. Join when they're on the title screen.";
                else if (Phase == Phase.Running && DlcGate.RunningGameNeedsWatchmaker() && !dlc.Contains(DlcGate.WatchmakerAppId()))
                    reason = "this save needs DLC you don't have";
                int slot = Array.FindIndex(SlotPeer, 1, id => id == 0);
                string name = PlayerNames.Clean(rawName, $"Player {Math.Max(slot, 1) + 1}");
                if (reason == null && slot < 0) reason = "the game is full.";
                if (reason != null)
                {
                    var (w, ms) = Protocol.Begin(Msg.Reject);
                    w.Write(reason);
                    Send(from, ms, true);
                    Plugin.Log.LogInfo($"[session] rejected {name}: {reason}");
                    return;
                }
                peer = new Peer { Id = from, Slot = slot, Name = name, LastHeard = Now, JoinedAt = Now, Pending = Phase == Phase.Running, Dlc = dlc };
                _peers[from] = peer;
                SlotPeer[slot] = from;
                SlotName[slot] = name;
                if (peer.Pending) ApplyJoinMode(peer);
                SendWelcome(peer);
                BroadcastRoster();
                for (int s = 0; s < InputOverride.SlotCount; s++)
                {
                    if (SlotPaused[s]) SendPauseStatus(peer.Id, s, true);
                    if (s != slot && SlotDevice[s] != 255) SendDevice(peer.Id, s, SlotDevice[s]);
                }
                Status = !peer.Approved ? $"{name} wants to join as P{slot + 1}."
                    : peer.Pending ? $"{name} is joining as P{slot + 1}…" : $"{name} joined as P{slot + 1}";
                Toast.Show(!peer.Approved ? $"{name} wants to join. Pause to let them in." : Status);
                Plugin.Log.LogInfo($"[session] {name} joined as slot {slot} (mod {modVersion}, DLC {DlcGate.Describe(dlc)})");
                if (modVersion != SessionLogs.Build)
                {
                    // Not refused (the protocol matched), but a different build is the first suspect if anything breaks.
                    Plugin.Log.LogWarning($"[session] {name} runs mod build {modVersion}, this PC {SessionLogs.Build}");
                    Toast.Show($"{name} has {AutoUpdate.DisplayBuild(modVersion)}. You have {AutoUpdate.DisplayCurrent}.");
                }
                break;
            }
            case Msg.Ping: Pong(from, r); break;
            case Msg.Pong: OnPong(peer, r); break;
            case Msg.Booted:
                if (peer == null || peer.Booted) break;
                peer.Booted = true;
                Plugin.Log.LogInfo($"[dropin] {peer.Name}'s game has started");
                break;
            case Msg.DlcOwned:
                if (peer == null) break;
                peer.Dlc = ReadDlc(r);
                Plugin.Log.LogInfo($"[dlc] {peer.Name} owns: {DlcGate.Describe(peer.Dlc)}");
                break;
            case Msg.Ready:
                if (peer == null) return;
                if (r.ReadInt32() == peer.TransferId) peer.Ready = true;
                peer.ClockLead = r.ReadDouble() - GameClock.Now;
                TryBeginLockstep();
                break;
            case Msg.Input:
            {
                if (peer == null) return;
                ReadInput(r, out int frame, out int slot, out var input, out var system);
                if (slot != peer.Slot || peer.Pending) return;
                if (frame > peer.LastInputFrame) peer.LastInputFrame = frame;
                Engine.OnRemoteInput(frame, slot, input, null);
                // Relay to the other guests (star topology: guests only talk to the host).
                foreach (var other in _peers.Values)
                    if (other.Id != from) SendInputTo(other.Id, frame, slot, input, null);
                break;
            }
            case Msg.AdditiveReached:
                OnAdditiveReached(peer, r);
                break;
            case Msg.Loaded:
            {
                // A joiner catching up replays loads the session finished long ago.
                if (peer == null || peer.Pending) return;
                int seq = r.ReadInt32();
                int at = r.ReadInt32();
                ReportLoaded(peer.Slot, seq, at);
                break;
            }
            case Msg.LevelUpReady:
            {
                if (peer == null || peer.Pending) return;
                int seq = r.ReadInt32();
                int at = r.ReadInt32();
                ReportLevelUp(peer.Slot, seq, at);
                break;
            }
            case Msg.Hash:
                // Guests also run the comparison themselves; this is for the host's log.
                break;
            case Msg.CaughtUp:
                if (peer != null && peer.Pending && peer.CatchUp == CatchUpStep.Running) MergeCaughtUp(peer, r.ReadInt32());
                break;
            case Msg.CatchUpFailed:
                if (peer == null || !peer.Pending) return;
                Plugin.Log.LogWarning($"[catchup] {peer.Name}: replay diverged ({r.ReadString()}); reloading in place instead");
                peer.CatchUp = CatchUpStep.None;
                NeedsReload(peer);
                break;
            case Msg.Bye:
                if (peer != null) DropPeer(from, "left");
                break;
            case Msg.PauseStatus:
            {
                int slot = r.ReadByte();
                bool paused = r.ReadBoolean();
                if (peer == null || slot != peer.Slot) return;
                OnPauseStatus(slot, paused);
                break;
            }
            case Msg.DeviceKind:
            {
                int slot = r.ReadByte();
                byte kind = r.ReadByte();
                if (peer == null || slot != peer.Slot) return;
                OnDevice(slot, kind);
                break;
            }
            case Msg.LogChunk:
            {
                if (peer == null) return;
                int id = r.ReadInt32(), index = r.ReadInt32(), count = r.ReadInt32();
                var piece = r.ReadBytes();
                string path = LogShare.Receive(from, peer.Name, id, index, count, piece);
                if (path == null) return;
                Plugin.Log.LogInfo($"[logs] received {peer.Name}'s logs: {path}");
                Toast.Show($"{peer.Name}'s logs are in Open Logs Folder");
                var (w, ms) = Protocol.Begin(Msg.LogReceived);
                Send(from, ms, true);
                break;
            }
            case Msg.LeaveRequest:
                if (peer == null || peer.Pending || Phase != Phase.Running) return;
                LeaveScheduled(peer);
                break;
            case Msg.ResyncRequest:
            {
                string reason = r.ReadString();
                int divergedAt = r.ReadInt32();
                if (peer == null || peer.Pending || peer.Resyncing || Phase != Phase.Running) return;
                Plugin.Log.LogWarning($"[resync] {peer.Name}: diverged at f{divergedAt} ({reason}); dropping in again");
                SaveBackup.SnapshotSession($"desync P{peer.Slot + 1}");
                peer.Resyncing = true;
                peer.DivergedAt = divergedAt;
                double now = Now;
                peer.ResyncTimes.RemoveAll(t => now - t > ResyncWindow);
                peer.ResyncTimes.Add(now);
                if (peer.ResyncTimes.Count >= ResyncLimit)
                {
                    peer.HoldUntil = now + ResyncHold;
                    Plugin.Log.LogWarning($"[resync] {peer.Name}: {peer.ResyncTimes.Count} re-syncs in {ResyncWindow:F0} s; next drop-in in {ResyncHold:F0} s");
                    Toast.Show($"{peer.Name} keeps going out of sync. Retrying in a minute.");
                }
                LeaveScheduled(peer);
                break;
            }
        }
    }

    private void OnGuestMessage(Msg type, BinaryReader r)
    {
        switch (type)
        {
            case Msg.Welcome:
            {
                LocalSlot = r.ReadInt32();
                WaitingForResync = r.ReadBoolean();
                bool asking = r.ReadBoolean();
                _hostTakesBack = r.ReadBoolean();
                if (_reconnectUntil >= 0) { Plugin.Log.LogInfo("[session] reconnected to the host"); StopReconnecting(null); }
                if (!_peers.ContainsKey(HostId))
                    _peers[HostId] = new Peer { Id = HostId, Slot = 0, Name = Transport.Describe(HostId), LastHeard = Now };
                string host = SlotName[0] ?? Transport.Describe(HostId);
                if (Phase == Phase.Lobby && WaitingForResync)
                {
                    // Sent again when the host lets this PC in.
                    if (_askedToJoin && !asking) { Toast.Show($"{host} let you in. You'll join in the next area."); Plugin.Log.LogInfo("[session] the host let this PC in"); }
                    Status = asking ? $"Waiting for {host} to let you in…" : $"{host} is playing. You'll join in the next area.";
                }
                if (Phase == Phase.Connecting)
                {
                    Phase = Phase.Lobby;
                    Status = asking ? $"Waiting for {host} to let you in…"
                        : WaitingForResync ? $"Connected as P{LocalSlot + 1}. You'll join in the next area."
                        : $"Connected as P{LocalSlot + 1}. Waiting for the host to start…";
                    Toast.Show(asking ? $"Asked {host} to let you in"
                        : WaitingForResync ? $"Waiting in {host}'s game. You'll join in the next area."
                        : $"Joined {host}'s game as P{LocalSlot + 1}");
                    Plugin.Log.LogInfo($"[session] welcomed as slot {LocalSlot}{(asking ? ", waiting for the host to let this PC in" : "")}");
                }
                _askedToJoin = asking;
                break;
            }
            case Msg.LogReceived:
                Toast.Show($"{SlotName[0] ?? "The host"} received your logs. Thanks!");
                break;
            case Msg.LogRequest:
                Toast.Show($"{SlotName[0] ?? "The host"} asks for your logs. Pause to send them.");
                break;
            case Msg.Reject:
                SetError("Can't join: " + r.ReadString());
                Leave();
                break;
            case Msg.PlayersRelease:
            {
                int at = r.ReadInt32();
                if (Engine.Running) Engine.ReleasePlayers(at);
                break;
            }
            case Msg.Roster:
                for (int s = 0; s < InputOverride.SlotCount; s++)
                {
                    SlotPeer[s] = r.ReadUInt64();
                    string slotName = r.ReadString();
                    SlotName[s] = string.IsNullOrEmpty(slotName) ? null : PlayerNames.Clean(slotName, $"Player {s + 1}");
                }
                if (_peers.TryGetValue(HostId, out var hp)) hp.Name = SlotName[0];
                break;
            case Msg.Ping: Pong(HostId, r); break;
            case Msg.Pong: _peers.TryGetValue(HostId, out var h); OnPong(h, r); break;
            case Msg.File:
            {
                int id = r.ReadInt32();
                string name = r.ReadString();
                byte[] bytes = r.ReadBytes();
                if (id != _transferId)
                {
                    _transferId = id;
                    _receivedFiles = 0;
                    SaveMirror.RememberRegistryBackup();
                    SaveMirror.BeginReceive();
                }
                SaveMirror.WriteFile(name, bytes);
                _receivedFiles++;
                Status = $"Receiving save…";
                break;
            }
            case Msg.FilesDone:
            {
                int id = r.ReadInt32();
                _expectedFiles = r.ReadInt32();
                _readyAnywhere = r.ReadBoolean();
                if (id != _transferId) { _transferId = id; SaveMirror.BeginReceive(); _receivedFiles = 0; }
                if (!GameBridge.AtTitleScreen && !_readyAnywhere) Status = "The host is starting. Go to the title screen!";
                SaveMirror.SetActiveAndReload(true);
                _awaitingMirrorReload = true;
                Phase = Phase.AwaitingReady;
                Plugin.Log.LogInfo($"[session] mirrored {_receivedFiles}/{_expectedFiles} save files");
                break;
            }
            case Msg.Start:
            {
                int seed = r.ReadInt32();
                int delay = r.ReadInt32();
                int slot = r.ReadInt32();
                bool auto = r.ReadBoolean();
                var occupied = new bool[InputOverride.SlotCount];
                for (int s = 0; s < occupied.Length; s++) occupied[s] = r.ReadBoolean();
                double timeBase = r.ReadDouble();
                var dlc = ReadDlc(r);
                ReadRules(r);
                DlcGate.Apply(dlc, 0);
                BeginLockstep(seed, delay, occupied, 0, null, timeBase, () => GameBridge.EnterGameFromSlot(slot, auto));
                break;
            }
            case Msg.DropIn:
                OnDropIn(r);
                break;
            case Msg.CatchUp:
                OnCatchUp(r);
                break;
            case Msg.InputLog:
                if (!Engine.Running) break;
                foreach (var (logFrame, channels) in AreaLog.ReadFrames(r)) Engine.OnRemoteFrame(logFrame, channels);
                break;
            case Msg.Merge:
            {
                int at = r.ReadInt32();
                int slot = r.ReadInt32();
                if (!Engine.Running) break;
                Engine.AddSlot(slot, at);
                Engine.Schedule(at, () => GameBridge.RegisterSlotPlayers(new[] { slot }));
                if (slot == LocalSlot && _catchUp != null)
                {
                    Plugin.Log.LogInfo($"[catchup] merging at f{at} (replayed {_catchUp.Total} frames in {Now - _catchUp.Since:F1} s){(Rejoining ? "; re-synced" : "")}");
                    EndCatchUpFastForward();
                    _catchUp = null;
                    Engine.Observer = false;
                    _autoJoin = true;
                    _autoJoinFrom = at + 1;
                    _nextJoinTry = 0;
                    _joinTries = 0;
                    Status = "Playing co-op.";
                    Toast.Show(Rejoining ? "Welcome back!" : "You're in! Joining the party…");
                    Rejoining = false;
                }
                break;
            }
            case Msg.DropInAbort:
                if (Phase != Phase.Running) break;
                Plugin.Log.LogInfo($"[dropin] postponed by the host at f{Engine.AppliedFrame}");
                if (Rejoining) { RejoinFallBack("joining was postponed"); break; }
                StopLockstep("joining was postponed");
                WaitingForResync = true;
                Status = "Joining after the battle or loading ends…";
                Toast.Show(Status);
                break;
            case Msg.DropInSave:
            {
                int at = r.ReadInt32();
                string names = r.ReadString();
                bool atEntry = r.ReadBoolean();
                if (!Engine.Running) break;
                if (!atEntry) Engine.Schedule(at, () => SaveForDropIn(at));
                Engine.HoldPlayers(at);
                Toast.Show($"{PlayerNames.With(PlayerNames.Unpack(names), "is", "are")} joining. Hold on…");
                break;
            }
            case Msg.DropInReload:
            {
                int at = r.ReadInt32();
                int saveSlot = r.ReadInt32();
                var slots = new List<int>();
                for (int n = r.ReadInt32(); n > 0; n--) slots.Add(r.ReadInt32());
                var spawn = r.ReadBoolean() ? PartySpawn.Read(r) : null;
                double timeBase = r.ReadDouble();
                bool areaReturn = r.ReadBoolean();
                var dlc = ReadDlc(r);
                ReadRules(r);
                if (!Engine.Running) break;
                Engine.ReleasePlayers(at);
                foreach (int s in slots) Engine.AddSlot(s, at);
                ScheduleReloadInPlace(at, saveSlot, spawn, slots, timeBase, dlc, areaReturn);
                break;
            }
            case Msg.Input:
                ReadInput(r, out int frame, out int fslot, out var input, out var system);
                Engine.OnRemoteInput(frame, fslot, input, system);
                break;
            case Msg.Snapshot:
            {
                var snap = StateSnapshot.Read(r);
                // A drop-in guest gets the host's snapshots before its run starts; it has no state for those frames.
                if (Engine.Running && snap.Frame >= Engine.StartFrame) Sync.OnHostSnapshot(snap);
                break;
            }
            case Msg.LevelUpRelease:
            {
                r.ReadInt32(); // sequence (the host's bookkeeping)
                ScheduleLevelUpRelease(r.ReadInt32());
                break;
            }
            case Msg.AdditiveRelease:
                OnAdditiveRelease(r);
                break;
            case Msg.LoadRelease:
            {
                int seq = r.ReadInt32();
                int at = r.ReadInt32();
                double timeBase = r.ReadDouble();
                ScheduleLoadRelease(seq, at, timeBase);
                break;
            }
            case Msg.Stop:
            {
                string reason = r.ReadString();
                bool catchingUp = _catchUp != null;
                StopLockstep(reason);
                // Still joining when the host went back to the title screen: wait there with the others. A joiner
                // that was catching up has a half-replayed copy of the host's game, short of the title screen the
                // others reached; one waiting to be let in is still in its own game, which joining replaces anyway.
                // The host's next start needs everyone on the title screen: before, it waited for them forever.
                if (reason == AtTitleReason)
                {
                    bool joining = catchingUp || !GameBridge.AtTitleScreen;
                    if (joining && GameBridge.Booted && !GameBridge.AtTitleScreen)
                    {
                        Plugin.Log.LogInfo($"[session] still joining ({(catchingUp ? "catching up" : "in our own game")}): to the title screen with the others");
                        GameBridge.LoadTitleScreen();
                    }
                    GuestWaitsAtTitle(joining);
                }
                break;
            }
            case Msg.SlotLeft:
            {
                int leftSlot = r.ReadInt32();
                int leftFrame = r.ReadInt32();
                ApplySlotLeave(leftSlot, leftFrame);
                break;
            }
            case Msg.PauseStatus:
            {
                int slot = r.ReadByte();
                bool paused = r.ReadBoolean();
                if (slot != LocalSlot) OnPauseStatus(slot, paused);
                break;
            }
            case Msg.DeviceKind:
            {
                int slot = r.ReadByte();
                byte kind = r.ReadByte();
                if (slot != LocalSlot) OnDevice(slot, kind);
                break;
            }
            case Msg.HostSettings:
                HostView = new HostSettingsView
                {
                    Rejoin = (Settings.RejoinModes)r.ReadByte(),
                    Delay = r.ReadInt32(),
                    OwnTurns = r.ReadBoolean(),
                    TeamTiming = (TeamTiming.Modes)r.ReadByte(),
                    TeamBonus = r.ReadBoolean(),
                    OpenOnStart = r.ReadBoolean(),
                };
                break;
            case Msg.AreaFiles:
            {
                int id = r.ReadInt32();
                var files = new List<(string, byte[])>();
                for (int n = r.ReadInt32(); n > 0; n--) files.Add((r.ReadString(), r.ReadBytes()));
                if (!Engine.Running) break;
                foreach (var (name, data) in files) SaveMirror.WriteFile(name, data);
                _transferId = id;
                SaveMirror.ReloadSaves();
                _awaitingReturnReload = true;
                Toast.Show("The host is returning to the area start");
                Plugin.Log.LogInfo($"[return] got {files.Count} area entry save file(s) (transfer {id})");
                break;
            }
            case Msg.AssignCharacter:
            {
                int at = r.ReadInt32();
                int slot = r.ReadByte();
                string character = r.ReadString();
                // A joiner still replaying gets it too: the frame is a live one, ahead of its replay.
                if (!Engine.Running || at < Engine.Frame) break;
                Engine.Schedule(at, () => GameBridge.AssignCharacter(slot, character));
                break;
            }
            case Msg.TurnCommand:
            {
                int at = r.ReadInt32();
                byte cmd = r.ReadByte();
                if (!Engine.Running) break;
                Engine.Schedule(at, () => BattleTurns.Apply(cmd, at));
                break;
            }
            case Msg.TeamTiming:
            {
                int at = r.ReadInt32();
                var mode = (TeamTiming.Modes)r.ReadByte();
                if (!Engine.Running) break;
                Engine.Schedule(at, () => TeamTiming.Apply(mode, at));
                break;
            }
            case Msg.TeamBonus:
            {
                int at = r.ReadInt32();
                bool on = r.ReadBoolean();
                if (!Engine.Running) break;
                Engine.Schedule(at, () => TeamTiming.ApplyBonus(on, at));
                break;
            }
            case Msg.InputDelay:
            {
                int at = r.ReadInt32();
                int delay = r.ReadByte();
                if (!Engine.Running) break;
                Engine.ScheduleDelay(at, delay);
                break;
            }
            case Msg.Removed:
                _hostTakesBack = false; // no reconnecting to a game we were removed from
                Plugin.Log.LogInfo("[session] the host removed this PC from co-op");
                Toast.Show("The host removed you from co-op");
                break;
            case Msg.EndAt:
            {
                int at = r.ReadInt32();
                string reason = r.ReadString();
                if (Phase != Phase.Running) break;
                if (CatchingUp || at < Engine.Frame) { StopLockstep(reason); break; }
                Engine.EndAt(at, () => EndSessionDeterministic(reason));
                break;
            }
            case Msg.Bye:
                // Right after the host ended the session: the end toast already said so.
                if (Now - _endedAt < 10) { Plugin.Log.LogInfo("[session] the host closed the ended session"); Status = "Co-op ended."; }
                else SetError("The host ended co-op");
                if (Phase == Phase.Running) StopLockstep("the host left");
                Reset();
                break;
        }
    }

    private void SendWelcome(Peer peer)
    {
        _hostSettingsSent = null; // the new guest gets the host's settings too
        var (w, ms) = Protocol.Begin(Msg.Welcome);
        w.Write(peer.Slot);
        w.Write(peer.Pending);
        w.Write(peer.Pending && !peer.Approved);
        w.Write(Settings.Rejoin != Settings.RejoinModes.Off);
        Send(peer.Id, ms, true);
    }

    /// <summary>
    /// Host: a friend asks to join a running session. With Ask or Auto they join by a reload in place for everyone
    /// (Stage 2), with Ask only once the host lets them in from its pause screen; with CatchUp they replay the area
    /// first (Stage 3). Re-syncing guests don't come through here: they rejoin as before.
    /// </summary>
    private void ApplyJoinMode(Peer peer)
    {
        var mode = Settings.Rejoin;
        peer.Approved = mode != Settings.RejoinModes.Ask;
        if (mode != Settings.RejoinModes.CatchUp) peer.ForceStage2 = true;
        Plugin.Log.LogInfo($"[dropin] {peer.Name} asks to join (rejoin {mode}){(peer.Approved ? "" : ": waiting for the host")}");
    }

    /// <summary>
    /// Host: a re-syncing guest (or a test joiner) can't come back by replay, so everyone would reload. With Ask that
    /// waits until the host lets them in, as for a new joiner: a reload the host didn't choose could land mid-scene.
    /// </summary>
    private void NeedsReload(Peer peer)
    {
        peer.ForceStage2 = true;
        if (Settings.Rejoin != Settings.RejoinModes.Ask || !peer.Approved) return;
        peer.Approved = false;
        SendWelcome(peer);
        Toast.Show($"{peer.Name} needs a reload to rejoin. Pause to let them in.");
        Plugin.Log.LogInfo($"[dropin] {peer.Name} rejoins by a reload: waiting for the host");
    }

    private bool _sentBooted;

    /// <summary>Guest waiting to join: tell the host once this game has started, so a drop-in doesn't wait for it.</summary>
    private void SendBooted()
    {
        if (Role != Role.Guest || Phase != Phase.Lobby || _sentBooted || !GameBridge.Booted || !_peers.ContainsKey(HostId)) return;
        _sentBooted = true;
        var (w, ms) = Protocol.Begin(Msg.Booted);
        Send(HostId, ms, true);
    }

    /// <summary>Host (pause screen): lets a waiting friend in. Everyone reloads at the next area entry.</summary>
    public void LetIn(ulong id)
    {
        if (!IsHost || !_peers.TryGetValue(id, out var peer) || !peer.Pending || peer.Approved) return;
        peer.Approved = true;
        SendWelcome(peer);
        Plugin.Log.LogInfo($"[dropin] f{Engine.AppliedFrame} the host let {peer.Name} in");
        Toast.Show($"{peer.Name} joins in the next area");
    }

    private void BroadcastRoster()
    {
        foreach (var peer in _peers.Values)
        {
            var (w, ms) = Protocol.Begin(Msg.Roster);
            for (int s = 0; s < InputOverride.SlotCount; s++)
            {
                w.Write(SlotPeer[s]);
                w.Write(SlotName[s] ?? "");
            }
            Send(peer.Id, ms, true);
        }
    }

    private void Pong(ulong to, BinaryReader r)
    {
        var (w, ms) = Protocol.Begin(Msg.Pong);
        w.Write(r.ReadDouble());
        Send(to, ms, false);
    }

    private void OnPong(Peer peer, BinaryReader r)
    {
        if (peer == null) return;
        double sent = r.ReadDouble();
        // Pings sent while the connection was still being set up come back late all at once (723 ms and 1064 ms on
        // 2026-11-26, against 50 ms later): not the ping the input delay should be picked from.
        if (sent < peer.JoinedAt) return;
        float rtt = (float)((Now - sent) * 1000.0);
        peer.RttSamples.Add(rtt);
        if (peer.RttSamples.Count > RttKeep) peer.RttSamples.RemoveAt(0);
        var sorted = peer.RttSamples.OrderBy(x => x).ToList();
        peer.RttMs = sorted[sorted.Count / 2];
    }

    private const int RttKeep = 9;
    /// <summary>Round trips needed before the input delay is picked from a peer's ping.</summary>
    private const int RttForDelay = 3;

    /// <summary>
    /// The peer's ping is good enough to pick the input delay from: its last <see cref="RttForDelay"/> round trips
    /// agree, or <see cref="RttKeep"/> have come in. Over Steam the first replies after connecting can take far longer
    /// than later ones: on 2026-11-26 three of them gave 723 ms, the delay became 15 frames (250 ms) for the whole
    /// session, and the ping was 50 ms a few seconds later.
    /// </summary>
    private static bool PingSettled(Peer p)
    {
        var s = p.RttSamples;
        if (s.Count >= RttKeep) return true;
        if (s.Count < RttForDelay) return false;
        float lo = float.MaxValue, hi = 0;
        for (int i = s.Count - RttForDelay; i < s.Count; i++) { lo = Math.Min(lo, s[i]); hi = Math.Max(hi, s[i]); }
        return hi - lo <= Math.Max(40f, lo * 0.3f);
    }

    private void DropPeer(ulong id, string why)
    {
        if (!_peers.Remove(id, out var peer)) return;
        LogShare.Forget(id);
        Plugin.Log.LogInfo($"[session] {peer.Name} {why}");
        if (IsHost)
        {
            if (peer.Slot > 0) { SlotPeer[peer.Slot] = 0; SlotName[peer.Slot] = null; OnPauseStatus(peer.Slot, false); SlotDevice[peer.Slot] = 255; }
            // A guest already leaving that went silent before its leave frame: its last inputs will never come, so
            // it leaves earlier, on the frame after the last one we got (nobody can be past it: we relay its input).
            int leaveFrame = Math.Max(peer.LastInputFrame + 1, Engine.AppliedFrame + 1);
            if (Phase == Phase.Running && !peer.Pending && Engine.Occupied[peer.Slot] && (peer.LeavingAt < 0 || leaveFrame < peer.LeavingAt))
            {
                // Everyone has (or will get through us) this guest's input up to the last frame we received, and
                // nobody can be past the frame after it. From there on the slot is empty on every peer.
                peer.LeavingAt = leaveFrame;
                ApplySlotLeave(peer.Slot, leaveFrame);
                foreach (var other in _peers.Values)
                {
                    var (w, ms) = Protocol.Begin(Msg.SlotLeft);
                    w.Write(peer.Slot);
                    w.Write(leaveFrame);
                    Send(other.Id, ms, true);
                }
            }
            BroadcastRoster();
            if (Phase == Phase.AwaitingReady) TryBeginLockstep();
            _joiners.Remove(id);
            Status = $"{peer.Name} {why}.";
            // A plain leave in play shows as the game's own notice ("[P3] ROBIN LEFT", GameNoticeName).
            if (Phase != Phase.Running) Toast.Show(Status);
            else if (!why.StartsWith("left")) Toast.Show($"{peer.Name} {why}. The AI plays their character.");
        }
        else if (_leaveAt >= 0)
        {
            // We left and were only waiting for our last inputs to arrive: the host closing on us is expected.
            Leave();
        }
        else
        {
            if (!UsingUdp) Transport.Disconnect(id);
            LostHost(why);
            return;
        }
        if (!UsingUdp) Transport.Disconnect(id);
    }

    // ------------------------------------------------------------------ lockstep glue

    /// <summary>
    /// Starts lockstep on this PC. A new run starts on frame 0; a drop-in starts on the join frame
    /// <paramref name="startFrame"/>, with the slot → player mapping the session already uses
    /// (<paramref name="playerIndex"/>). <paramref name="enterGame"/> runs on the start frame, after the session clock
    /// is set to <paramref name="timeBase"/> (NaN: <paramref name="enterGame"/> sets it).
    /// </summary>
    private void BeginLockstep(int seed, int delay, bool[] occupied, int startFrame, int[] playerIndex, double timeBase, Action enterGame)
    {
        GameBridge.LockTime();
        Application.runInBackground = true;

        Sync.Reset();
        SpawnTrace.Reset();
        TestHarness.Diverged = false; // this run's state comes from the host's (a save, or a replay of its inputs)
        ResetLoadBarrier();
        // An area log from an earlier run counts frames of that run.
        if (IsHost) _area.Clear("a new run started");
        if (IsHost && !Engine.Running) BattleTurns.SetRule(Settings.OwnTurns);
        if (IsHost && !Engine.Running)
        {
            TeamTiming.SetRule(Settings.TeamTiming);
            TeamTiming.SetBonus(Settings.TeamBonus);
        }
        BattleTurns.Reset();
        TeamTiming.Reset();
        LevelUps.Reset();
        _resyncing = false;
        _soloRestored = false;
        _soloLeavesPending = false;
        _desyncNotifiedFrame = -1;
        Engine.SendInput = BroadcastInput;
        Engine.PollNetwork = Pump;
        Engine.FrameApplied = OnFrameApplied;
        Engine.Failed = reason =>
        {
            SetError("Co-op ended: " + reason);
            if (IsHost)
                foreach (var peer in _peers.Values)
                {
                    var (w, ms) = Protocol.Begin(Msg.Stop);
                    w.Write(reason);
                    Send(peer.Id, ms, true);
                }
            AfterLockstep();
        };
        TestHarness.Attach(Engine);
        Engine.LocalInputFilter = (frame, channel, snap) =>
        {
            if (channel == LocalSlot) snap = AutoJoin(frame, snap);
            if (TestHarness.Filter != null) snap = TestHarness.Filter(frame, channel, snap);
            // Last: a scripted pause press must reach the local pause screen too.
            return LocalPause.Filter(frame, channel, snap);
        };
        Engine.Stalled = OnStalled;
        Engine.LeftSession = OnLeftSession;
        Engine.DelayChanged = (frame, oldD, newD) =>
        {
            Plugin.Log.LogInfo($"[session] f{frame} input delay {oldD} -> {newD}");
            if (!CatchingUp)
                Toast.Show($"Input Delay: {(int)Math.Round(newD * 1000 / 60.0)} ms");
        };
        _lastDelayChangeFrame = -1;
        TimingCompensation.Reset();
        _releaseFrames.Clear();
        _entryFrame = -1;
        _autoJoin = LocalSlot > 0;
        // After a title-screen start the game needs a moment before Join works; a drop-in waits for its load instead.
        _autoJoinFrom = startFrame == 0 ? 240 : startFrame + 1;
        _nextJoinTry = 0;
        _joinTries = 0;
        _reloadSpawn = null;
        WaitingForResync = false;
        ResyncWaiting = false;
        Engine.Start(LocalSlot, IsHost, occupied, delay, seed, startFrame);
        Engine.Hold = HoldFrame;
        if (playerIndex != null)
        {
            Array.Copy(playerIndex, GameBridge.SlotPlayerIndex, GameBridge.SlotPlayerIndex.Length);
            LockstepEngine.RemapPlayers();
        }
        ControllerRouting.RouteLocalDevicesTo(GameBridge.PlayerForSlot(LocalSlot));
        Engine.Schedule(startFrame, () =>
        {
            var slots = new List<int>();
            for (int s = 0; s < occupied.Length; s++) if (occupied[s]) slots.Add(s);
            GameBridge.RegisterSlotPlayers(slots);
            if (!double.IsNaN(timeBase)) GameClock.SetBase(timeBase, startFrame);
            enterGame();
        });
        Phase = Phase.Running;
        _leftTitle = _endingAtTitle = false;
        Status = "Co-op running.";
        SaveBackup.SnapshotSession(startFrame > 0 ? "joined" : "co-op started");
        Toast.Show(startFrame > 0 ? "Joining…" : LocalSlot > 0 ? "Co-op started. Joining the party…" : "Co-op started");
    }

    private void StopLockstep(string reason)
    {
        Engine.Stop(reason);
        AfterLockstep();
        Status = "Co-op ended: " + reason;
    }

    private void AfterLockstep()
    {
        LocalPause.Reset();
        Array.Clear(SlotPaused);
        if (_catchUp != null) { EndCatchUpFastForward(); _catchUp = null; }
        _releaseFrames.Clear();
        _entryFrame = -1;
        ResetAdditiveBarrier("lockstep stopped");
        // A load held at the barrier would never end otherwise.
        if (_heldSeq >= 0)
        {
            Plugin.Log.LogInfo($"[barrier] lockstep stopped while load {_heldSeq} was held: releasing it");
            _heldSeq = -1;
            LoadBarrier.Release();
        }
        GameClock.EndLoadHold();
        GameBridge.UnlockTime();
        DlcGate.Clear();
        BattleTurns.SetRule(false);
        TeamTiming.SetRule(TeamTiming.Modes.Original);
        TeamTiming.SetBonus(false);
        TeamTiming.Reset();
        TimingCompensation.Reset();
        LevelUps.Reset();
        // A guest that re-syncs drops in again by a reload; anyone else plays alone from here.
        if (!_resyncing) ReturnToSolo();
        try { GameBridge.Input?.AutoAssignUnassignedControllers(); } catch { }
        if (InSession) Phase = Phase.Lobby;
        foreach (var peer in _peers.Values)
        {
            peer.Ready = false;
            if (!IsHost || !peer.Pending) continue;
            // A friend still joining (waiting, or catching up) when co-op stopped is simply in the lobby now: the next
            // start takes them like everyone else. Left marked as joining, their input was ignored and that start
            // stood still waiting for it.
            Plugin.Log.LogInfo($"[session] {peer.Name} was still joining: in the lobby now");
            peer.Pending = false;
            peer.Approved = true;
            peer.CatchUp = CatchUpStep.None;
            peer.CatchUpL = -1;
            peer.ForceStage2 = false;
            peer.Resyncing = false;
            peer.LeavingAt = -1;
        }
    }

    // ------------------------------------------------------------------ back to a solo game

    /// <summary>This PC's game was put back to solo since the last run started (devices on P1, other players gone).</summary>
    private bool _soloRestored = true;
    private bool _soloLeavesPending;
    private double _nextSoloTry, _soloLeavesUntil;

    /// <summary>
    /// After lockstep stops, this PC plays alone: all its devices go to the game's P1 (who controls the leader), and
    /// every other co-op player leaves so the party AI takes their character.
    ///
    /// Before, nothing did this. During a session each PC's devices drive its own slot's player, so a guest's pad and
    /// keyboard stayed on P2 after leaving: the leader stood still and the guest drove a follower. A guest's own
    /// scheduled leave didn't run either (its lockstep stops on that same frame, before scheduled actions). And when the
    /// host ended the session, the other players' characters stayed with players that have no devices, standing still
    /// until someone reassigned players. The game can refuse a leave (a battle or a cutscene), so leaves are retried.
    /// </summary>
    private void ReturnToSolo()
    {
        if (_soloRestored) return;
        _soloRestored = true;
        GameBridge.ResetSlotPlayers();
        var first = GameBridge.GamePlayer(0);
        if (first != null) ControllerRouting.RouteLocalDevicesTo(first);
        _soloLeavesPending = true;
        _nextSoloTry = 0;
        _soloLeavesUntil = Now + 600;
        Plugin.Log.LogInfo("[session] back to a solo game: this PC's devices on P1, other players leave");
        SaveBackup.SnapshotSession("co-op ended");
        TrySoloLeaves();
    }

    /// <summary>Makes every co-op player but P1 leave; again every second until the game lets them (or a run starts).</summary>
    private void TrySoloLeaves()
    {
        if (!_soloLeavesPending || Now < _nextSoloTry) return;
        if (Engine.Running || Now > _soloLeavesUntil) { _soloLeavesPending = false; return; }
        _nextSoloTry = Now + 1;
        bool waiting = false;
        for (int i = 1; i < InputOverride.SlotCount; i++)
        {
            try
            {
                var player = GameBridge.GamePlayer(i);
                var cp = player == null ? null : GameBridge.Coop?.GetSinglePlayerPlusPlayer(player);
                if (cp == null || !cp.Playing) continue;
                cp.Leave();
                if (cp.Playing) waiting = true;
                else Plugin.Log.LogInfo($"[session] P{i + 1} left this PC's game; the party AI takes their character");
            }
            catch (Exception e) { waiting = true; Plugin.Log.LogWarning($"[session] P{i + 1} could not leave yet: {e.Message}"); }
        }
        if (!waiting) _soloLeavesPending = false;
    }

    private void BroadcastInput(int frame, int slot, InputSnapshot input, InputSnapshot system)
    {
        if (IsHost)
            foreach (var peer in _peers.Values) SendInputTo(peer.Id, frame, slot, input, system);
        else
            SendInputTo(HostId, frame, slot, input, null);
    }

    private void SendInputTo(ulong to, int frame, int slot, InputSnapshot input, InputSnapshot system)
    {
        var (w, ms) = Protocol.Begin(Msg.Input);
        w.Write(frame);
        w.Write((byte)slot);
        w.Write(system != null);
        input.Write(w);
        system?.Write(w);
        Send(to, ms, true);
    }

    private static void ReadInput(BinaryReader r, out int frame, out int slot, out InputSnapshot input, out InputSnapshot system)
    {
        frame = r.ReadInt32();
        slot = r.ReadByte();
        bool hasSystem = r.ReadBoolean();
        input = InputSnapshot.Read(r);
        system = hasSystem ? InputSnapshot.Read(r) : null;
    }

    private void OnFrameApplied(int frame)
    {
        CombatTrace.OnFrame(frame);
        BattleTurns.OnFrame(frame);
        TeamTiming.OnFrame(frame);
        if (_catchUp != null && frame == _catchUp.L) CatchUpEntry(frame);
        if (frame == _entryFrame)
        {
            _entryFrame = -1;
            bool saved = AreaLog.SaveAtEntry(frame, IsHost, IsHost ? _area : null, Engine);
            if (IsHost && _dropIn == DropInStep.Saving && frame == _dropInSaveFrame) _dropInSlot = saved ? _area.SaveSlot : -1;
        }
        if (IsHost) _area.OnFrame(frame, InputOverride.Current);
        var snap = Sync.OnFrame(frame);
        if (snap != null && IsHost && _area.L >= 0 && frame >= _area.L) _area.Snapshots.Add(snap);
        if (snap != null)
        {
            TestHarness.OnSnapshot(snap);
            SessionLogs.Snapshot(snap);
            if (IsHost)
                foreach (var peer in _peers.Values)
                {
                    var (w, ms) = Protocol.Begin(Msg.Snapshot);
                    snap.Write(w);
                    Send(peer.Id, ms, true);
                }
        }
        if (_catchUp != null && Sync.Desynced)
        {
            // The replay doesn't reproduce the live game: give up on catching up, the host reloads in place instead.
            Plugin.Log.LogWarning($"[catchup] f{frame} replay diverged: {Sync.LastDesyncReason}");
            var (w, ms) = Protocol.Begin(Msg.CatchUpFailed);
            w.Write(Sync.LastDesyncReason ?? "");
            Send(HostId, ms, true);
            if (Rejoining) { RejoinFallBack("out of sync while joining"); return; }
            StopLockstep("out of sync while joining");
            WaitingForResync = true;
            Status = "Reloading to join…";
            return;
        }
        if (Sync.Desynced && _desyncNotifiedFrame < 0 && !(TestHarness.TryArg("noresync", out _) && !IsHost))
        {
            _desyncNotifiedFrame = frame;
            if (!IsHost && !_resyncing)
            {
                // Recover: leave on a frame the host picks, then drop in again with a reload in place (Stage 2).
                _resyncing = true;
                Plugin.Log.LogWarning($"[resync] f{frame} this PC diverged ({Sync.LastDesyncReason}); asking the host to re-sync");
                SaveBackup.SnapshotSession("desync");
                var (w, ms) = Protocol.Begin(Msg.ResyncRequest);
                w.Write(Sync.LastDesyncReason ?? "");
                w.Write(frame);
                Send(HostId, ms, true);
                Status = "Out of sync. Reloading to rejoin…";
                Toast.Show("Your game got out of sync. Re-syncing…");
            }
            else SetError("Out of sync: " + Sync.LastDesyncReason);
        }
        TestHarness.OnFrame(frame);
    }

    // ------------------------------------------------------------------ loading barrier

    private int _loadSeq;                 // level loads that reached their end during this lockstep run
    private int _heldSeq = -1;            // load whose end is held locally, waiting for the release frame
    private int _heldSince;
    private readonly Dictionary<int, Dictionary<int, int>> _loadReports = new(); // host: seq → slot → frame

    /// <summary>A level load is ending sooner than it was released for.</summary>
    public int LoadBarrierLateReleases { get; private set; }

    /// <summary>1-based sequence of the active (or next) level load barrier during lockstep.</summary>
    public int CurrentLoadSeq => _heldSeq >= 0 ? _loadSeq : _loadSeq + 1;

    // ------------------------------------------------------------------ level-up barrier

    private int _levelUpSeq;
    private readonly Dictionary<int, Dictionary<int, int>> _levelUpReports = new(); // host: seq → slot → frame

    /// <summary>
    /// Called when this PC has the level-up scene and its start (<c>DoLevelUp</c>) is held (<see cref="LevelUps"/>). Like a
    /// level load's end: the host collects the frame each PC got there and picks a release frame; a replaying joiner
    /// gets the release frames from the area log.
    /// </summary>
    public void HoldLevelUp(int frame)
    {
        int seq = ++_levelUpSeq;
        Plugin.Log.LogInfo($"[levelup] f{frame} level-up {seq}: the scene is here, start held");
        if (_catchUp != null) return;
        if (IsHost) ReportLevelUp(LocalSlot, seq, frame);
        else
        {
            var (w, ms) = Protocol.Begin(Msg.LevelUpReady);
            w.Write(seq);
            w.Write(frame);
            Send(HostId, ms, true);
        }
    }

    private void ReportLevelUp(int slot, int seq, int frame)
    {
        if (!_levelUpReports.TryGetValue(seq, out var bySlot)) _levelUpReports[seq] = bySlot = new Dictionary<int, int>();
        bySlot[slot] = frame;
        TryReleaseLevelUp();
    }

    /// <summary>Host: once every PC in the session has the level-up scene, every PC starts the level-up on one frame.</summary>
    private void TryReleaseLevelUp()
    {
        if (!Engine.Running || _levelUpReports.Count == 0) return;
        int now = Engine.AppliedFrame;
        foreach (int seq in _levelUpReports.Keys.OrderBy(k => k).ToList())
        {
            var bySlot = _levelUpReports[seq];
            for (int s = 0; s < InputOverride.SlotCount; s++)
                if (Engine.InSessionAt(s, now) && !bySlot.ContainsKey(s)) return;
            int release = now + Engine.Delay + 3; // as a level load's release (TryReleaseLoad)
            Plugin.Log.LogInfo($"[levelup] level-up {seq}: scene at {string.Join(", ", bySlot.OrderBy(kv => kv.Key).Select(kv => $"P{kv.Key + 1} f{kv.Value}"))}; start at f{release}");
            foreach (var peer in _peers.Values.Where(p => !p.Pending || p.CatchUp == CatchUpStep.Running))
            {
                var (w, ms) = Protocol.Begin(Msg.LevelUpRelease);
                w.Write(seq);
                w.Write(release);
                Send(peer.Id, ms, true);
            }
            _levelUpReports.Remove(seq);
            _area.LogLevelUp(release);
            ScheduleLevelUpRelease(release);
        }
    }

    private void ScheduleLevelUpRelease(int frame)
    {
        if (!Engine.Running) return;
        if (frame < Engine.Frame) Plugin.Log.LogError($"[levelup] start frame {frame} already passed (now f{Engine.Frame})");
        Engine.Schedule(frame, () => LevelUps.Release(frame));
    }

    private void ResetLoadBarrier()
    {
        _levelUpSeq = 0;
        _levelUpReports.Clear();
        _loadSeq = 0;
        _heldSeq = -1;
        _loadReports.Clear();
        GameClock.EndLoadHold();
        ResetAdditiveBarrier("a new run started");
    }

    /// <summary>
    /// Called from <c>LevelManager.EndCurrentLevelLoading</c> during lockstep. Returns true if the call is held: it
    /// runs later, on a release frame the host picks, identical on every PC.
    /// </summary>
    public bool HoldLevelLoadEnd()
    {
        if (!Engine.Running) return false;
        int seq = ++_loadSeq;
        int frame = Engine.AppliedFrame;
        _heldSeq = seq;
        _heldSince = frame;
        Plugin.Log.LogInfo($"[barrier] load {seq} reached its end at f{frame}, held");
        GameClock.HoldForLoad();
        if (_catchUp != null)
        {
            // Catching up: the session released this load long ago; its release frame is already scheduled here.
            if (!_catchUp.Held && seq == _catchUp.Seq)
            {
                _catchUp.Held = true;
                Plugin.Log.LogInfo($"[catchup] area entry save loaded in {Now - _catchUp.Since:F1} s; replaying from f{_catchUp.L}");
            }
            return true;
        }
        if (IsHost) ReportLoaded(LocalSlot, seq, frame);
        else
        {
            var (w, ms) = Protocol.Begin(Msg.Loaded);
            w.Write(seq);
            w.Write(frame);
            Send(HostId, ms, true);
        }
        return true;
    }

    /// <summary>Host: a PC (possibly the host) reached the end of load <paramref name="seq"/> at <paramref name="frame"/>.</summary>
    private void ReportLoaded(int slot, int seq, int frame)
    {
        if (!_loadReports.TryGetValue(seq, out var bySlot)) _loadReports[seq] = bySlot = new Dictionary<int, int>();
        bySlot[slot] = frame;
        TryReleaseLoad();
    }

    /// <summary>Host: once every PC in the session reached the end of the load, schedule its release everywhere.</summary>
    private void TryReleaseLoad()
    {
        if (!Engine.Running || _loadReports.Count == 0) return;
        int now = Engine.AppliedFrame;
        foreach (int seq in _loadReports.Keys.OrderBy(k => k).ToList())
        {
            var bySlot = _loadReports[seq];
            bool all = true;
            for (int s = 0; s < InputOverride.SlotCount; s++)
                if (Engine.InSessionAt(s, now) && !bySlot.ContainsKey(s)) { all = false; break; }
            if (!all) return;
            // Guests can run at most Delay + 1 frames ahead of the host's applied frame (they need its system input),
            // and they receive this message before any input that would take them past the release frame.
            int release = now + Engine.Delay + 3;
            double timeBase = GameClock.BaseIn(release - now);
            Plugin.Log.LogInfo($"[barrier] load {seq}: reached at {string.Join(", ", bySlot.OrderBy(kv => kv.Key).Select(kv => $"P{kv.Key + 1} f{kv.Value}"))}; release at f{release}");
            foreach (var peer in _peers.Values.Where(p => !p.Pending || p.CatchUp == CatchUpStep.Running))
            {
                var (w, ms) = Protocol.Begin(Msg.LoadRelease);
                w.Write(seq);
                w.Write(release);
                w.Write(timeBase);
                Send(peer.Id, ms, true);
            }
            _loadReports.Remove(seq);
            ScheduleLoadRelease(seq, release, timeBase);
            BeginDropInAtEntry(release);
        }
    }

    /// <summary>(load sequence, release frame) whenever a load's release is scheduled on this PC.</summary>
    public static event Action<int, int> LoadReleaseScheduled;

    /// <summary>
    /// Optional: (load sequence, clock base the host picked) → the clock base to use. A run that replays another
    /// run's inputs adopts that run's clock at the area entry (spike B; Stage 3's joiner does the same).
    /// </summary>
    public static Func<int, double, double> ReleaseClock;

    /// <summary>
    /// Load <paramref name="seq"/> ends on <paramref name="frame"/> on every PC, and every PC's game clock reads
    /// <paramref name="timeBase"/> from that frame on.
    /// </summary>
    private void ScheduleLoadRelease(int seq, int frame, double timeBase)
    {
        if (!Engine.Running) return;
        if (ReleaseClock != null) timeBase = ReleaseClock(seq, timeBase);
        LoadReleaseScheduled?.Invoke(seq, frame);
        _releaseFrames[frame] = seq;
        if (frame < Engine.Frame)
        {
            LoadBarrierLateReleases++;
            Plugin.Log.LogError($"[barrier] load {seq}: release frame {frame} already passed (now f{Engine.Frame})");
        }
        // The frame before: line up the physics phase on every PC (GameClock.AlignPhysicsPhase).
        if (frame - 1 >= Engine.Frame) Engine.Schedule(frame - 1, GameClock.AlignPhysicsPhase);
        Engine.Schedule(frame, () =>
        {
            if (_heldSeq != seq)
            {
                Plugin.Log.LogError($"[barrier] load {seq}: release at f{frame} but this PC holds load {_heldSeq}");
                return;
            }
            _heldSeq = -1;
            _releaseFrames.Remove(frame);
            Plugin.Log.LogInfo($"[barrier] load {seq} released at f{frame} (held {frame - _heldSince} frames)");
            GameClock.SetBase(timeBase, frame + Engine.RngFrameOffset);
            GameClock.EndLoadHold();
            SpawnTrace.Reset();
            LoadBarrier.Release();
            // Every PC autosaves at the end of this frame: a later joiner can catch up from here (Stage 3).
            _entryFrame = frame;
            if (IsHost) _area.OnLoadReleased(seq, frame, timeBase, Engine.Delay);
            if (_reloadSpawn != null)
            {
                // The game re-forms the followers around the leader as the level starts; put them back after it.
                var spawn = _reloadSpawn;
                _reloadSpawn = null;
                GameBridge.ClearBattleLeftovers(frame);
                Engine.Schedule(frame + 2, () => Plugin.Log.LogInfo($"[dropin] f{frame + 2} restored positions: {GameBridge.RestoreParty(spawn)}"));
            }
        });
    }

    // ------------------------------------------------------------------ drop-out

    /// <summary>
    /// Slot leaves on <paramref name="frame"/> on this peer (every peer does the same). <paramref name="fromInput"/>:
    /// the leave comes from synced input (the pause menu), which a Stage 3 replay reproduces by itself; any other
    /// leave goes into the area log for joiners to replay.
    /// </summary>
    private void ApplySlotLeave(int slot, int frame, bool fromInput = false)
    {
        if (slot <= 0 || !Engine.Running) return;
        if (IsHost && !fromInput) _area.LogRoster(frame, slot, false);
        Engine.SetLeaveFrame(slot, frame);
        Engine.Schedule(frame, () => { GameBridge.MakeLeave(slot); SlotPaused[slot] = false; });
        Plugin.Log.LogInfo($"[session] slot {slot} leaves at frame {frame}");
    }

    /// <summary>
    /// "Leave session" chosen in the (synced) pause menu: runs on every peer on the same frame. The leaving player's
    /// inputs already sent up to frame + Delay are still used; from the frame after, the slot is empty everywhere.
    /// </summary>
    public void LeaveSlotDeterministic(int slot)
    {
        if (Phase != Phase.Running || slot <= 0) return;
        int frame = Engine.AppliedFrame + Engine.Delay + 1;
        ApplySlotLeave(slot, frame, fromInput: true);
        if (IsHost)
        {
            var peer = _peers.Values.FirstOrDefault(p => p.Slot == slot);
            if (peer != null) peer.LeavingAt = frame;
        }
    }

    // ------------------------------------------------------------------ Stage 1: co-op from the host's own game

    private bool _hadGuests, _resyncing;
    private double _lastUpdate;
    private double _nextAutoOpen;

    /// <summary>Open on Start: a lobby opens once the game has started, no hosting step. Once per game start.</summary>
    private bool _openedOnStart;

    private void AutoOpen()
    {
        if (_openedOnStart || UsingUdp || !Settings.OpenOnStart) return;
        if (InSession) { _openedOnStart = true; return; } // the player hosted or joined first
        if (Now < _nextAutoOpen || !GameBridge.Booted) return;
        _nextAutoOpen = Now + 15; // Steam unavailable or a failed lobby: try again later, not every frame
        Plugin.Log.LogInfo("[session] open on start: opening a lobby");
        Host();
        if (InSession) _openedOnStart = true;
    }

    // ------------------------------------------------------------------ reconnecting (guest)

    /// <summary>Guest: the host takes players back in a game in progress (its Rejoin setting isn't Off).</summary>
    private bool _hostTakesBack;

    /// <summary>Seconds a guest keeps trying to reconnect after losing the host.</summary>
    private const double ReconnectS = 60;
    private double _reconnectUntil = -1, _nextReconnect;
    private ulong _reconnectLobby, _reconnectHost;
    private bool _reconnectUdp;
    private string _reconnectName;

    /// <summary>
    /// Guest: the connection to the host is gone (not a leave or an end). This PC plays on alone, and, if the host
    /// takes players back, tries to rejoin the same lobby for a minute; the host then lets it in like any joiner, by
    /// the same reload, so nobody has to go to the title screen to regroup.
    /// </summary>
    private void LostHost(string why)
    {
        bool retry = Role == Role.Guest && _hostTakesBack && _closeAt < 0 && Now - _endedAt > 60;
        _reconnectUdp = UsingUdp;
        _reconnectLobby = LobbyId;
        _reconnectHost = HostId;
        _reconnectName = SlotName[0];
        Plugin.Log.LogWarning($"[session] lost the host ({why}){(retry ? $"; reconnecting for {ReconnectS:F0} s" : "")}");
        if (Engine.Running) StopLockstep("lost the host");
        if (!UsingUdp && LobbyId != 0) SteamApi.LeaveLobby(LobbyId);
        Reset();
        if (!retry) { SetError($"Lost connection to the host ({why})"); return; }
        _reconnectUntil = Now + ReconnectS;
        _nextReconnect = Now + 3;
        Status = $"Lost connection to {_reconnectName ?? "the host"}. Reconnecting…";
        Toast.Show(Status);
    }

    private void TryReconnect()
    {
        if (_reconnectUntil < 0) return;
        if (InSession)
        {
            // An attempt the host hasn't answered (it was still dropping us, or the lobby is gone): give it up and try again.
            if (Role != Role.Guest || Phase != Phase.Connecting || Now < _nextReconnect) return;
            Plugin.Log.LogInfo("[session] no answer from the host yet");
            if (!UsingUdp && LobbyId != 0) SteamApi.LeaveLobby(LobbyId);
            Reset();
        }
        if (Now > _reconnectUntil) { StopReconnecting($"Couldn't reconnect to {_reconnectName ?? "the host"}"); return; }
        if (Now < _nextReconnect || !GameBridge.Booted || GameBridge.LoadingLevel) return;
        _nextReconnect = Now + 5;
        Plugin.Log.LogInfo("[session] trying to reconnect to the host");
        if (_reconnectUdp) JoinUdp((ushort)_reconnectHost);
        else JoinLobby(_reconnectLobby, _reconnectName);
    }

    private void StopReconnecting(string toast)
    {
        if (_reconnectUntil < 0) return;
        _reconnectUntil = -1;
        if (toast == null) return;
        Plugin.Log.LogInfo($"[session] {toast}");
        Toast.Show(toast);
    }

    /// <summary>The host plays its own game (not the title screen) with no lockstep running.</summary>
    private bool HostInGameplay => IsHost && Phase == Phase.Lobby && GameBridge.Booted && !GameBridge.AtTitleScreen
        && !GameBridge.LoadingLevel && GameBridge.Party?.Leader != null;

    /// <summary>
    /// Host. Solo to co-op: a friend connected while the host plays its own game, so lockstep starts right there with
    /// the host alone, and the friend is queued like any joiner (drops in at the next saveable moment by a reload in
    /// place). Co-op to solo: the last guest left, so lockstep stops and the host keeps playing; the lobby stays open.
    /// </summary>
    private void UpdateSoloCoop()
    {
        if (!IsHost || _closeAt >= 0) return; // ended: closing, not starting again
        // Wait for a few round trips: the first reply after connecting can be very slow (1630 ms on 2026-11-15), and
        // the input delay picked from it stays for the whole session.
        if (HostInGameplay && _peers.Count > 0 && ActionTable.Ready && _peers.Values.All(PingSettled))
            StartFromGameplay();
        if (Phase != Phase.Running) { _hadGuests = false; return; }
        if (_peers.Count > 0) _hadGuests = true;
        else if (_hadGuests) BackToSolo();
    }

    private void StartFromGameplay()
    {
        int seed = TestHarness.TryArg("seed", out var fixedSeed) ? int.Parse(fixedSeed) : new System.Random().Next();
        int delay = ConfiguredDelay > 0 ? ConfiguredDelay : AutoDelay();
        var occupied = new bool[InputOverride.SlotCount];
        occupied[0] = true;
        string names = string.Join(", ", _peers.Values.Select(p => p.Name));
        Plugin.Log.LogInfo($"[session] co-op starts from the host's game ({names} joining, delay {delay})");
        BeginLockstep(seed, delay, occupied, 0, null, NextClockBase(Array.Empty<Peer>()), () => { });
        foreach (var peer in _peers.Values)
        {
            peer.Pending = true;
            peer.Ready = false;
            ApplyJoinMode(peer);
            SendWelcome(peer);
        }
        BroadcastRoster();
        var asking = _peers.Values.Where(p => !p.Approved).Select(p => p.Name).ToList();
        if (asking.Count == 0) { Toast.Show($"{PlayerNames.With(_peers.Values.Select(p => p.Name).ToList(), "is", "are")} joining"); return; }
        string ask = $"{PlayerNames.With(asking, "wants", "want")} to join. Pause to let them in.";
        // Two long names don't fit a toast: count them instead (the pause screen names each one).
        Toast.Show(ask.Length <= Toast.MaxChars ? ask : $"{(asking.Count == 2 ? "Two" : asking.Count.ToString())} friends want to join. Pause to let them in.");
    }

    private void BackToSolo()
    {
        _hadGuests = false;
        StopLockstep("everyone left");
        Status = "Playing solo. Friends can still join.";
        Toast.Show("Everyone left. Friends can still join.");
        Plugin.Log.LogInfo("[session] back to solo");
    }

    /// <summary>Host: a guest that re-syncs reached its leave frame. It stays connected and drops in again by a reload.</summary>
    private void RequeueResynced(Peer peer)
    {
        peer.Resyncing = false;
        peer.LeavingAt = -1;
        peer.Pending = true;
        peer.Approved = true;
        peer.Ready = false;
        peer.CatchUp = CatchUpStep.None;
        peer.LastInputFrame = -1;
        // A rejoin is a new attempt: a friend who first came in by a reload in place (Approval or Auto set ForceStage2)
        // rejoins by replay like everyone else. Kept, it sent them to the next area entry and a reload for everyone.
        peer.ForceStage2 = false;
        // Rejoin by replaying the area log (Stage 3) when there is one: right away, even mid-battle. Otherwise reload in
        // place (Stage 2) at the next moment the game allows saving. A cause that reproduces in the replay makes the
        // replay diverge (CatchUpFailed: reload); one that keeps coming back live is capped by ResyncLimit. (A "same
        // point again" rule was dropped: a guest merges well past its divergence, so it could never apply.)
        if (Settings.Rejoin == Settings.RejoinModes.Off)
        {
            Plugin.Log.LogInfo($"[resync] {peer.Name} left the run at f{Engine.AppliedFrame}; rejoin is off");
            var (w, ms) = Protocol.Begin(Msg.Reject);
            w.Write("your game went out of sync. Regroup at the title screen.");
            Send(peer.Id, ms, true);
            DropPeer(peer.Id, "went out of sync");
            return;
        }
        // The same test the catch-up start makes (UpdateCatchUpHost), so the log says what will happen.
        bool replay = WantsCatchUp(peer);
        if (!replay) NeedsReload(peer);
        string why = !CatchUpEnabled ? "replay off" : NarrowsDlc(peer) ? "it would narrow the session's DLC" : _area.InvalidReason;
        string how = replay ? $"by replay from f{_area.L}" : $"with a reload ({why})";
        Plugin.Log.LogInfo($"[resync] {peer.Name} left the run at f{Engine.AppliedFrame}; rejoins {how}");
    }

    // ------------------------------------------------------------------ Stage 1: characters

    // The character each guest (by Steam id) last played is kept per save slot in CharacterMemory, across game starts.
    private bool _swapTestDone;

    /// <summary>
    /// Host, every frame of a run: when a guest begins playing (the game hands it the next free character), give it
    /// back the character it last played in this save (this run or an earlier one), if that one is free. Every PC reassigns on the same frame
    /// (<see cref="Msg.AssignCharacter"/>), joiners still replaying included, and the area log records it for later
    /// joiners. (It used to invalidate the log: a guest that re-synced by replay got its character back on merging,
    /// so a second re-sync or drop-in in that area always waited for a reload; the sweep of 2026-11-16.)
    /// </summary>
    private void UpdateCharacters()
    {
        if (!IsHost || Phase != Phase.Running) return;
        // Test: at this frame, act as if every guest had just begun playing and had last played the last party member.
        if (TestHarness.TryArg("swapat", out var swapAt) && Engine.AppliedFrame >= int.Parse(swapAt) && !_swapTestDone)
        {
            _swapTestDone = true;
            Plugin.Log.LogInfo($"[test] f{Engine.AppliedFrame} forcing a character check for every guest");
            foreach (var peer in _peers.Values.Where(p => !p.Pending))
            {
                peer.CharacterChecked = false;
                CharacterMemory.Set(GameBridge.LoadedSlot, peer.Id, GameBridge.LastPartyCharacter());
            }
        }
        int saveSlot = GameBridge.LoadedSlot;
        foreach (var peer in _peers.Values)
        {
            if (peer.Pending || peer.LeavingAt >= 0) continue;
            if (!GameBridge.IsPlaying(peer.Slot)) { peer.CharacterChecked = false; continue; }
            string now = GameBridge.CharacterOf(peer.Slot);
            if (string.IsNullOrEmpty(now)) continue;
            if (!peer.CharacterChecked)
            {
                peer.CharacterChecked = true;
                if (TestHarness.TryArg("rememberchar", out var test) && CharacterMemory.Get(saveSlot, peer.Id) == null)
                    CharacterMemory.Set(saveSlot, peer.Id, test == "last" ? GameBridge.LastPartyCharacter() : test);
                string before = CharacterMemory.Get(saveSlot, peer.Id);
                if (!string.IsNullOrEmpty(before) && before != now
                    && GameBridge.CanAssignCharacter(peer.Slot, before))
                {
                    int at = FirstSafeFrame;
                    Plugin.Log.LogInfo($"[characters] {peer.Name} played {before} last in slot {saveSlot} (has {now}): giving it back at f{at}");
                    foreach (var other in _peers.Values)
                    {
                        // Joiners whose CatchUp went out already; earlier ones get it from the log.
                        if (other.Pending && other.CatchUp != CatchUpStep.Running) continue;
                        var (w, ms) = Protocol.Begin(Msg.AssignCharacter);
                        w.Write(at);
                        w.Write((byte)peer.Slot);
                        w.Write(before);
                        Send(other.Id, ms, true);
                    }
                    int slot = peer.Slot;
                    Engine.Schedule(at, () => GameBridge.AssignCharacter(slot, before));
                    _area.LogCharacter(at, slot, before);
                    continue; // remembered again once the swap shows
                }
            }
            CharacterMemory.Set(saveSlot, peer.Id, now);
        }
    }

    // ------------------------------------------------------------------ local pause screen

    /// <summary>This PC's local pause screen opened or closed: tell the others (display only).</summary>
    public void SetLocalPaused(bool paused)
    {
        if (Phase != Phase.Running) return;
        SlotPaused[LocalSlot] = paused;
        if (IsHost) { foreach (var peer in _peers.Values) SendPauseStatus(peer.Id, LocalSlot, paused); }
        else SendPauseStatus(HostId, LocalSlot, paused);
    }

    private void OnPauseStatus(int slot, bool paused)
    {
        if (slot < 0 || slot >= InputOverride.SlotCount || SlotPaused[slot] == paused) return;
        SlotPaused[slot] = paused;
        Plugin.Log.LogInfo($"[localpause] f{Engine.AppliedFrame} P{slot + 1} {(paused ? "paused" : "resumed")} on their PC");
        if (IsHost)
            foreach (var peer in _peers.Values)
                if (peer.Slot != slot) SendPauseStatus(peer.Id, slot, paused);
    }

    private void SendPauseStatus(ulong to, int slot, bool paused)
    {
        var (w, ms) = Protocol.Begin(Msg.PauseStatus);
        w.Write((byte)slot);
        w.Write(paused);
        Send(to, ms, true);
    }

    /// <summary>This PC's device kind (Assign Players found it): tell the others when it changes (display only).</summary>
    public void SetLocalDevice(byte kind)
    {
        if (Phase != Phase.Running || SlotDevice[LocalSlot] == kind) return;
        SlotDevice[LocalSlot] = kind;
        Plugin.Log.LogInfo($"[assign] this PC's device: {(AssignPlayersSession.DeviceKind)kind}");
        if (IsHost) { foreach (var peer in _peers.Values) SendDevice(peer.Id, LocalSlot, kind); }
        else SendDevice(HostId, LocalSlot, kind);
    }

    private void OnDevice(int slot, byte kind)
    {
        if (slot < 0 || slot >= InputOverride.SlotCount || SlotDevice[slot] == kind) return;
        SlotDevice[slot] = kind;
        Plugin.Log.LogInfo($"[assign] P{slot + 1}'s device: {(AssignPlayersSession.DeviceKind)kind}");
        if (IsHost)
            foreach (var peer in _peers.Values)
                if (peer.Slot != slot) SendDevice(peer.Id, slot, kind);
    }

    private void SendDevice(ulong to, int slot, byte kind)
    {
        var (w, ms) = Protocol.Begin(Msg.DeviceKind);
        w.Write((byte)slot);
        w.Write(kind);
        Send(to, ms, true);
    }

    /// <summary>
    /// The first frame the host can schedule for every PC: no guest has run it when the message arrives. A guest
    /// can't be past the frames whose System input the host has sent (up to AppliedFrame + Delay + 1), and reliable
    /// ordering delivers the message before anything the host sends later.
    /// </summary>
    private int FirstSafeFrame => Engine.AppliedFrame + Engine.MaxPendingDelay + 2;

    /// <summary>Guest: "Leave session" in the local pause screen. The host picks the frame (deterministic for everyone).</summary>
    public void RequestLeave()
    {
        if (IsHost || Phase != Phase.Running) return;
        Plugin.Log.LogInfo($"[localpause] f{Engine.AppliedFrame} asking the host to leave");
        var (w, ms) = Protocol.Begin(Msg.LeaveRequest);
        Send(HostId, ms, true);
    }

    /// <summary>Host: a guest asked to leave. Same as a drop-out, on a frame every PC can still schedule.</summary>
    private void LeaveScheduled(Peer peer)
    {
        if (peer.LeavingAt >= 0 || !Engine.Occupied[peer.Slot]) return;
        int frame = Math.Max(FirstSafeFrame, peer.LastInputFrame + 1);
        peer.LeavingAt = frame;
        ApplySlotLeave(peer.Slot, frame);
        foreach (var other in _peers.Values)
        {
            var (w, ms) = Protocol.Begin(Msg.SlotLeft);
            w.Write(peer.Slot);
            w.Write(frame);
            Send(other.Id, ms, true);
        }
    }

    /// <summary>
    /// Host, from its pause screen in a battle: take over the current turn, or pass it to the next player
    /// (<see cref="BattleTurns.Apply"/>), on a frame every PC can still schedule.
    /// </summary>
    public void TurnCommand(byte cmd)
    {
        if (!IsHost || Phase != Phase.Running) return;
        int frame = FirstSafeFrame;
        Plugin.Log.LogInfo($"[localpause] f{Engine.AppliedFrame} turn command {cmd} at f{frame}");
        // Joiners replaying a catch-up get it live; later ones (and rejoins) replay it from the area log.
        foreach (var peer in _peers.Values.Where(p => !p.Pending || p.CatchUp == CatchUpStep.Running))
        {
            var (w, ms) = Protocol.Begin(Msg.TurnCommand);
            w.Write(frame);
            w.Write(cmd);
            Send(peer.Id, ms, true);
        }
        _area.LogTurn(frame, cmd);
        Engine.Schedule(frame, () => BattleTurns.Apply(cmd, frame));
    }

    /// <summary>Host: removes a player from co-op. Their character goes back to the party AI; they keep playing solo.</summary>
    public void RemovePlayer(int slot)
    {
        if (!IsHost || Phase != Phase.Running || slot <= 0) return;
        var peer = _peers.Values.FirstOrDefault(p => p.Slot == slot && !p.Pending);
        if (peer == null) return;
        Plugin.Log.LogInfo($"[localpause] f{Engine.AppliedFrame} removing P{slot + 1}");
        var (w, ms) = Protocol.Begin(Msg.Removed);
        Send(peer.Id, ms, true);
        LeaveScheduled(peer);
    }

    /// <summary>Host: "End session" in the local pause screen. Every PC stops lockstep on the same frame.</summary>
    public void EndSessionScheduled(string reason)
    {
        if (!IsHost || Phase != Phase.Running) return;
        int frame = FirstSafeFrame;
        Plugin.Log.LogInfo($"[localpause] ending the session at f{frame}");
        foreach (var peer in _peers.Values)
        {
            if (peer.Pending)
            {
                // Not in the live run yet: nothing to keep in step with.
                var (ws, mss) = Protocol.Begin(Msg.Stop);
                ws.Write(reason);
                Send(peer.Id, mss, true);
                continue;
            }
            var (w, ms) = Protocol.Begin(Msg.EndAt);
            w.Write(frame);
            w.Write(reason);
            Send(peer.Id, ms, true);
        }
        Engine.EndAt(frame, () => EndSessionDeterministic(reason));
    }

    /// <summary>Our own slot reached its leave frame: keep playing solo from here.</summary>
    private void OnLeftSession()
    {
        if (_resyncing)
        {
            // Not leaving: the host puts us back in the queue and we drop in again with its next autosave.
            AfterLockstep();
            GameBridge.ClearMenusAndPause();
            WaitingForResync = true;
            ResyncWaiting = true;
            Status = "Waiting for the host's save to rejoin…";
            Plugin.Log.LogInfo("[resync] left the run; waiting to drop in again");
            return;
        }
        Toast.Show("You left co-op but may continue playing");
        AfterLockstep();
        // Our input up to the leave frame may still be on its way: disconnecting now would drop it, and the others
        // would wait for it until the host gives up on us.
        _leaveAt = Now + CloseDelay;
    }

    /// <summary>Silence after which the host drops a guest that holds up the simulation.</summary>
    public const int SilentPeerDropMs = 2000;
    /// <summary>Guest: no input from the host for this long means the host is gone (it drops a silent guest after 2 s).</summary>
    public const int HostSilentMs = 10000;

    /// <summary>
    /// The engine is waiting for input. Host: drop a missing guest at once if the transport reports the connection
    /// lost, otherwise after <see cref="SilentPeerDropMs"/> of silence; the others continue without them.
    /// Guest: stop at once if the connection to the host is lost, otherwise after <see cref="HostSilentMs"/>.
    /// </summary>
    private void OnStalled(List<int> missing, long waitedMs)
    {
        if (!IsHost)
        {
            if (Transport != null && Transport.IsLost(HostId)) LostHost("connection lost");
            else if (waitedMs >= HostSilentMs) LostHost($"no input for {waitedMs / 1000} s");
            return;
        }
        foreach (int slot in missing)
        {
            var peer = _peers.Values.FirstOrDefault(p => p.Slot == slot && !p.Pending);
            if (peer == null) continue;
            bool lost = Transport != null && Transport.IsLost(peer.Id);
            if (lost || waitedMs >= SilentPeerDropMs)
            {
                Plugin.Log.LogInfo($"[session] dropping slot {slot} after {waitedMs} ms ({(lost ? "connection lost" : "silent")})");
                DropPeer(peer.Id, "lost connection");
            }
        }
    }

    // ------------------------------------------------------------------ drop-in

    /// <summary>
    /// Host, every frame. Drop-in without the title screen, while lockstep keeps running:
    /// <list type="number">
    /// <item>Once the game has allowed saving for half a second, every PC in the session autosaves on an agreed frame.</item>
    /// <item>The host sends its save folder to the joiners, who load it into their mirror and report ready.</item>
    /// <item>The host picks a join frame a few frames ahead and sends it, with where the party stands now, to
    /// everyone. Joiners start their lockstep run on that frame, with the inputs the host has buffered for it.</item>
    /// <item>On the join frame every PC, joiners included, loads the autosave in place behind the game's fade, the
    /// leader spawning where it stood. The loading barrier ends the load on one frame everywhere, and two frames
    /// later every party member is put back on its own position.</item>
    /// </list>
    /// Progress made between the autosave and the join frame (a second or two) is undone, except positions.
    /// </summary>
    private void UpdateDropIn()
    {
        if (!IsHost) return;
        if (Phase != Phase.Running) { _dropIn = DropInStep.None; _joiners.Clear(); _saveableFrames = 0; _lastBattleFrame = int.MinValue / 2; return; }
        _joiners.RemoveAll(id => !_peers.ContainsKey(id));
        if (GameBridge.InBattle || GameBridge.InLevelUp || GameBridge.PartyWiped) _lastBattleFrame = Engine.AppliedFrame;
        if (_return != null) return;
        switch (_dropIn)
        {
            case DropInStep.None:
            {
                // Started at the next area entry (BeginDropInAtEntry), not here. Test scripts that walk inside one area
                // keep the old trigger (--sosonline-dropinanywhere): a fresh autosave once the game allows saving.
                if (!TestHarness.TryArg("dropinanywhere", out _) || !HasStage2Pending) { _saveableFrames = 0; return; }
                bool settled = Engine.AppliedFrame - _lastBattleFrame >= BattleSettleFrames;
                _saveableFrames = GameBridge.CanDropInNow && settled ? _saveableFrames + 1 : 0;
                if (_saveableFrames < 30) return;
                _saveableFrames = 0;
                foreach (var p in _peers.Values.Where(p => p.Pending && p.CatchUp != CatchUpStep.None).ToList()) CancelCatchUp(p, "a reload in place is starting");
                _joiners.Clear();
                _joiners.AddRange(_peers.Values.Where(Stage2Ready).Select(p => p.Id));
                if (_joiners.Count == 0) return;
                _dropInSaveFrame = Engine.AppliedFrame + Engine.Delay + 3;
                _dropInSlot = -1;
                var joining = _joiners.Select(id => _peers[id].Name).ToList();
                string names = PlayerNames.List(joining);
                foreach (var peer in _peers.Values.Where(p => !p.Pending))
                {
                    var (w, ms) = Protocol.Begin(Msg.DropInSave);
                    w.Write(_dropInSaveFrame);
                    w.Write(PlayerNames.Pack(joining));
                    w.Write(false);
                    Send(peer.Id, ms, true);
                }
                int at = _dropInSaveFrame;
                Engine.Schedule(at, () => SaveForDropIn(at));
                Engine.HoldPlayers(at);
                _dropIn = DropInStep.Saving;
                Toast.Show($"{PlayerNames.With(joining, "is", "are")} joining. Hold on…");
                Plugin.Log.LogInfo($"[dropin] {names}: autosave at f{at} (test: anywhere), players held until the reload");
                break;
            }

            case DropInStep.Saving:
                if (Engine.AppliedFrame < _dropInSaveFrame || GameBridge.Saving) return;
                if (_joiners.Count == 0) { CancelDropIn("nobody is joining any more"); return; }
                if (_dropInSlot < 0)
                {
                    // Every PC tried to save on the same frame and failed the same way (a scene at the area entry):
                    // the next area entry tries again.
                    Plugin.Log.LogWarning("[dropin] no autosave at the area entry; waiting for the next one");
                    CancelDropIn("the game didn't save at the area entry");
                    return;
                }
                _dropInLevel = GameBridge.CurrentLevelId;
                int files = SendSaveFiles(_joiners.Select(id => _peers[id]), true);
                Plugin.Log.LogInfo($"[dropin] autosave slot {_dropInSlot} done at f{Engine.AppliedFrame}; sent {files} files to {_joiners.Count} joiner(s)");
                _dropIn = DropInStep.Sending;
                break;

            case DropInStep.Sending:
            {
                if (_joiners.Count == 0) { CancelDropIn("nobody is joining any more"); return; }
                if (GameBridge.CurrentLevelId != _dropInLevel) { CancelDropIn("the party changed area since the autosave"); return; }
                // Held players can't start a battle or a scene, but an enemy or a script can: let them play it out.
                if (!GameBridge.CanDropInNow) { CancelDropIn($"{GameBridge.DropInBlocker ?? "a battle or scene"} started"); return; }
                if (Engine.AppliedFrame - _dropInSaveFrame > HoldTimeoutFrames)
                {
                    // The joiners take long (a slow transfer): let everyone play; the next area entry tries again.
                    CancelDropIn($"the joiners weren't ready after {HoldTimeoutFrames / 60} s");
                    return;
                }
                if (_joiners.Any(id => !_peers[id].Ready)) return;
                // The guests' own autosaves must be written too (spike A: 120 frames is plenty).
                if (Engine.AppliedFrame < _dropInSaveFrame + 120) return;
                JoinNow();
                _dropIn = DropInStep.None;
                break;
            }
        }
    }

    /// <summary>
    /// Host, while scheduling a level load's release on <paramref name="release"/>: friends waiting for a reload join
    /// with this area entry. Every PC autosaves on that frame anyway (the game's own save point for the area), and
    /// players hold still from it until the reload, so the reload undoes nothing. A drop-in anywhere else reloaded a
    /// save the game itself never makes, mid-room: room state the save doesn't keep (a placed stone and the wall it
    /// raised, 2026-11-27) came back unsolved.
    /// </summary>
    private void BeginDropInAtEntry(int release)
    {
        if (!IsHost || Phase != Phase.Running || _dropIn != DropInStep.None || _return != null || !HasStage2Pending) return;
        // A joiner catching up would miss this reload: it comes in with it instead.
        foreach (var p in _peers.Values.Where(p => p.Pending && p.CatchUp != CatchUpStep.None).ToList()) CancelCatchUp(p, "a reload in place is starting");
        _joiners.Clear();
        _joiners.AddRange(_peers.Values.Where(Stage2Ready).Select(p => p.Id));
        if (_joiners.Count == 0) return;
        _dropInSaveFrame = release;
        _dropInSlot = -1;
        _dropInLevel = null;
        var joining = _joiners.Select(id => _peers[id].Name).ToList();
        string names = PlayerNames.List(joining);
        foreach (var peer in _peers.Values.Where(p => !p.Pending))
        {
            var (w, ms) = Protocol.Begin(Msg.DropInSave);
            w.Write(release);
            w.Write(PlayerNames.Pack(joining));
            w.Write(true);
            Send(peer.Id, ms, true);
        }
        Engine.HoldPlayers(release);
        _dropIn = DropInStep.Saving;
        Toast.Show($"{PlayerNames.With(joining, "is", "are")} joining. Hold on…");
        Plugin.Log.LogInfo($"[dropin] {names}: join with the area entry at f{release}, players held until the reload");
    }

    // ------------------------------------------------------------------ return to the area start

    /// <summary>Host: a return to the area start in progress (files sent, waiting for everyone to load them).</summary>
    private sealed class ReturnState
    {
        public int L, Slot;
        public PartySpawn Party;
        public double Since;
    }
    private ReturnState _return;
    // Guest: the area entry save was written; report ready once the game has read it.
    private bool _awaitingReturnReload;

    /// <summary>
    /// Host: "Return to area start" can be offered. A friend waits to join by a reload (the game doesn't allow saving
    /// yet, e.g. in a battle) and this area's entry save is kept.
    /// </summary>
    public bool CanReturnToAreaStart =>
        IsHost && Phase == Phase.Running && _return == null && _dropIn == DropInStep.None && _area.L >= 0 && _area.SaveSlot >= 0
        && _area.SaveFiles.Count > 0 && !GameBridge.LoadingLevel && _peers.Values.Any(p => p.Pending && !WantsCatchUp(p));

    /// <summary>
    /// Host: everyone, the waiting friends included, reloads this area's entry save on one frame, in place, with the
    /// party where it stood then. A friend that would wait for the game to allow saving (the end of a battle) joins
    /// now; everything since the area entry is undone. Same steps as a drop-in (<see cref="UpdateDropIn"/>), with the
    /// area entry save instead of a fresh autosave: written on every PC, read back by the game, then the reload.
    /// </summary>
    public void ReturnToAreaStart()
    {
        if (!CanReturnToAreaStart)
        {
            Toast.Show(IsHost && Phase == Phase.Running && !_peers.Values.Any(p => p.Pending) ? "Nobody is waiting to join" : "Couldn't return to the area start");
            Plugin.Log.LogInfo("[return] not possible now");
            return;
        }
        var files = _area.SaveFiles.ToList();
        _return = new ReturnState { L = _area.L, Slot = _area.SaveSlot, Party = _area.Party, Since = Now };
        foreach (var p in _peers.Values.Where(p => p.Pending && p.CatchUp != CatchUpStep.None).ToList()) CancelCatchUp(p, "returning to the area start");
        _joiners.Clear();
        _joiners.AddRange(_peers.Values.Where(p => p.Pending).Select(p => p.Id));
        // Choosing the return lets everyone who waits in.
        foreach (var id in _joiners) { _peers[id].HoldUntil = 0; _peers[id].Approved = true; }

        // This PC: the files go where the game reads its saves, then the game reads them again.
        foreach (var (name, data) in files)
        {
            var safe = System.IO.Path.GetFileName(name);
            System.IO.File.WriteAllBytes(System.IO.Path.Combine(SaveMirror.OwnDir, safe), data);
        }
        SaveMirror.ReloadSaves();

        // Waiting friends: the whole folder with the area entry save in it, as for a drop-in.
        if (_joiners.Count > 0) SendSaveFiles(_joiners.Select(id => _peers[id]), true, files);
        else _transferId++;
        // Friends playing: just those files; they stay in the run.
        foreach (var peer in _peers.Values.Where(p => !p.Pending))
        {
            peer.Ready = false;
            peer.TransferId = _transferId;
            var (w, ms) = Protocol.Begin(Msg.AreaFiles);
            w.Write(_transferId);
            w.Write(files.Count);
            foreach (var (name, data) in files) { w.Write(name); w.WriteBytes(data); }
            Send(peer.Id, ms, true);
        }
        Toast.Show("Returning to the area start…");
        Plugin.Log.LogInfo($"[return] f{Engine.AppliedFrame}: back to the area entry at f{_return.L} (autosave {_return.Slot}, party {_return.Party}); joining: {string.Join(", ", _joiners.Select(id => _peers[id].Name))}");
    }

    /// <summary>Host, every frame: once every PC has read the area entry save, reload it everywhere.</summary>
    private void UpdateReturn()
    {
        if (_return == null) return;
        if (!IsHost || Phase != Phase.Running) { _return = null; return; }
        _joiners.RemoveAll(id => !_peers.ContainsKey(id));
        string fail = _area.L != _return.L ? "The party left the area. Return cancelled."
            : Now - _return.Since > ReturnTimeoutS ? "Couldn't return to the area start" : null;
        if (fail != null)
        {
            Toast.Show(fail);
            Plugin.Log.LogWarning($"[return] cancelled: {fail}");
            _return = null;
            _joiners.Clear(); // they wait for a drop-in as before
            return;
        }
        if (!SaveMirror.ReloadDone || GameBridge.LoadingLevel || GameBridge.Saving) return;
        if (_peers.Values.Any(p => !p.Ready)) return;
        var state = _return;
        _return = null;
        _dropInSlot = state.Slot;
        Plugin.Log.LogInfo("[return] everyone has the area entry save; reloading it");
        JoinNow(state.Party, true);
    }

    /// <summary>Seconds to wait for every PC to have the area entry save before giving up.</summary>
    private const double ReturnTimeoutS = 60;

    /// <summary>Frames players stay held for joiners that aren't ready, before everyone plays on.</summary>
    private const int HoldTimeoutFrames = 20 * 60;

    /// <summary>
    /// Host: the drop-in under way stops before its reload. Everyone is released a few frames ahead (every PC gets
    /// the frame before reaching it), and the joiners wait for the next try.
    /// </summary>
    private void CancelDropIn(string why)
    {
        int at = Engine.AppliedFrame + Engine.MaxPendingDelay + 3;
        Engine.ReleasePlayers(at);
        foreach (var peer in _peers.Values.Where(p => !p.Pending))
        {
            var (w, ms) = Protocol.Begin(Msg.PlayersRelease);
            w.Write(at);
            Send(peer.Id, ms, true);
        }
        Plugin.Log.LogInfo($"[dropin] f{Engine.AppliedFrame} stopped before the reload ({why}); players released after f{at}");
        _joiners.Clear();
        _dropIn = DropInStep.None;
    }

    /// <summary>Every PC in the session, on the agreed frame: autosave for the drop-in.</summary>
    private void SaveForDropIn(int frame)
    {
        int slot = GameBridge.AutoSave();
        if (IsHost) _dropInSlot = slot;
        Plugin.Log.LogInfo($"[dropin] f{frame} autosave -> slot {slot}");
    }

    /// <summary>Host: the joiners have the save. Pick the join frame and tell everyone.</summary>
    /// <param name="spawnAt">Where the party stands after the reload (default: where it stands now).</param>
    /// <param name="areaReturn">A return to the area start: reload even in a battle (only a level load postpones it).</param>
    private void JoinNow(PartySpawn spawnAt = null, bool areaReturn = false)
    {
        int at = Engine.AppliedFrame + Engine.MaxPendingDelay + 3;
        int joinDelay = Engine.DelayScheduledAt(at);
        var pendingDelays = Engine.PendingDelaysAfter(at).ToList();
        Engine.ReleasePlayers(at);
        var spawn = spawnAt ?? GameBridge.CaptureParty();
        var slots = _joiners.Select(id => _peers[id].Slot).OrderBy(s => s).ToList();
        _area.Invalidate("a player joined");
        // Everyone's clock moves to one base on the join frame; the joiners' clocks came from their own game.
        double timeBase = NextClockBase(_joiners.Select(id => _peers[id]));
        var dlc = SessionDlcWith(_joiners.Select(id => _peers[id]));

        // Everyone already playing: add the slots and reload in place on the join frame.
        foreach (var peer in _peers.Values.Where(p => !p.Pending))
        {
            var (w, ms) = Protocol.Begin(Msg.DropInReload);
            w.Write(at);
            w.Write(_dropInSlot);
            w.Write(slots.Count);
            foreach (int s in slots) w.Write(s);
            w.Write(spawn != null);
            spawn?.Write(w);
            w.Write(timeBase);
            w.Write(areaReturn);
            WriteDlc(w, dlc);
            WriteRules(w);
            Send(peer.Id, ms, true);
        }

        foreach (int s in slots) Engine.AddSlot(s, at);
        var occupied = new bool[InputOverride.SlotCount];
        for (int s = 0; s < occupied.Length; s++) occupied[s] = Engine.InSessionAt(s, at);

        // Joiners: start lockstep on the join frame, then get every input already buffered for it and later.
        foreach (ulong id in _joiners)
        {
            var peer = _peers[id];
            var (w, ms) = Protocol.Begin(Msg.DropIn);
            w.Write(Engine.Seed);
            w.Write(joinDelay);
            w.Write(at);
            foreach (bool o in occupied) w.Write(o);
            foreach (int p in GameBridge.SlotPlayerIndex) w.Write(p);
            w.Write(_dropInSlot);
            w.Write(spawn != null);
            spawn?.Write(w);
            w.Write(timeBase);
            WriteDlc(w, dlc);
            WriteRules(w);
            Send(id, ms, true);

            foreach (var (df, dd) in pendingDelays)
            {
                var (dw, dms) = Protocol.Begin(Msg.InputDelay);
                dw.Write(df);
                dw.Write((byte)dd);
                Send(id, dms, true);
            }

            foreach (var (frame, ch) in Engine.BufferedFrom(at).OrderBy(f => f.frame).ToList())
                for (int s = 0; s < InputOverride.SlotCount; s++)
                {
                    if (ch[s] == null || s == peer.Slot) continue;
                    SendInputTo(id, frame, s, ch[s], s == LocalSlot ? ch[InputOverride.SystemChannel] : null);
                }
            peer.Pending = false;
            peer.LastInputFrame = at + joinDelay - 1;
        }

        ScheduleReloadInPlace(at, _dropInSlot, spawn, slots, timeBase, dlc, areaReturn);
        BroadcastRoster();
        string names = PlayerNames.List(_joiners.Select(id => _peers[id].Name).ToList());
        Status = $"{names} joined.";
        Plugin.Log.LogInfo($"[dropin] {names} (slots {string.Join(",", slots)}) join at f{at}, reload slot {_dropInSlot}, spawn {spawn}, DLC {DlcGate.Describe(dlc)}");
        _joiners.Clear();
    }

    /// <summary>Guest dropping in: start lockstep on the join frame and load the autosave in place on it.</summary>
    private void OnDropIn(BinaryReader r)
    {
        int seed = r.ReadInt32();
        int delay = r.ReadInt32();
        int at = r.ReadInt32();
        var occupied = new bool[InputOverride.SlotCount];
        for (int s = 0; s < occupied.Length; s++) occupied[s] = r.ReadBoolean();
        var playerIndex = new int[InputOverride.SlotCount];
        for (int s = 0; s < playerIndex.Length; s++) playerIndex[s] = r.ReadInt32();
        int saveSlot = r.ReadInt32();
        var spawn = r.ReadBoolean() ? PartySpawn.Read(r) : null;
        double timeBase = r.ReadDouble();
        var dlc = ReadDlc(r);
        bool ownTurns = r.ReadBoolean();
        var teamTiming = (TeamTiming.Modes)r.ReadByte();
        bool teamBonus = r.ReadBoolean();
        if (Phase == Phase.Running) return;
        BattleTurns.SetRule(ownTurns);
        TeamTiming.SetRule(teamTiming);
        TeamTiming.SetBonus(teamBonus);
        _awaitingMirrorReload = false;
        Plugin.Log.LogInfo($"[dropin] joining at f{at}, reload slot {saveSlot}, spawn {spawn}");
        BeginLockstep(seed, delay, occupied, at, playerIndex, double.NaN, () => { DlcGate.Apply(dlc, at); ReloadInPlace(at, saveSlot, spawn, timeBase); });
        // The others hold still up to the join frame; so does this PC on it.
        Engine.HoldPlayers(at - 1, at);
    }

    /// <summary>Every PC already in the session: on the join frame, register the new slots and reload in place.</summary>
    private void ScheduleReloadInPlace(int at, int saveSlot, PartySpawn spawn, List<int> newSlots, double timeBase, List<int> dlc, bool areaReturn = false)
    {
        // Test: a level load in progress on the join frame (the party walked through a door, say). Once per run.
        if (TestHarness.TryArg("loadatjoin", out _) && !_loadAtJoinDone)
        {
            _loadAtJoinDone = true;
            Engine.Schedule(at - 1, () =>
            {
                Plugin.Log.LogInfo($"[test] f{at - 1} starting a level load before the join frame");
                GameBridge.ReloadInPlace(saveSlot, true, spawn?.Leader, spawn?.Angle ?? -1);
            });
        }
        Engine.Schedule(at, () =>
        {
            // The same state on every PC already in, so they all decide the same way. The joiner reloads anyway; it
            // is told to stop and wait. A return to the area start reloads in a battle too (that's what it's for).
            if (areaReturn ? GameBridge.LoadingLevel : GameBridge.DropInBlocker != null)
            {
                PostponeDropIn(at, newSlots);
                return;
            }
            GameBridge.RegisterSlotPlayers(newSlots);
            DlcGate.Apply(dlc, at); // before the reload, so the reloaded game sees the session's DLC
            ReloadInPlace(at, saveSlot, spawn, timeBase);
        });
    }

    private static bool _loadAtJoinDone;

    /// <summary>
    /// Every PC already in, on the join frame: a level load or a battle is running, so the autosave can't be
    /// reloaded now (it may also be of another area). The joining slots leave again on this frame; the host puts the
    /// joiners back in the queue and the drop-in starts over with a fresh autosave.
    /// </summary>
    private void PostponeDropIn(int at, List<int> slots)
    {
        Plugin.Log.LogWarning($"[dropin] f{at} {GameBridge.DropInBlocker ?? "something"} is running: join of slot(s) {string.Join(",", slots)} postponed");
        foreach (int s in slots) Engine.SetLeaveFrame(s, at);
        if (!IsHost) return;
        foreach (var peer in _peers.Values.Where(p => slots.Contains(p.Slot)))
        {
            peer.Pending = true;
            peer.Ready = false;
            peer.LastInputFrame = -1;
            var (w, ms) = Protocol.Begin(Msg.DropInAbort);
            Send(peer.Id, ms, true);
        }
        Toast.Show($"{PlayerNames.List(_peers.Values.Where(p => slots.Contains(p.Slot)).Select(p => p.Name).ToList())} will join after this");
    }

    private void ReloadInPlace(int frame, int saveSlot, PartySpawn spawn, double timeBase)
    {
        GameClock.SetBase(timeBase, frame);
        if (GameBridge.Saving) Plugin.Log.LogError($"[dropin] f{frame} still saving");
        if (GameBridge.LoadingLevel) Plugin.Log.LogWarning($"[dropin] f{frame} a level load is in progress");
        // Co-op players are not in the save, and they survive an in-place load: guests already playing would keep
        // theirs while a joiner starts without them. Every PC lets them all leave, and each guest joins again through
        // synced input once the load is released.
        for (int s = 1; s < InputOverride.SlotCount; s++) GameBridge.MakeLeave(s);
        // The battle-turn order survives it too, and a joiner's is its own (findings §25): every PC starts from the
        // game's fresh state, and the guests' joins fill it in the same order everywhere.
        EncounterPlayers.Fresh.Apply(frame, "reload in place");
        if (LocalSlot > 0)
        {
            _autoJoin = true;
            _autoJoinFrom = frame + 1;
            _nextJoinTry = 0;
            _joinTries = 0;
        }
        // The reload's load is the first of a new count on every PC, joiners included.
        ResetLoadBarrier();
        _reloadSpawn = spawn;
        Plugin.Log.LogInfo($"[dropin] f{frame} reloading autosave {saveSlot} in place");
        if (!GameBridge.ReloadInPlace(saveSlot, true, spawn?.Leader, spawn?.Angle ?? -1))
            SetError("Couldn't load the autosave to join");
    }

    /// <summary>Starts the auto-join again (after an in-place reload removed the co-op players).</summary>
    public void RearmAutoJoin()
    {
        if (LocalSlot <= 0) return;
        _autoJoin = true;
        _nextJoinTry = 0;
        _joinTries = 0;
    }

    /// <summary>
    /// Guests press the game's own co-op Join for themselves once the game is playable (through synced input, so
    /// every peer sees the same join). Retries until the game reports the player as playing.
    /// </summary>
    private InputSnapshot AutoJoin(int frame, InputSnapshot snap)
    {
        if (!_autoJoin) return snap;
        if (GameBridge.IsPlaying(LocalSlot)) { _autoJoin = false; return snap; }
        if (Engine.AppliedFrame < _autoJoinFrom || GameBridge.LoadingLevel || GameBridge.Party?.Leader == null) return snap;
        if (frame < _nextJoinTry) return snap;
        if (++_joinTries > 12) { _autoJoin = false; Toast.Show("Press Join on your controller to play"); return snap; }
        _nextJoinTry = frame + 90;
        int join = ActionTable.IndexOf("Join");
        if (join >= 0) snap.Bits[join] |= ActionBits.Button | ActionBits.ButtonDown;
        Plugin.Log.LogInfo($"[session] auto-join press for slot {LocalSlot} at frame {frame}");
        return snap;
    }

    // ------------------------------------------------------------------ catch-up (Stage 3)

    /// <summary>Frames on which a load is released (→ load seq). A frame doesn't run before its load is held here.</summary>
    private readonly Dictionary<int, int> _releaseFrames = new();

    /// <summary>
    /// The engine doesn't advance while this is true:
    /// <list type="bullet">
    /// <item>a joiner's area-entry save is still loading (frame L must be the frame that load ends on);</item>
    /// <item>a load is released on the next frame and hasn't reached its end here yet. Only a joiner replaying
    /// uncapped gets there: everyone else reported the end before the host picked the frame.</item>
    /// </list>
    /// </summary>
    private bool HoldFrame()
    {
        if (_catchUp != null && !_catchUp.Held) return true;
        if (_catchUp != null && !_catchUp.Aligned)
        {
            // The session lined up the physics phase on frame L-1, which this run starts after: do it on this last
            // held frame, so frame L runs with the same phase. Without it the replayed battle drifted (2026-11-16:
            // phase 0.013 instead of 0.005, a character 5 m off at f840, the re-sync by replay failed).
            _catchUp.Aligned = true;
            GameClock.AlignPhysicsPhase();
            return true;
        }
        if (HoldForAdditive()) return true;
        return _releaseFrames.TryGetValue(Engine.Frame, out int seq) && _heldSeq != seq && GameBridge.LoadingLevel;
    }

    /// <summary>
    /// Host, every frame: joiners that can catch up get the area entry save, then the input log since then, then the
    /// live inputs like everyone else. Nobody already playing waits for them.
    /// </summary>
    private void UpdateCatchUpHost()
    {
        if (!IsHost || Phase != Phase.Running) return;
        double now = Now;
        foreach (var peer in _peers.Values.ToList())
        {
            if (!peer.Pending) continue;
            switch (peer.CatchUp)
            {
                case CatchUpStep.None:
                    if (!peer.Approved || !WantsCatchUp(peer) || _dropIn != DropInStep.None || _joiners.Contains(peer.Id) || now < peer.HoldUntil) break;
                    peer.CatchUp = CatchUpStep.Files;
                    peer.CatchUpL = _area.L;
                    peer.CatchUpSince = now;
                    int files = SendSaveFiles(new[] { peer }, true, _area.SaveFiles);
                    Status = $"{peer.Name} is joining…";
                    Toast.Show($"{peer.Name} is joining");
                    Plugin.Log.LogInfo($"[catchup] {peer.Name}: catching up from the area entry at f{_area.L} ({Engine.AppliedFrame - _area.L} frames ago); sent {files} files");
                    break;

                case CatchUpStep.Files:
                    if (!_area.Valid || _area.L != peer.CatchUpL)
                    {
                        // A new area since the files were sent (or the log became unusable): start over from what is there now.
                        Plugin.Log.LogInfo($"[catchup] {peer.Name}: area log changed ({_area.InvalidReason}); starting over");
                        peer.CatchUp = CatchUpStep.None;
                        break;
                    }
                    if (!peer.Ready)
                    {
                        if (now - peer.CatchUpSince > CatchUpTimeoutS) { CancelCatchUp(peer, "the save transfer took too long"); NeedsReload(peer); }
                        break;
                    }
                    SendCatchUp(peer);
                    peer.CatchUp = CatchUpStep.Running;
                    break;

                case CatchUpStep.Running:
                    if (now - peer.CatchUpSince > CatchUpTimeoutS) { CancelCatchUp(peer, "catching up took too long"); NeedsReload(peer); }
                    break;
            }
        }
    }

    /// <summary>A catch-up that hasn't merged after this long (seconds, from the save transfer) falls back to Stage 2.</summary>
    private const double CatchUpTimeoutS = 120;

    /// <summary>Host: stop a joiner's catch-up; it drops in by a reload in place (Stage 2) instead.</summary>
    private void CancelCatchUp(Peer peer, string why)
    {
        Plugin.Log.LogInfo($"[catchup] {peer.Name}: cancelled, {why}");
        if (peer.CatchUp == CatchUpStep.Running)
        {
            var (w, ms) = Protocol.Begin(Msg.DropInAbort);
            Send(peer.Id, ms, true);
        }
        peer.CatchUp = CatchUpStep.None;
        peer.ForceStage2 = true;
        peer.Ready = false;
    }

    /// <summary>Host: the joiner has the area entry save. Send it where to start, and every input since.</summary>
    private void SendCatchUp(Peer peer)
    {
        var (w, ms) = Protocol.Begin(Msg.CatchUp);
        w.Write(Engine.Seed);
        w.Write(_area.DelayAtEntry);
        w.Write(_area.L);
        w.Write(_area.Seq);
        w.Write(_area.ClockBase);
        foreach (bool o in _area.Occupied) w.Write(o);
        foreach (int p in _area.PlayerIndex) w.Write(p);
        w.Write(_area.Playing.Count);
        foreach (int s in _area.Playing) w.Write(s);
        w.Write(_area.SaveSlot);
        _area.Party.Write(w);
        w.Write(Engine.AppliedFrame);
        _area.WriteRoster(w);
        WriteDlc(w, DlcGate.Session?.OrderBy(i => i).ToList() ?? new List<int>());
        WriteRules(w);
        (_area.Encounter ?? EncounterPlayers.Fresh).Write(w);
        Send(peer.Id, ms, true);

        int blocks = 0;
        for (int f = _area.L; f <= _area.LastFrame; f += InputLogBlock)
        {
            var (bw, bms) = Protocol.Begin(Msg.InputLog);
            _area.WriteFrames(bw, f, Math.Min(InputLogBlock, _area.LastFrame - f + 1));
            Send(peer.Id, bms, true);
            blocks++;
        }
        // The host's state along the way, so the joiner finds a divergence while it replays, not after it joined.
        foreach (var snap in _area.Snapshots)
        {
            var (sw, sms) = Protocol.Begin(Msg.Snapshot);
            snap.Write(sw);
            Send(peer.Id, sms, true);
        }
        // Frames not applied yet: whatever input has arrived for them. Later input is relayed to the joiner as usual.
        foreach (var (frame, ch) in Engine.BufferedFrom(Engine.AppliedFrame + 1).OrderBy(f => f.frame).ToList())
            for (int s = 0; s < InputOverride.SlotCount; s++)
            {
                if (ch[s] == null || s == peer.Slot) continue;
                SendInputTo(peer.Id, frame, s, ch[s], s == LocalSlot ? ch[InputOverride.SystemChannel] : null);
            }
        Plugin.Log.LogInfo($"[catchup] {peer.Name}: start at f{_area.L}, {_area.FrameCount} logged frames in {blocks} blocks, {_area.Snapshots.Count} snapshots, {_area.Roster.Count} roster changes, {_area.Characters.Count} character changes, live at f{Engine.AppliedFrame}");
    }

    /// <summary>Frames per input log message.</summary>
    private const int InputLogBlock = 600;

    /// <summary>Host: the joiner replayed up to the live session. It joins on a frame a little ahead, on every PC.</summary>
    private void MergeCaughtUp(Peer peer, int joinerFrame)
    {
        int at = Engine.AppliedFrame + Engine.MaxPendingDelay + 3;
        // Joiners already replaying get it live; the ones not started yet get it with the area log.
        foreach (var p in _peers.Values.Where(p => !p.Pending || p == peer || p.CatchUp == CatchUpStep.Running))
        {
            var (w, ms) = Protocol.Begin(Msg.Merge);
            w.Write(at);
            w.Write(peer.Slot);
            Send(p.Id, ms, true);
        }
        Engine.AddSlot(peer.Slot, at);
        int slot = peer.Slot;
        Engine.Schedule(at, () => GameBridge.RegisterSlotPlayers(new[] { slot }));
        peer.Pending = false;
        peer.CatchUp = CatchUpStep.None;
        peer.LastInputFrame = at + Engine.DelayScheduledAt(at) - 1;
        _area.LogRoster(at, slot, true);
        BroadcastRoster();
        Status = $"{peer.Name} joined";
        // No toast: the game's own notice says it when they take a party member ("[P2] SAM JOINED", GameNoticeName).
        Plugin.Log.LogInfo($"[catchup] {peer.Name} caught up (at f{joinerFrame}, {Now - peer.CatchUpSince:F1} s after the transfer started); joins as slot {slot} at f{at}");
    }

    /// <summary>
    /// Joiner: start lockstep on the area entry frame L, behind the session. The area entry save loads first (the
    /// engine waits); then the logged inputs replay as fast as this PC can go, and the live ones follow.
    /// </summary>
    private void OnCatchUp(BinaryReader r)
    {
        int seed = r.ReadInt32();
        int delay = r.ReadInt32();
        int L = r.ReadInt32();
        int seq = r.ReadInt32();
        double clockBase = r.ReadDouble();
        var occupied = new bool[InputOverride.SlotCount];
        for (int s = 0; s < occupied.Length; s++) occupied[s] = r.ReadBoolean();
        var playerIndex = new int[InputOverride.SlotCount];
        for (int s = 0; s < playerIndex.Length; s++) playerIndex[s] = r.ReadInt32();
        var playing = new List<int>();
        for (int n = r.ReadInt32(); n > 0; n--) playing.Add(r.ReadInt32());
        int saveSlot = r.ReadInt32();
        var party = PartySpawn.Read(r);
        int live = r.ReadInt32();
        var (roster, characters, levelUps, additive, timingAtEntry, timing, bonusAtEntry, bonuses, delays, turns) = AreaLog.ReadRoster(r);
        var dlc = ReadDlc(r);
        bool ownTurns = r.ReadBoolean();
        r.ReadByte(); // the session's Team Timing now; the replay starts from the one at L (timingAtEntry)
        r.ReadBoolean(); // the session's Team Bonus now; the replay starts from the one at L (bonusAtEntry)
        var encounter = EncounterPlayers.Read(r);
        if (Phase == Phase.Running) return;
        BattleTurns.SetRule(ownTurns);
        TeamTiming.SetRule(timingAtEntry);
        TeamTiming.SetBonus(bonusAtEntry);
        _awaitingMirrorReload = false;
        bool rejoin = ResyncWaiting || _resyncing;
        Plugin.Log.LogInfo($"[catchup] start at f{L} (load {seq}, clock {clockBase:R}), {live - L} frames behind; save slot {saveSlot}, playing {string.Join(",", playing.Select(s => $"P{s + 1}"))}, party {party}{(rejoin ? "; rejoining after a divergence" : "")}");

        // The session's DLC hasn't changed since L: a joiner that would narrow it is never sent a catch-up.
        DlcGate.Apply(dlc, L);
        BeginLockstep(seed, delay, occupied, L, playerIndex, double.NaN, () => { });
        Rejoining = rejoin;
        // Its own slot may have been in the session since before L (a re-sync): that slot's input is the logged one.
        Engine.Observer = true;
        _autoJoin = false; // not in the session until the merge
        // Joins and leaves since L, on their frames, as the session had them (before any logged input arrives).
        foreach (var (frame, slot, join) in roster)
        {
            int s = slot;
            if (join)
            {
                Engine.AddSlot(s, frame);
                Engine.Schedule(frame, () => GameBridge.RegisterSlotPlayers(new[] { s }));
            }
            else
            {
                Engine.SetLeaveFrame(s, frame);
                Engine.Schedule(frame, () => GameBridge.MakeLeave(s));
            }
            Plugin.Log.LogInfo($"[catchup] replaying roster change: P{s + 1} {(join ? "joins" : "leaves")} at f{frame}");
        }
        foreach (var (frame, slot, character) in characters)
        {
            int s = slot;
            string c = character;
            Engine.Schedule(frame, () => GameBridge.AssignCharacter(s, c));
            Plugin.Log.LogInfo($"[catchup] replaying character change: P{s + 1} plays {c} from f{frame}");
        }
        foreach (var (frame, mode) in timing)
        {
            int at = frame;
            var m = mode;
            Engine.Schedule(at, () => TeamTiming.Apply(m, at));
            Plugin.Log.LogInfo($"[catchup] replaying Team Timing change: {m} from f{at}");
        }
        foreach (var (frame, on) in bonuses)
        {
            int at = frame;
            bool b = on;
            Engine.Schedule(at, () => TeamTiming.ApplyBonus(b, at));
            Plugin.Log.LogInfo($"[catchup] replaying Team Bonus change: {b} from f{at}");
        }
        foreach (var (frame, d) in delays)
        {
            Engine.ScheduleDelay(frame, d);
            Plugin.Log.LogInfo($"[catchup] replaying input delay change: {d} from f{frame}");
        }
        foreach (var (frame, cmd) in turns)
        {
            int at = frame;
            byte c = cmd;
            Engine.Schedule(at, () => BattleTurns.Apply(c, at));
            Plugin.Log.LogInfo($"[catchup] replaying turn command {c} at f{at}");
        }
        foreach (int frame in levelUps)
        {
            ScheduleLevelUpRelease(frame);
            Plugin.Log.LogInfo($"[catchup] replaying a level-up start at f{frame}");
        }
        _catchUp = new CatchUpState { L = L, Seq = seq, Party = party, Playing = playing, Encounter = encounter, Since = Now, Total = live - L };
        // Loading steps of levels loaded during play since L run on the frames the session ran them on.
        foreach (var (frame, key, timeBase) in additive)
        {
            AdditiveBarrier.Schedule(key, frame, timeBase);
            Plugin.Log.LogInfo($"[catchup] replaying loading step {key} at f{frame}");
        }
        // The save's load is load <seq> of the session's count; it ends on frame L, as it did for everyone.
        _loadSeq = seq - 1;
        ScheduleLoadRelease(seq, L, clockBase);
        Status = Rejoining ? "Rejoining the party…" : "Joining the party…";
        if (!GameBridge.ReloadInPlace(saveSlot, true, party.Leader, party.Angle))
        {
            var (w, ms) = Protocol.Begin(Msg.CatchUpFailed);
            w.Write("could not load the area entry save");
            Send(HostId, ms, true);
            if (Rejoining) { RejoinFallBack("couldn't catch up"); return; }
            StopLockstep("couldn't catch up");
            WaitingForResync = true;
        }
    }

    /// <summary>Joiner, on frame L after the load's release: what the save doesn't hold, as on the host then.</summary>
    private void CatchUpEntry(int frame)
    {
        string moved = GameBridge.RestoreParty(_catchUp.Party);
        GameBridge.ClearBattleLeftovers(frame);
        // The roster as it was on the host at the entry. Co-op players aren't in the save, so a guest that re-syncs
        // still has its own from before the reload: players the host didn't have at the entry leave here, and the
        // replayed Join presses bring them back on the frames they joined on the host.
        var left = new List<int>();
        for (int s = 1; s < InputOverride.SlotCount; s++)
        {
            if (_catchUp.Playing.Contains(s) || !GameBridge.IsPlaying(s)) continue;
            GameBridge.MakeLeave(s);
            left.Add(s);
        }
        if (left.Count > 0)
            Plugin.Log.LogInfo($"[catchup] f{frame} entry: {string.Join(",", left.Select(s => $"P{s + 1}"))} not playing at the entry on the host: left");
        foreach (int s in _catchUp.Playing)
        {
            var p = GameBridge.CoopPlayer(s);
            try { if (p != null && !p.Playing) p.Join(); }
            catch (Exception e) { Plugin.Log.LogWarning($"[catchup] Join P{s + 1} failed: {e.Message}"); }
        }
        Plugin.Log.LogInfo($"[catchup] f{frame} entry: positions {moved}; co-op players {string.Join(",", _catchUp.Playing.Select(s => $"P{s + 1}={GameBridge.IsPlaying(s)}"))}");
        // The battle-turn order isn't in the save either, and this PC's is its own (findings §25): start from the host's.
        _catchUp.Encounter.Apply(frame, "catch-up entry");
    }

    /// <summary>Joiner, every frame: fast-forward while behind; tell the host once this PC runs with the session.</summary>
    private void UpdateCatchUpJoiner()
    {
        var c = _catchUp;
        if (c == null || !c.Held || !Engine.Running) return;
        int behind = Engine.NewestKnownFrame - Engine.AppliedFrame;
        if (!c.Live && behind > 30 && !c.Ff) StartCatchUpFastForward();
        if (c.Ff) KeepCamerasOff();
        double now = Now;
        if (c.RateFrom < 0) { c.RateFrom = Engine.AppliedFrame; c.RateSince = now; }
        else if (now - c.RateSince >= 0.5)
        {
            double rate = (Engine.AppliedFrame - c.RateFrom) / (now - c.RateSince);
            c.Rate = c.Rate <= 0 ? rate : 0.5 * c.Rate + 0.5 * rate;
            c.RateFrom = Engine.AppliedFrame;
            c.RateSince = now;
        }
        if (c.Live) return;
        // Caught up: no more than the input delay (plus a frame or two in flight) behind the host, and the last check
        // against the host's state agreed.
        if (behind <= Engine.Delay + 2 && Sync.DesyncStreak == 0) c.LiveChecks++;
        else c.LiveChecks = 0;
        if (c.LiveChecks < 30) return;
        c.Live = true;
        EndCatchUpFastForward();
        Plugin.Log.LogInfo($"[catchup] caught up at f{Engine.AppliedFrame} after {now - c.Since:F1} s ({Sync.Checks} state checks, {Sync.Corrections} corrections)");
        var (w, ms) = Protocol.Begin(Msg.CaughtUp);
        w.Write(Engine.AppliedFrame);
        Send(HostId, ms, true);
    }

    private readonly List<Camera> _ffCameras = new();
    private int _ffCameraCheck;

    /// <summary>Uncapped frame rate, no rendering, no sound (spike C: about 16× real time).</summary>
    private void StartCatchUpFastForward()
    {
        if (_catchUp == null || _catchUp.Ff) return;
        _catchUp.Ff = true;
        QualitySettings.vSyncCount = 0;
        // --sosonline-catchupfps=N caps the replay's speed (tests: a joiner still replaying when something happens).
        Application.targetFrameRate = TestHarness.TryArg("catchupfps", out var fps) && int.TryParse(fps, out var n) && n > 0 ? n : -1;
        try { AkSoundEngine.SetOutputVolume(0, 0f); } catch (Exception e) { Plugin.Log.LogWarning($"[catchup] mute failed: {e.Message}"); }
        _ffCameraCheck = 0;
        KeepCamerasOff();
        Plugin.Log.LogInfo($"[catchup] fast-forwarding from f{Engine.AppliedFrame}");
    }

    private void KeepCamerasOff()
    {
        // Levels loaded during the replay bring their own cameras.
        if (_ffCameraCheck-- > 0) return;
        _ffCameraCheck = 30;
        foreach (var cam in Camera.allCameras)
            if (cam != null && cam.enabled && cam != CatchUpScreen.Camera) { cam.enabled = false; _ffCameras.Add(cam); }
    }

    private void EndCatchUpFastForward()
    {
        if (_catchUp == null || !_catchUp.Ff) return;
        _catchUp.Ff = false;
        foreach (var cam in _ffCameras) if (cam != null) cam.enabled = true;
        _ffCameras.Clear();
        Application.targetFrameRate = 60; // lockstep's cap (GameBridge.LockTime)
        if (!BackgroundRun.On) try { AkSoundEngine.SetOutputVolume(0, 1f); } catch { }
        Plugin.Log.LogInfo($"[catchup] fast-forward off at f{Engine.AppliedFrame}");
    }

    // ------------------------------------------------------------------ helpers

    private void Send(ulong to, MemoryStream ms, bool reliable)
    {
        if (to == 0 || Transport == null) return;
        Transport.Send(to, ms.GetBuffer(), (int)ms.Length, reliable);
    }

    private void SetError(string message)
    {
        LastError = message;
        Status = message;
        Toast.Show(message);
        Plugin.Log.LogWarning("[session] " + message);
    }

    private void Reset()
    {
        if (_resyncing && !Engine.Running) { _resyncing = false; ReturnToSolo(); }
        _peers.Clear();
        Role = Role.None;
        _hostTakesBack = false;
        HostView = null;
        _hostSettingsSent = null;
        Phase = Phase.Idle;
        LobbyId = HostId = 0;
        _pendingCall = 0;
        _closeAt = -1;
        _leaveAt = -1;
        _nextHello = _nextPing = _nextLobbyPoll = 0;
        _awaitingMirrorReload = false;
        _dropIn = DropInStep.None;
        _return = null;
        _awaitingReturnReload = false;
        _joiners.Clear();
        _saveableFrames = 0;
        _sentBooted = false;
        _lastBattleFrame = int.MinValue / 2;
        _reloadSpawn = null;
        _readyAnywhere = false;
        _autoJoin = false;
        WaitingForResync = false;
        ResyncWaiting = false;
        Rejoining = false;
        LocalSlot = 0;
        Array.Clear(SlotPeer);
        Array.Clear(SlotName);
        Array.Clear(SlotPaused);
        Array.Fill(SlotDevice, (byte)255);
        AssignPlayersSession.ResetDeviceIcons();
        LocalPause.Reset();
        if (!UsingUdp && SteamApi.Available)
        {
            SteamApi.SetRichPresence("status", "");
            SteamApi.SetRichPresence("connect", "");
        }
    }
}
