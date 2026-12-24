using Rewired;
using SosOnline.Game;

namespace SosOnline.Lockstep;

/// <summary>The real game behind the lockstep engine.</summary>
internal sealed class LockstepGame : ILockstepGame
{
    public void Started(InputSnapshot[] first)
    {
        GameBridge.ResetSlotPlayers();
        RemapPlayers();
        InputOverride.ResetHold();
        InputOverride.SetFrame(first, advance: false);
        InputOverride.Active = true;
    }

    /// <summary>Points every lockstep channel at the Rewired player its slot currently drives.</summary>
    public static void RemapPlayers()
    {
        InputOverride.ClearMapping();
        for (int s = 0; s < InputOverride.SlotCount; s++)
        {
            var p = GameBridge.PlayerForSlot(s);
            if (p != null) InputOverride.MapPlayer(p.id, s);
        }
        InputOverride.MapPlayer(ReInput.players.GetSystemPlayer().id, InputOverride.SystemChannel);
    }

    public void Stopped()
    {
        InputOverride.Active = false;
        GameClock.Stop();
        MenuAnimations.Release();
    }

    public InputSnapshot CaptureLocal(int slot, InputSnapshot previous) => InputCapture.Capture(GameBridge.PlayerForSlot(slot), previous);

    public InputSnapshot CaptureSystem(InputSnapshot previous) => InputCapture.Capture(ReInput.players.GetSystemPlayer(), previous);

    public void SetInput(InputSnapshot[] channels) => InputOverride.SetFrame(channels);

    public void BeginFrame(int frame, int randomSeed)
    {
        GameClock.Tick(frame);
        MenuAnimations.OnFrame();
        // Reseed every frame: whatever consumed UnityEngine.Random a variable number of times last frame
        // (async loading, visibility-driven effects) can't carry divergence into this one.
        DeterministicRandom.InternalSeeding = true;
        try { UnityEngine.Random.InitState(randomSeed); }
        finally { DeterministicRandom.InternalSeeding = false; }
    }

    public float Time => UnityEngine.Time.time;
    public float RealTime => LocalClock.Seconds;

    public void Info(string message) => Plugin.Log.LogInfo(message);
    public void Error(string message) => Plugin.Log.LogError(message);
}
