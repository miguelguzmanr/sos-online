using System.Collections.Generic;
using System.IO;
using System.Linq;
using SosOnline.Lockstep;

namespace SosOnline.Net;

/// <summary>
/// The loading barrier for levels loaded during play (<see cref="AdditiveBarrier"/>): every PC reports when it got to
/// a held loading step, and the host picks the frame every PC runs it on, as for level loads.
/// </summary>
internal sealed partial class Session
{
    // Host: who got to each held step.
    private readonly BarrierReports<string> _additiveReports = new(inOrder: false);
    private bool _additiveTimeHeld, _additiveWaiting;
    private double _additiveWaitSince;

    /// <summary>This PC got to a held step (<see cref="AdditiveBarrier"/>).</summary>
    public void ReportAdditive(string key, int frame)
    {
        // A joiner replaying (or not merged yet) takes the session's release frames from the area log and the host.
        if (_catchUp != null || Engine.Observer) return;
        if (IsHost) { _additiveReports.Report(LocalSlot, key, frame); TryReleaseAdditive(); return; }
        Send(HostId, new AdditiveReachedMessage(key, frame), true);
    }

    private void OnAdditiveReached(Peer peer, BinaryReader r)
    {
        var (key, frame) = AdditiveReachedMessage.Read(r);
        if (peer == null || Joining(peer)) return;
        _additiveReports.Report(peer.Slot, key, frame);
        TryReleaseAdditive();
    }

    private void OnAdditiveRelease(BinaryReader r)
    {
        var (key, at, timeBase) = AdditiveReleaseMessage.Read(r);
        AdditiveBarrier.Schedule(key, at, timeBase);
    }

    /// <summary>Host: each step every PC in the session got to runs on one frame, a little ahead, everywhere.</summary>
    private void TryReleaseAdditive()
    {
        if (!IsHost) return;
        foreach (var r in TakeReleases(_additiveReports))
        {
            string key = r.Key;
            int release = r.Frame;
            double timeBase = GameClock.BaseIn(release - Engine.AppliedFrame);
            Plugin.Log.LogInfo($"[additive] {key}: reached at {r.Arrivals}; release at f{release}");
            foreach (var peer in _peers.Values.Where(RunsFrames))
            {
                Send(peer.Id, new AdditiveReleaseMessage(key, release, timeBase), true);
            }
            _area.LogAdditive(release, key, timeBase);
            AdditiveBarrier.Schedule(key, release, timeBase);
        }
    }

    private void ResetAdditiveBarrier(string why)
    {
        _additiveReports.Clear();
        AdditiveBarrier.Reset(why);
        EndAdditiveTimeHold();
    }

    /// <summary>
    /// Engine hold for a joiner replaying: a release frame whose step this PC hasn't got to yet. Game time stands
    /// still meanwhile, as during a level load's hold.
    /// </summary>
    private bool HoldForAdditive()
    {
        if (_catchUp == null || GameBridgeLoading) { EndAdditiveTimeHold(); return false; }
        if (!AdditiveBarrier.Waiting(Engine.Frame)) { EndAdditiveTimeHold(); return false; }
        if (!_additiveWaiting)
        {
            // Game time may be held already (between a load's activation and its start): then it stays held, and
            // the wait still counts from here.
            _additiveWaiting = true;
            _additiveWaitSince = Now;
            _additiveTimeHeld = GameClock.HoldForLoad();
            Plugin.Log.LogInfo($"[additive] f{Engine.Frame}: waiting for this PC's load to get to its release frame");
        }
        else if (Now - _additiveWaitSince > 20)
        {
            AdditiveBarrier.GiveUp(Engine.Frame);
            EndAdditiveTimeHold();
            return false;
        }
        return true;
    }

    private static bool GameBridgeLoading => SosOnline.Game.GameBridge.LoadingLevel;

    private void EndAdditiveTimeHold()
    {
        _additiveWaiting = false;
        if (!_additiveTimeHeld) return;
        _additiveTimeHeld = false;
        GameClock.EndLoadHold();
    }
}
