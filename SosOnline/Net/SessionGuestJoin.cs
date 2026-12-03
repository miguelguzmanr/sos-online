namespace SosOnline.Net;

/// <summary>
/// The guest's join tracker (<see cref="GuestJoin"/>): Session tells it what happened and reads where this PC stands
/// from it (<see cref="ResyncWaiting"/>, <see cref="Rejoining"/>, loading files, waiting for approval, keeping the game
/// for a rejoin). Every update logs its state when it changes (<c>[guestjoin] f… Replaying</c>).
/// </summary>
internal sealed partial class Session
{
    private readonly GuestJoin _guest = new();
    private string _guestSeen;

    /// <summary>Guest, every update: logs the tracker's state when it changes.</summary>
    private void LogGuestJoin()
    {
        if (Role != Role.Guest) return;
        string state = _guest.ToString();
        if (state == _guestSeen) return;
        Plugin.Log.LogInfo($"[guestjoin] f{Engine.AppliedFrame} {state}");
        _guestSeen = state;
    }
}
