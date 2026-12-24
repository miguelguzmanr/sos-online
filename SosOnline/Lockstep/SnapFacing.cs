using System;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using SosOnline.Net;

namespace SosOnline.Lockstep;

/// <summary>
/// A character put on another one's spot faces the way that one faces (findings §39). When a player takes a character
/// over, the game puts it on the leader (<c>SinglePlayerPlusManager.SnapCharacterOnCharacter</c>) and turns it the way
/// the leader is <b>drawn</b> (<c>LookDirectionController.GetVisualLookAngle</c>): her facing plus the turn of her
/// current sprite, which some idle animations change (Valere cracking her knuckles is drawn a step to the side). The
/// drawn angle isn't synced, and a guest that had just replayed the area could have another one than the host.
///
/// During lockstep the character gets the leader's facing instead, which is synced and compared. The two are the same
/// except during such an animation.
/// </summary>
internal static class SnapFacing
{
    // --sosonline-nosnapfacing: the game's way (to reproduce the split).
    private static bool Off => TestHarness.TryArg("nosnapfacing", out _);

    public static void Install(Harmony harmony)
    {
        if (Off) return;
        var target = typeof(SinglePlayerPlusManager).GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly)
            .FirstOrDefault(m => m.Name == nameof(SinglePlayerPlusManager.SnapCharacterOnCharacter) && m.GetParameters().Length == 3);
        if (target == null) { Plugin.Log.LogWarning("[snap] SnapCharacterOnCharacter not found"); return; }
        if (NativeCode.IsFolded(target)) { Plugin.Log.LogWarning("[snap] SnapCharacterOnCharacter is folded with other methods; not patched"); return; }
        harmony.Patch(target, postfix: new HarmonyMethod(typeof(SnapFacing).GetMethod(nameof(SnappedPostfix), BindingFlags.Static | BindingFlags.NonPublic)));
    }

    private static void SnappedPostfix(PlayerPartyCharacter __0, PlayerPartyCharacter __1)
    {
        var engine = Session.Instance.Engine;
        if (!InputOverride.Active || !engine.Running || __0 == null || __1 == null) return;
        try
        {
            var look = __0.lookDirectionController;
            int facing = __1.lookDirectionController.CurrentLookAngle, got = look.CurrentLookAngle;
            if (got == facing) return;
            look.SetAngle(facing, true, false);
            Plugin.Log.LogInfo($"[snap] f{engine.AppliedFrame} {__0.gameObject.name} faces {facing} like {__1.gameObject.name}, not {got} (how it is drawn)");
        }
        catch (Exception e) { Plugin.Log.LogWarning($"[snap] {e.Message}"); }
    }
}
