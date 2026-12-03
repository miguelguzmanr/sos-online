namespace SosOnline.Lockstep;

/// <summary>
/// What the lockstep engine needs from the game: reading local input, feeding a frame's input in, the shared clock,
/// the reseeded random, Unity's time and the log. The engine itself uses no game types (unit tests:
/// <c>SosOnline.Tests/LockstepEngineTests.cs</c>); <see cref="LockstepGame"/> is the real game.
/// </summary>
internal interface ILockstepGame
{
    /// <summary>Lockstep starts: route each slot's channel to its player and let <paramref name="first"/> drive input.</summary>
    void Started(InputSnapshot[] first);

    /// <summary>Lockstep stopped: the game reads its own devices and clock again.</summary>
    void Stopped();

    /// <summary>This PC's input for the player in <paramref name="slot"/>, and Rewired's System player's (host only).</summary>
    InputSnapshot CaptureLocal(int slot, InputSnapshot previous);
    InputSnapshot CaptureSystem(InputSnapshot previous);

    /// <summary>Every channel's input for the frame about to run.</summary>
    void SetInput(InputSnapshot[] channels);

    /// <summary>The frame's input is set: the shared clock advances to <paramref name="frame"/> and random is reseeded.</summary>
    void BeginFrame(int frame, int randomSeed);

    /// <summary>Unity's game time and real time, for diagnostics.</summary>
    float Time { get; }
    float RealTime { get; }

    void Info(string message);
    void Error(string message);
}
